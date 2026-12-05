"""Contract 3 (Member 2 -> Member 3): patient_model/ package registry + file download for Unity."""
import json
import shutil
import uuid
from pathlib import Path

from fastapi import APIRouter, Depends, File, Form, HTTPException, UploadFile
from fastapi.responses import FileResponse
from sqlalchemy import select
from sqlalchemy.orm import Session

from .. import models, schemas, storage
from ..database import get_db
from ..security import require
from .studies import get_study

router = APIRouter(prefix="/api/models", tags=["models"])

REQUIRED_TOP = ("schema_version", "is_synthetic", "patient_id", "study_id", "coordinate_system", "source_ct",
                "structures", "limitations")
REQUIRED_STRUCT = ("id", "type", "file", "provenance", "validated", "measurements", "mesh_stats")
PROVENANCE = (
    "ai_generated", "manually_corrected", "threshold_derived", "generic_supplement", "not_visible_in_scan",
    "synthetic_ground_truth", "expert_annotation", "synthetic_inserted",
)


def validate_package(pkg: Path, study: models.Study, patient_id: str) -> dict:
    """Lightweight Contract-3 validation (the full JSON Schema is in docs/). Raises HTTPException(422)."""
    mp = pkg / "metadata.json"
    if not mp.is_file():
        raise HTTPException(422, "package has no metadata.json")
    try:
        meta = json.loads(mp.read_text())
    except json.JSONDecodeError as e:
        raise HTTPException(422, f"metadata.json is not valid JSON: {e}")
    errs = [f"missing top-level key '{k}'" for k in REQUIRED_TOP if k not in meta]
    if not errs:
        if meta["patient_id"] != patient_id or meta["study_id"] != study.study_id:
            errs.append(f"package is for {meta['patient_id']}/{meta['study_id']}, "
                        f"not {patient_id}/{study.study_id} (wrong patient's model?)")
        for i, st in enumerate(meta["structures"]):
            errs += [f"structures[{i}] missing '{k}'" for k in REQUIRED_STRUCT if k not in st]
            if st.get("provenance") not in PROVENANCE:
                errs.append(f"structures[{i}] bad provenance {st.get('provenance')!r}")
            f = st.get("file", "")
            if "/" in f or "\\" in f or not f.endswith(".glb"):
                errs.append(f"structures[{i}] file {f!r} must be a bare .glb name")
            elif not (pkg / f).is_file():
                errs.append(f"structures[{i}] file {f} is missing from the package")
            if st.get("provenance") == "generic_supplement" and st.get("patient_specific") is True:
                errs.append(f"structures[{i}] is generic_supplement but flagged patient_specific")
    if errs:
        raise HTTPException(422, {"message": "invalid model package", "errors": errs[:25]})
    return meta


def locate_package_root(extracted: Path) -> Path:
    if (extracted / "metadata.json").is_file():
        return extracted
    subs = [d for d in extracted.iterdir() if d.is_dir() and (d / "metadata.json").is_file()]
    if len(subs) == 1:
        return subs[0]
    raise HTTPException(422, "zip must contain metadata.json at its root (or in one top-level folder)")


def model_out(m: models.ModelPackage, db: Session) -> schemas.ModelOut:
    st = db.get(models.Study, m.study_pk)
    pt = db.get(models.Patient, st.patient_pk)
    base = storage.config.STORAGE_ROOT / m.path
    files = [schemas.ModelFile(name=f.name, bytes=f.stat().st_size, url=f"/api/models/{m.model_id}/files/{f.name}")
             for f in sorted(base.iterdir()) if f.is_file() and f.suffix in (".glb", ".json")]
    return schemas.ModelOut(model_id=m.model_id, study_id=st.study_id, patient_id=pt.patient_id,
                            is_synthetic=m.is_synthetic, files=files, metadata=m.metadata_json,
                            created_utc=m.created_utc)


