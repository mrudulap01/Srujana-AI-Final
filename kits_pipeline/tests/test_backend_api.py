"""Pytest suite for SurgiTwin FastAPI + SQLAlchemy backend endpoints and PDF reporting."""

from __future__ import annotations

from pathlib import Path
import sys
import zlib

from fastapi.testclient import TestClient
import pytest
from sqlalchemy.orm import sessionmaker

PROJECT_ROOT = Path(__file__).resolve().parent.parent
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

import backend.database as db_mod
import backend.main as main_mod
from backend.database import Base, create_db_engine, init_db
from backend.seed import seed_demo_data


def _extract_pdf_text_bytes(pdf_bytes: bytes) -> str:
    """Decompress FlateDecode streams inside an fpdf2 PDF so text content can be asserted."""
    parts: list[str] = [pdf_bytes.decode("latin-1", errors="ignore")]
    idx = 0
    while True:
        s_idx = pdf_bytes.find(b"stream", idx)
        if s_idx == -1:
            break
        start = pdf_bytes.find(b"\n", s_idx) + 1
        end = pdf_bytes.find(b"endstream", start)
        if start <= 0 or end == -1:
            break
        chunk = pdf_bytes[start:end]
        if chunk.endswith(b"\r\n"):
            chunk = chunk[:-2]
        elif chunk.endswith((b"\r", b"\n")):
            chunk = chunk[:-1]
        try:
            parts.append(zlib.decompress(chunk).decode("latin-1", errors="ignore"))
        except Exception:
            try:
                parts.append(zlib.decompress(chunk.strip(b"\r\n")).decode("latin-1", errors="ignore"))
            except Exception:
                pass
        idx = end + 9
    return "\n".join(parts)


