"""Idempotent database seeding for the KiTS23 case_00064 demo patient and patient_model/ package."""

from __future__ import annotations

import json
from pathlib import Path

from sqlalchemy import select
from sqlalchemy.orm import Session

from backend.models import ModelPackage, Patient, Study

PROJECT_ROOT = Path(__file__).resolve().parent.parent
DEMO_PACKAGE_DIR = PROJECT_ROOT / "data" / "outputs" / "patient_model"
DEMO_CT_PATH = PROJECT_ROOT / "data" / "sample" / "kits23_case_00064" / "imaging.nii.gz"


def iter_metadata_structures(metadata: dict) -> list[dict]:
    """Normalize ``metadata['structures']`` (Contract 3 array or legacy dict) to a list of entries."""
    raw = metadata.get("structures")
    if isinstance(raw, list):
        out = []
        for s in raw:
            if not isinstance(s, dict):
                continue
            meas = s.get("measurements") or {}
            mstats = s.get("mesh_stats") or {}
            vol_mm3 = meas.get("volume_mm3")
            vol_ml = round(float(vol_mm3) / 1000.0, 3) if vol_mm3 is not None else s.get("volume_ml", "N/A")
            bmin = meas.get("bbox_min_mm")
            bmax = meas.get("bbox_max_mm")
            if bmin and bmax and len(bmin) == 3 and len(bmax) == 3:
                bbox_m = [round((float(bmax[i]) - float(bmin[i])) / 1000.0, 3) for i in range(3)]
            else:
                bbox_m = s.get("bbox_size_m", [])
            prov = str(s.get("provenance", ""))
            is_synth = bool(
                s.get("synthetic")
                or prov in ("synthetic_inserted", "synthetic_ground_truth")
                or s.get("patient_specific") is False
            )
            out.append(
                {
                    "id": str(s.get("id", "structure")),
                    "file": str(s.get("file", f"{s.get('id', 'structure')}.glb")),
                    "file_size_bytes": int(s.get("file_size_bytes", 0)),
                    "synthetic": is_synth,
                    "provenance": prov,
                    "volume_ml": vol_ml,
                    "watertight": bool(mstats.get("watertight", s.get("watertight", False))),
                    "bbox_size_m": bbox_m,
                }
            )
        return out
    if isinstance(raw, dict):
        out = []
        for sname, sdata in raw.items():
            if not isinstance(sdata, dict):
                continue
            out.append(
                {
                    "id": str(sname),
                    "file": str(sdata.get("file", f"{sname}.glb")),
                    "file_size_bytes": int(sdata.get("file_size_bytes", 0)),
                    "synthetic": bool(sdata.get("synthetic", False)),
                    "provenance": str(sdata.get("provenance", "")),
                    "volume_ml": sdata.get("volume_ml", "N/A"),
                    "watertight": bool(sdata.get("watertight", False)),
                    "bbox_size_m": sdata.get("bbox_size_m", []),
                }
            )
        return out
    return []


def metadata_has_synthetic(metadata: dict) -> bool:
    """Return True if package metadata declares synthetic content at root or per-structure."""
    if metadata.get("is_synthetic") is True:
        return True
    return any(s["synthetic"] for s in iter_metadata_structures(metadata))


def seed_demo_data(db: Session) -> dict[str, int]:
    """Seed one de-identified KiTS23 case_00064 demo patient, study, and model package if absent."""
    patient = db.scalar(select(Patient).where(Patient.external_id == "ST-K064"))
    if patient is None:
        patient = Patient(
            external_id="ST-K064",
            display_name="KiTS23 Demo Patient (Case 00064)",
            age=61,
            sex="F",
            clinical_notes="Public de-identified KiTS23 case_00064 (papillary RCC, 2.4 cm). Demo only.",
            is_demo=True,
        )
        db.add(patient)
        db.flush()

    study = db.scalar(select(Study).where(Study.study_uid == "STUDY-K064"))
    if study is None:
        study = Study(
            patient_id=patient.id,
            study_uid="STUDY-K064",
            modality="CT",
            source_format="NIfTI",
            source_path=str(DEMO_CT_PATH),
            dimensions_zyx=[512, 512, 53],
            voxel_spacing_mm=[5.0, 0.703125, 0.703125],
            orientation_code="IPL",
        )
        db.add(study)
        db.flush()

    model_pkg = db.scalar(select(ModelPackage).where(ModelPackage.study_id == study.id))
    if model_pkg is None:
        has_synth = False
        meta_file = DEMO_PACKAGE_DIR / "metadata.json"
        if meta_file.is_file():
            meta = json.loads(meta_file.read_text(encoding="utf-8"))
            has_synth = metadata_has_synthetic(meta)
        model_pkg = ModelPackage(
            study_id=study.id,
            name="KiTS23 Case 00064 Patient Model",
            package_dir=str(DEMO_PACKAGE_DIR),
            coordinate_convention="glTF 2.0 right-handed +Y up (m)",
            units="m",
            has_synthetic_structures=has_synth,
        )
        db.add(model_pkg)
        db.flush()

    db.commit()
    return {"patient_id": patient.id, "study_id": study.id, "model_id": model_pkg.id}
