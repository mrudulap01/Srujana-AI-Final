"""FastAPI entrypoint for SurgiTwin patient, study, 3D model, session, and PDF report APIs."""

from __future__ import annotations

from contextlib import asynccontextmanager
import json
from pathlib import Path
from typing import AsyncIterator

from fastapi import Depends, FastAPI, HTTPException, status
from fastapi.responses import FileResponse
from fastapi.staticfiles import StaticFiles
from sqlalchemy import select
from sqlalchemy.orm import Session

from backend.database import SessionLocal, get_db, init_db
from backend.models import ModelPackage, Patient, ReportRecord, SessionEvent, SessionRecord, Study
from backend.pdf_report import generate_session_pdf_report
from backend.schemas import (
    ModelFileEntry,
    ModelOut,
    PatientCreate,
    PatientOut,
    ReportCreate,
    ReportOut,
    SessionCreate,
    SessionEventCreate,
    SessionEventOut,
    SessionOut,
    StudyCreate,
    StudyOut,
)
from backend.seed import iter_metadata_structures, metadata_has_synthetic, seed_demo_data

PROJECT_ROOT = Path(__file__).resolve().parent.parent
OUTPUTS_DIR = PROJECT_ROOT / "data" / "outputs"
REPORTS_DIR = OUTPUTS_DIR / "reports"


@asynccontextmanager
async def lifespan(_: FastAPI) -> AsyncIterator[None]:
    """Initialize database schema and seed KiTS23 demo patient on startup."""
    OUTPUTS_DIR.mkdir(parents=True, exist_ok=True)
    REPORTS_DIR.mkdir(parents=True, exist_ok=True)
    init_db()
    with SessionLocal() as db:
        seed_demo_data(db)
    yield


app = FastAPI(
    title="SurgiTwin Backend API",
    version="1.0.0",
    description="Patient, CT study, glTF 3D model package, session event, and PDF report service.",
    lifespan=lifespan,
)

OUTPUTS_DIR.mkdir(parents=True, exist_ok=True)
REPORTS_DIR.mkdir(parents=True, exist_ok=True)
app.mount("/static/outputs", StaticFiles(directory=str(OUTPUTS_DIR)), name="static-outputs")


def _safe_package_file(package_dir: Path, filename: str) -> Path:
    """Resolve ``filename`` strictly inside ``package_dir`` to prevent path traversal."""
    pkg_resolved = package_dir.resolve()
    target = (package_dir / filename).resolve()
    if not str(target).startswith(str(pkg_resolved)):
        raise HTTPException(status_code=status.HTTP_400_BAD_REQUEST, detail="Invalid filename.")
    if not target.is_file():
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail=f"File not found: {filename}")
    return target


@app.post("/api/patients", response_model=PatientOut, status_code=status.HTTP_201_CREATED)
def create_patient(payload: PatientCreate, db: Session = Depends(get_db)) -> Patient:
    """Create a new patient record."""
    existing = db.scalar(select(Patient).where(Patient.external_id == payload.external_id))
    if existing is not None:
        raise HTTPException(
            status_code=status.HTTP_409_CONFLICT,
            detail=f"Patient with external_id '{payload.external_id}' already exists.",
        )
    patient = Patient(**payload.model_dump())
    db.add(patient)
    db.commit()
    db.refresh(patient)
    return patient


@app.get("/api/patients", response_model=list[PatientOut])
def list_patients(db: Session = Depends(get_db)) -> list[Patient]:
    """List all registered patients."""
    return list(db.scalars(select(Patient).order_by(Patient.id)).all())


