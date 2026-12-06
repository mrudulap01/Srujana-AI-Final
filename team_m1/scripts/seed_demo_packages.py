r"""Idempotently seed team_m1's SQLite database and STORAGE_ROOT with the bundled verified model packages.

Run from team_m1/:
  .\.venv\Scripts\python.exe scripts\seed_demo_packages.py
"""
from __future__ import annotations

import os
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

os.environ.setdefault("DATABASE_URL", "sqlite:///./surgitwin.db")
os.environ.setdefault("STORAGE_ROOT", "./data/studies")

from sqlalchemy import select  # noqa: E402

from backend.app import config, models  # noqa: E402
from backend.app.database import SessionLocal, init_db  # noqa: E402
from backend.app.routers.models_api import install_package, validate_package  # noqa: E402

DEMO_CASES: list[tuple[str, str, str]] = [
    ("ST-TEST-SYN", "STUDY-SYN-001", "m2_synthetic"),
    ("ST-K064", "STUDY-K064", "kits23_real_nav_v2"),
    ("ST-REAL-001", "STUDY-TS-EXAMPLE", "m2_real_ai_one_case"),
]


def seed_all() -> None:
    """Ensure demo patients, studies, and validated 3D model packages exist in the backend store."""
    config.STORAGE_ROOT.mkdir(parents=True, exist_ok=True)
    init_db()
    packages_root = ROOT.parent / "model_packages"

    with SessionLocal() as db:
        for patient_id, study_id, folder_name in DEMO_CASES:
            pkg_dir = packages_root / folder_name
            if not pkg_dir.is_dir():
                print(f"SKIP {study_id}: missing {pkg_dir}")
                continue

            patient = db.scalar(select(models.Patient).where(models.Patient.patient_id == patient_id))
            if not patient:
                patient = models.Patient(patient_id=patient_id)
                db.add(patient)
                db.flush()

            study = db.scalar(select(models.Study).where(models.Study.study_id == study_id))
            if not study:
                study = models.Study(patient_pk=patient.id, study_id=study_id, status="modelled", model_status="pending")
                db.add(study)
                db.flush()

            existing_model = db.scalar(
                select(models.ModelPackage).where(models.ModelPackage.study_pk == study.id).limit(1)
            )
            if existing_model and (config.STORAGE_ROOT / existing_model.path / "metadata.json").is_file():
                print(f"OK   {patient_id} / {study_id} -> already seeded ({existing_model.model_id})")
                continue

            meta = validate_package(pkg_dir, study, patient_id)
            installed = install_package(db, study, pkg_dir, meta, move=False)
            study.status = "modelled"
            study.model_status = "ready"
            db.commit()
            print(f"SEED {patient_id} / {study_id} -> {installed.model_id} ({folder_name})")


if __name__ == "__main__":
    seed_all()