def install_package(db: Session, s: models.Study, root: Path, meta: dict, move: bool = False) -> models.ModelPackage:
    """Make an already-validated package visible: copy/move into the study's models/ folder + register DB rows."""
    base = storage.study_dir(s.study_id)
    model_id = "MODEL-" + uuid.uuid4().hex[:8].upper()
    final = base / "models" / model_id
    final.parent.mkdir(parents=True, exist_ok=True)
    if move:
        shutil.move(str(root), str(final))
    else:
        shutil.copytree(str(root), str(final))
    m = models.ModelPackage(model_id=model_id, study_pk=s.id, path=f"{s.study_id}/models/{model_id}",
                            is_synthetic=bool(meta["is_synthetic"]), metadata_json=meta)
    s.model_status = "ready"
    db.add(m)
    db.flush()
    for st in meta["structures"]:
        if st.get("type") == "stone":
            ms = st.get("measurements", {})
            db.add(models.Stone(model_pk=m.id, stone_id=st["id"], parent_kidney=ms.get("parent_kidney"),
                                volume_mm3=ms.get("volume_mm3"), max_diameter_mm=ms.get("max_diameter_mm"),
                                mean_hu=ms.get("mean_hu"), centroid_mm=ms.get("centroid_mm")))
    db.commit()
    return m


@router.post("", response_model=schemas.ModelOut, status_code=201, dependencies=[Depends(require("service"))])
async def register_model(study_id: str = Form(...), file: UploadFile = File(...), db: Session = Depends(get_db)):
    """Upload a patient_model.zip (Member 2's output). Validated before it becomes visible to Unity."""
    s = get_study(db, study_id)
    pt = db.get(models.Patient, s.patient_pk)
    base = storage.study_dir(study_id)
    tmp, staging = base / "model_upload.zip", base / f".staging_{uuid.uuid4().hex[:6]}"
    try:
        await storage.save_upload(file, tmp)
        storage.safe_extract_zip(tmp, staging)
        root = locate_package_root(staging)
        meta = validate_package(root, s, pt.patient_id)
        m = install_package(db, s, root, meta, move=True)
    finally:
        tmp.unlink(missing_ok=True)
        shutil.rmtree(staging, ignore_errors=True)
    return model_out(m, db)


@router.get("/{model_id}", response_model=schemas.ModelOut, dependencies=[Depends(require("doctor", "service"))])
def get_model(model_id: str, db: Session = Depends(get_db)):
    m = db.scalar(select(models.ModelPackage).where(models.ModelPackage.model_id == model_id))
    if not m:
        raise HTTPException(404, "model not found")
    return model_out(m, db)


@router.get("/{model_id}/files/{name}", dependencies=[Depends(require("doctor", "service"))])
def download_model_file(model_id: str, name: str, db: Session = Depends(get_db)):
    m = db.scalar(select(models.ModelPackage).where(models.ModelPackage.model_id == model_id))
    if not m:
        raise HTTPException(404, "model not found")
    if "/" in name or "\\" in name or ".." in name or not (name.endswith(".glb") or name in ("metadata.json", "centerlines.json")):
        raise HTTPException(400, "only .glb files, metadata.json, and centerlines.json can be downloaded")
    p = storage.resolve_inside(storage.config.STORAGE_ROOT / m.path, name)
    if not p.is_file():
        raise HTTPException(404, "file not found")
    return FileResponse(p, media_type="model/gltf-binary" if name.endswith(".glb") else "application/json",
                        filename=name)


@router.get("/by-study/{study_id}", response_model=schemas.ModelOut, dependencies=[Depends(require("doctor", "service"))])
def latest_model_for_study(study_id: str, db: Session = Depends(get_db)):
    """Convenience for Unity patient selection: newest model of a study, or 404 'no model yet'."""
    s = get_study(db, study_id)
    m = db.scalar(select(models.ModelPackage).where(models.ModelPackage.study_pk == s.id)
                  .order_by(models.ModelPackage.id.desc()))
    if not m:
        raise HTTPException(404, f"no anatomical model available for {study_id} (model_status={s.model_status})")
    return model_out(m, db)