@app.post("/api/studies", response_model=StudyOut, status_code=status.HTTP_201_CREATED)
def create_study(payload: StudyCreate, db: Session = Depends(get_db)) -> StudyOut:
    """Register a CT study for a patient and optionally link a 3D glTF model package."""
    patient = db.get(Patient, payload.patient_id)
    if patient is None:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Patient not found.")

    existing = db.scalar(select(Study).where(Study.study_uid == payload.study_uid))
    if existing is not None:
        raise HTTPException(
            status_code=status.HTTP_409_CONFLICT,
            detail=f"Study with study_uid '{payload.study_uid}' already exists.",
        )

    study = Study(
        patient_id=payload.patient_id,
        study_uid=payload.study_uid,
        modality=payload.modality,
        source_format=payload.source_format,
        source_path=payload.source_path,
        dimensions_zyx=payload.dimensions_zyx,
        voxel_spacing_mm=payload.voxel_spacing_mm,
        orientation_code=payload.orientation_code,
    )
    db.add(study)
    db.flush()

    model_id: int | None = None
    if payload.model_package_dir:
        pkg_dir = Path(payload.model_package_dir)
        meta_path = pkg_dir / "metadata.json"
        if not meta_path.is_file():
            raise HTTPException(
                status_code=status.HTTP_400_BAD_REQUEST,
                detail=f"model_package_dir missing metadata.json: {pkg_dir}",
            )
        meta = json.loads(meta_path.read_text(encoding="utf-8"))
        has_synth = metadata_has_synthetic(meta)
        coord_sys = meta.get("coordinate_system") or {}
        coord_conv = meta.get("coordinate_convention") or {}
        conv_str = coord_sys.get("glb_axes") or coord_conv.get("exported", "glTF 2.0 +Y up (m)")
        units_str = coord_sys.get("units") or meta.get("units", "m")
        model_pkg = ModelPackage(
            study_id=study.id,
            name=payload.model_name or f"Model for {payload.study_uid}",
            package_dir=str(pkg_dir),
            coordinate_convention=conv_str,
            units=units_str,
            has_synthetic_structures=has_synth,
        )
        db.add(model_pkg)
        db.flush()
        model_id = model_pkg.id

    db.commit()
    db.refresh(study)
    return StudyOut(
        id=study.id,
        patient_id=study.patient_id,
        study_uid=study.study_uid,
        modality=study.modality,
        source_format=study.source_format,
        source_path=study.source_path,
        dimensions_zyx=study.dimensions_zyx,
        voxel_spacing_mm=study.voxel_spacing_mm,
        orientation_code=study.orientation_code,
        model_id=model_id,
        created_at=study.created_at,
    )


@app.get("/api/models/{model_id}", response_model=ModelOut)
def get_model(model_id: int, db: Session = Depends(get_db)) -> ModelOut:
    """Return 3D model metadata and static file download paths."""
    model_pkg = db.get(ModelPackage, model_id)
    if model_pkg is None:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Model package not found.")

    study = db.get(Study, model_pkg.study_id)
    pkg_dir = Path(model_pkg.package_dir)
    meta_path = _safe_package_file(pkg_dir, "metadata.json")
    metadata = json.loads(meta_path.read_text(encoding="utf-8"))

    files: list[ModelFileEntry] = []
    has_synth = bool(metadata.get("is_synthetic", False))
    for sdata in iter_metadata_structures(metadata):
        struct_name = sdata["id"]
        fname = sdata["file"]
        fpath = pkg_dir / fname
        size_b = int(fpath.stat().st_size) if fpath.is_file() else int(sdata.get("file_size_bytes", 0))
        is_synth = bool(sdata["synthetic"])
        if is_synth:
            has_synth = True
        files.append(
            ModelFileEntry(
                name=struct_name,
                filename=fname,
                download_url=f"/static/models/{model_id}/{fname}",
                file_size_bytes=size_b,
                synthetic=is_synth,
                provenance=sdata["provenance"],
            )
        )

    disclaimer = (
        "SYNTHETIC – inserted for simulation testing, not a patient finding."
        if (has_synth or model_pkg.has_synthetic_structures)
        else None
    )

    return ModelOut(
        id=model_pkg.id,
        study_id=model_pkg.study_id,
        patient_id=study.patient_id if study else 0,
        name=model_pkg.name,
        package_dir=str(pkg_dir),
        coordinate_convention=model_pkg.coordinate_convention,
        units=model_pkg.units,
        has_synthetic_structures=has_synth or model_pkg.has_synthetic_structures,
        synthetic_disclaimer=disclaimer,
        files=files,
        metadata_url=f"/static/models/{model_id}/metadata.json",
        metadata=metadata,
        created_at=model_pkg.created_at,
    )