@pytest.fixture()
def api_client(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> TestClient:
    """Create an isolated SQLite database and TestClient seeded with KiTS23 demo patient."""
    test_db_url = f"sqlite:///{(tmp_path / 'test_surgitwin.db').as_posix()}"
    test_engine = create_db_engine(test_db_url)
    TestSessionLocal = sessionmaker(
        bind=test_engine, autoflush=False, autocommit=False, expire_on_commit=False
    )

    monkeypatch.setattr(db_mod, "engine", test_engine)
    monkeypatch.setattr(db_mod, "SessionLocal", TestSessionLocal)
    monkeypatch.setattr(main_mod, "SessionLocal", TestSessionLocal)
    monkeypatch.setattr(main_mod, "REPORTS_DIR", tmp_path / "reports")

    def _override_get_db():
        db = TestSessionLocal()
        try:
            yield db
        finally:
            db.close()

    main_mod.app.dependency_overrides[db_mod.get_db] = _override_get_db
    init_db(test_engine)
    with TestSessionLocal() as db:
        seed_demo_data(db)

    try:
        with TestClient(main_mod.app) as client:
            yield client
    finally:
        main_mod.app.dependency_overrides.clear()
        test_engine.dispose()


def test_seeded_demo_patient_and_patients_crud(api_client: TestClient) -> None:
    """GET /api/patients returns seeded ST-K064; POST /api/patients creates and validates."""
    resp = api_client.get("/api/patients")
    assert resp.status_code == 200
    patients = resp.json()
    assert len(patients) == 1
    assert patients[0]["external_id"] == "ST-K064"
    assert patients[0]["is_demo"] is True

    # Create a new patient
    create_resp = api_client.post(
        "/api/patients",
        json={
            "external_id": "PAT-TEST-002",
            "display_name": "Verification Case 002",
            "age": 54,
            "sex": "M",
            "clinical_notes": "Pydantic validation test",
            "is_demo": False,
        },
    )
    assert create_resp.status_code == 201
    created = create_resp.json()
    assert created["external_id"] == "PAT-TEST-002"

    # Duplicate external_id returns 409; invalid age returns 422
    dup_resp = api_client.post(
        "/api/patients",
        json={"external_id": "PAT-TEST-002", "display_name": "Duplicate"},
    )
    assert dup_resp.status_code == 409

    bad_resp = api_client.post(
        "/api/patients",
        json={"external_id": "  ", "display_name": "Bad", "age": 250},
    )
    assert bad_resp.status_code == 422


_LEGACY_DEMO_MISSING = not (PROJECT_ROOT / "data" / "outputs" / "patient_model" / "metadata.json").is_file()


@pytest.mark.skipif(
    _LEGACY_DEMO_MISSING,
    reason="data/outputs/patient_model does not exist in this workspace (superseded by test_contract3_package_api_and_pdf_report)",
)
def test_create_study_and_get_model_static_files(api_client: TestClient) -> None:
    """POST /api/studies registers study + model package; GET /api/models/{id} and static downloads work."""
    p_resp = api_client.post(
        "/api/patients",
        json={"external_id": "PAT-STUDY-1", "display_name": "Study Test Patient"},
    )
    pid = p_resp.json()["id"]

    pkg_dir = PROJECT_ROOT / "data" / "outputs" / "patient_model"
    study_resp = api_client.post(
        "/api/studies",
        json={
            "patient_id": pid,
            "study_uid": "study-uid-test-001",
            "modality": "CT",
            "source_format": "NIfTI",
            "source_path": str(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz"),
            "dimensions_zyx": [512, 512, 53],
            "voxel_spacing_mm": [5.0, 0.703125, 0.703125],
            "orientation_code": "IPL",
            "model_package_dir": str(pkg_dir),
            "model_name": "Test Patient Model",
        },
    )
    assert study_resp.status_code == 201
    study_data = study_resp.json()
    model_id = study_data["model_id"]
    assert model_id is not None

    # Invalid dimensions fail Pydantic validation
    bad_study = api_client.post(
        "/api/studies",
        json={
            "patient_id": pid,
            "study_uid": "study-uid-bad",
            "source_path": "x.nii.gz",
            "dimensions_zyx": [0, 512, 53],
            "voxel_spacing_mm": [5.0, 0.7, 0.7],
        },
    )
    assert bad_study.status_code == 422

    # GET /api/models/{id} returns metadata + download paths
    model_resp = api_client.get(f"/api/models/{model_id}")
    assert model_resp.status_code == 200
    mdata = model_resp.json()
    assert mdata["units"] == "m"
    assert mdata["has_synthetic_structures"] is True
    assert "SYNTHETIC" in mdata["synthetic_disclaimer"]
    filenames = {f["filename"]: f["download_url"] for f in mdata["files"]}
    assert {"kidney_left.glb", "kidney_right.glb", "tumor.glb", "cyst.glb", "stone_001.glb"}.issubset(
        set(filenames.keys())
    )

    # Static download of GLB and metadata.json
    glb_dl = api_client.get(filenames["kidney_left.glb"])
    assert glb_dl.status_code == 200
    assert glb_dl.content[:4] == b"glTF"

    meta_dl = api_client.get(mdata["metadata_url"])
    assert meta_dl.status_code == 200
    assert meta_dl.json()["units"] == "m"


@pytest.mark.skipif(
    _LEGACY_DEMO_MISSING,
    reason="data/outputs/patient_model does not exist in this workspace (superseded by test_contract3_package_api_and_pdf_report)",
)
def test_sessions_events_and_pdf_report_generation(api_client: TestClient) -> None:
    """POST /api/sessions, /events, and /api/reports produce a valid PDF with patient, disclaimer, and timeline."""
    # Use seeded model id=1 and patient id=1
    model_resp = api_client.get("/api/models/1")
    assert model_resp.status_code == 200
    model_info = model_resp.json()

    sess_resp = api_client.post(
        "/api/sessions",
        json={
            "patient_id": model_info["patient_id"],
            "study_id": model_info["study_id"],
            "model_id": model_info["id"],
            "operator_name": "Dr. QA Reviewer",
            "notes": "Pre-op kidney tumor simulation test",
        },
    )
    assert sess_resp.status_code == 201
    sess_id = sess_resp.json()["id"]

    # Post structured events
    ev1 = api_client.post(
        f"/api/sessions/{sess_id}/events",
        json={
            "event_type": "structure_toggle",
            "structure_name": "kidney_left",
            "payload": {"visible": True, "opacity": 0.65},
        },
    )
    assert ev1.status_code == 201

    ev2 = api_client.post(
        f"/api/sessions/{sess_id}/events",
        json={
            "event_type": "measurement",
            "structure_name": "tumor",
            "payload": {"diameter_mm": 24.0, "distance_to_sinus_mm": 12.4},
        },
    )
    assert ev2.status_code == 201

    # Invalid event_type fails Pydantic validation
    bad_ev = api_client.post(
        f"/api/sessions/{sess_id}/events",
        json={"event_type": "invalid_unknown_event", "payload": {}},
    )
    assert bad_ev.status_code == 422

    # Generate PDF report
    rep_resp = api_client.post(
        "/api/reports",
        json={"session_id": sess_id, "title": "KiTS23 QA Session Report", "include_events": True},
    )
    assert rep_resp.status_code == 201
    rep = rep_resp.json()
    assert rep["synthetic_disclaimer_included"] is True
    assert rep["file_size_bytes"] > 1000

    pdf_path = Path(rep["file_path"])
    assert pdf_path.is_file()
    pdf_bytes = pdf_path.read_bytes()
    assert pdf_bytes.startswith(b"%PDF-")

    extracted_text = _extract_pdf_text_bytes(pdf_bytes)
    assert "ST-K064" in extracted_text
    assert "SYNTHETIC STONE DISCLAIMER" in extracted_text
    assert "structure_toggle" in extracted_text
    assert "measurement" in extracted_text


def test_contract3_package_api_and_pdf_report(api_client: TestClient, tmp_path: Path) -> None:
    """Verify backend study registration, model serving, and PDF report with new Contract 3 metadata.json."""
    from core.package_builder import build_patient_model_package
    from core.stone_insertion import insert_synthetic_stone_into_package

    pkg_dir = tmp_path / "contract3_model"
    build_patient_model_package(
        ct_path=PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz",
        mask_path=PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "segmentation.nii.gz",
        output_dir=pkg_dir,
    )
    insert_synthetic_stone_into_package(pkg_dir, diameter_mm=8.0, seed=42)

    p_resp = api_client.post(
        "/api/patients",
        json={"external_id": "PAT-C3-01", "display_name": "Contract 3 Patient"},
    )
    assert p_resp.status_code == 201
    pid = p_resp.json()["id"]

    study_resp = api_client.post(
        "/api/studies",
        json={
            "patient_id": pid,
            "study_uid": "study-uid-contract3-001",
            "modality": "CT",
            "source_format": "NIfTI",
            "source_path": str(PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz"),
            "dimensions_zyx": [512, 512, 53],
            "voxel_spacing_mm": [5.0, 0.703125, 0.703125],
            "orientation_code": "IPL",
            "model_package_dir": str(pkg_dir),
            "model_name": "Contract 3 KiTS23 Model",
        },
    )
    assert study_resp.status_code == 201
    model_id = study_resp.json()["model_id"]

    model_resp = api_client.get(f"/api/models/{model_id}")
    assert model_resp.status_code == 200
    mdata = model_resp.json()
    assert mdata["units"] == "metres"
    assert mdata["has_synthetic_structures"] is True
    assert {f["filename"] for f in mdata["files"]} == {
        "kidney_left.glb",
        "kidney_right.glb",
        "tumor.glb",
        "cyst.glb",
        "stone_001.glb",
    }

    sess_resp = api_client.post(
        "/api/sessions",
        json={"patient_id": pid, "study_id": study_resp.json()["id"], "model_id": model_id},
    )
    assert sess_resp.status_code == 201
    rep_resp = api_client.post(
        "/api/reports",
        json={"session_id": sess_resp.json()["id"], "title": "Contract 3 Report", "include_events": False},
    )
    assert rep_resp.status_code == 201
    assert rep_resp.json()["synthetic_disclaimer_included"] is True