@app.get("/static/models/{model_id}/{filename}")
def download_model_file(model_id: int, filename: str, db: Session = Depends(get_db)) -> FileResponse:
    """Serve static GLB or metadata.json downloads for a registered model package."""
    model_pkg = db.get(ModelPackage, model_id)
    if model_pkg is None:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Model package not found.")
    target = _safe_package_file(Path(model_pkg.package_dir), filename)
    media_type = "model/gltf-binary" if target.suffix.lower() == ".glb" else "application/json"
    return FileResponse(path=str(target), filename=target.name, media_type=media_type)


@app.post("/api/sessions", response_model=SessionOut, status_code=status.HTTP_201_CREATED)
def create_session(payload: SessionCreate, db: Session = Depends(get_db)) -> SessionRecord:
    """Create a 3D review/simulation session."""
    if db.get(Patient, payload.patient_id) is None:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Patient not found.")
    if db.get(Study, payload.study_id) is None:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Study not found.")
    if db.get(ModelPackage, payload.model_id) is None:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Model package not found.")

    session = SessionRecord(**payload.model_dump())
    db.add(session)
    db.commit()
    db.refresh(session)
    return session


@app.get("/api/sessions/{session_id}", response_model=SessionOut)
def get_session(session_id: int, db: Session = Depends(get_db)) -> SessionRecord:
    """Retrieve a session and its chronological events."""
    session = db.get(SessionRecord, session_id)
    if session is None:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Session not found.")
    _ = session.events
    return session


@app.post("/api/sessions/{session_id}/events", response_model=SessionEventOut, status_code=status.HTTP_201_CREATED)
def create_session_event(
    session_id: int,
    payload: SessionEventCreate,
    db: Session = Depends(get_db),
) -> SessionEvent:
    """Append a validated contract event to a session timeline."""
    session = db.get(SessionRecord, session_id)
    if session is None:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Session not found.")

    event = SessionEvent(
        session_id=session_id,
        event_type=payload.event_type,
        structure_name=payload.structure_name,
        payload=payload.payload,
        timestamp=payload.timestamp,
    )
    db.add(event)
    db.commit()
    db.refresh(event)
    return event


@app.post("/api/reports", response_model=ReportOut, status_code=status.HTTP_201_CREATED)
def create_report(payload: ReportCreate, db: Session = Depends(get_db)) -> ReportOut:
    """Generate a PDF report containing patient info, model info + synthetic disclaimer, and event timeline."""
    session = db.get(SessionRecord, payload.session_id)
    if session is None:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Session not found.")

    patient = db.get(Patient, session.patient_id)
    study = db.get(Study, session.study_id)
    model_pkg = db.get(ModelPackage, session.model_id)
    if patient is None or study is None or model_pkg is None:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Linked patient/study/model missing.")

    meta_path = _safe_package_file(Path(model_pkg.package_dir), "metadata.json")
    model_metadata = json.loads(meta_path.read_text(encoding="utf-8"))
    events = list(session.events) if payload.include_events else []

    report = ReportRecord(
        session_id=session.id,
        patient_id=patient.id,
        model_id=model_pkg.id,
        title=payload.title,
        file_path="",
        file_size_bytes=0,
    )
    db.add(report)
    db.flush()

    pdf_filename = f"surgitwin_report_{report.id}.pdf"
    pdf_path = REPORTS_DIR / pdf_filename
    generate_session_pdf_report(
        out_path=pdf_path,
        title=payload.title,
        patient=patient,
        study=study,
        model_pkg=model_pkg,
        model_metadata=model_metadata,
        session=session,
        events=events,
    )
    report.file_path = str(pdf_path)
    report.file_size_bytes = int(pdf_path.stat().st_size)
    db.commit()
    db.refresh(report)

    has_synth = metadata_has_synthetic(model_metadata) or model_pkg.has_synthetic_structures

    return ReportOut(
        id=report.id,
        session_id=report.session_id,
        patient_id=report.patient_id,
        model_id=report.model_id,
        title=report.title,
        file_path=report.file_path,
        download_url=f"/static/outputs/reports/{pdf_filename}",
        file_size_bytes=report.file_size_bytes,
        synthetic_disclaimer_included=has_synth,
        created_at=report.created_at,
    )
