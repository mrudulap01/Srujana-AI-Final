"""NIfTI export + ct_metadata.json (Contract 1) + post-export validation. nibabel imported lazily."""
from __future__ import annotations

import datetime
import json
import os

import numpy as np

from . import geometry as geo
from . import hu as hu_mod

SCHEMA_VERSION = "1.0"
PRODUCER = "member1_ct_pipeline"


def _nib():
    try:
        import nibabel as nib
        return nib
    except ImportError as e:  # pragma: no cover
        raise RuntimeError("nibabel is required: pip install nibabel") from e


def write_nifti(path: str, data: np.ndarray, affine: np.ndarray, dtype=None) -> None:
    nib = _nib()
    img = nib.Nifti1Image(np.asarray(data), np.asarray(affine, dtype=np.float64))
    img.set_qform(affine, code=1)   # contract: full affine in BOTH sform and qform, code 1
    img.set_sform(affine, code=1)
    if dtype is not None:
        img.header.set_data_dtype(dtype)
    img.header.set_xyzt_units("mm")
    nib.save(img, path)


def build_metadata(*, patient_id, study_id, series_uid, data, affine, hu_slope_intercept, scan_date,
                   contrast_phase, slice_thickness_mm, preprocessing, is_synthetic=False,
                   extras=None, version="0.1.0") -> dict:
    sp = geo.voxel_spacing(affine)
    meta = {
        "schema_version": SCHEMA_VERSION,
        "is_synthetic": bool(is_synthetic),
        "patient_id": patient_id,
        "study_id": study_id,
        "series_instance_uid": series_uid,
        "volume_file": "ct_volume.nii.gz",
        "shape_voxels": [int(x) for x in data.shape[:3]],
        "voxel_spacing_mm": [round(float(x), 6) for x in sp],
        "orientation_code": "RAS",
        "origin_mm": [round(float(x), 4) for x in np.asarray(affine)[:3, 3]],
        "affine_ras": np.asarray(affine, dtype=float).tolist(),
        "intensity_unit": "HU",
        "hu_rescale": {**hu_slope_intercept, "applied": True},
        "dtype": str(data.dtype),
        "preprocessing": preprocessing,
        "scan": {"date": scan_date, "contrast_phase": contrast_phase,
                 "slice_thickness_mm": slice_thickness_mm},
        "created_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
        "produced_by": f"{PRODUCER} v{version}",
    }
    if is_synthetic:
        meta["data_warning"] = "SYNTHETIC TEST DATA - not a patient scan"
    if extras:
        meta["processing_notes"] = extras
    return meta


def write_metadata(folder: str, meta: dict) -> str:
    p = os.path.join(folder, "ct_metadata.json")
    with open(p, "w") as f:
        json.dump(meta, f, indent=2)
    return p


REQUIRED_KEYS = ["schema_version", "patient_id", "study_id", "volume_file", "shape_voxels", "voxel_spacing_mm",
                 "orientation_code", "affine_ras", "intensity_unit", "hu_rescale", "preprocessing"]


def validate_delivery(folder: str) -> tuple:
    """Re-implements every check Member 2's validate_ct_input.py performs (Contract 1, section 3), reading the
    files back from disk exactly as Member 2 will. Returns (problems, warnings)."""
    nib = _nib()
    problems, warnings = [], []
    mp = os.path.join(folder, "ct_metadata.json")
    if not os.path.isfile(mp):
        return [f"missing {mp}"], warnings
    meta = json.load(open(mp))
    problems += [f"metadata missing key: {k}" for k in REQUIRED_KEYS if k not in meta]
    vp = os.path.join(folder, meta.get("volume_file", "ct_volume.nii.gz"))
    if not os.path.isfile(vp):
        return problems + [f"missing volume file {vp}"], warnings
    img = nib.load(vp)
    data = np.asanyarray(img.dataobj)
    if "affine_ras" in meta and not np.allclose(img.affine, np.array(meta["affine_ras"]), atol=1e-3):
        problems.append("NIfTI affine does not match metadata affine_ras")
    if not np.allclose(img.get_sform(), img.get_qform(), atol=1e-3):
        problems.append("sform and qform disagree")
    if int(img.header["sform_code"]) != 1 or int(img.header["qform_code"]) != 1:
        problems.append("sform_code/qform_code must both be 1")
    if nib.aff2axcodes(img.affine) != ("R", "A", "S"):
        problems.append(f"orientation is {nib.aff2axcodes(img.affine)}, expected ('R','A','S')")
    z = np.array(img.header.get_zooms()[:3], dtype=float)
    if np.any(z <= 0) or np.any(z >= 10):
        problems.append(f"implausible voxel spacing {z.tolist()}")
    if "voxel_spacing_mm" in meta and not np.allclose(z, meta["voxel_spacing_mm"], atol=1e-3):
        problems.append("header spacing differs from metadata voxel_spacing_mm")
    if "shape_voxels" in meta and list(data.shape[:3]) != list(meta["shape_voxels"]):
        problems.append("data shape differs from metadata shape_voxels")
    if z.max() / z.min() > 1.5:
        warnings.append(f"anisotropic voxels {z.tolist()}; mesh quality may suffer unless resampled")
    if meta.get("intensity_unit") != "HU":
        problems.append("intensity_unit is not HU")
    if str(data.dtype) not in ("int16", "float32"):
        problems.append(f"dtype {data.dtype}; contract allows int16 or float32")
    p, w = hu_mod.verify_hu(data)
    problems += p
    warnings += w
    if meta.get("preprocessing", {}).get("windowed"):
        problems.append("volume flagged as windowed; stone detection needs the full HU range")
    if meta.get("scan", {}).get("contrast_phase") not in (None, "non_contrast", "arterial", "nephrographic",
                                                           "excretory", "unknown"):
        problems.append("scan.contrast_phase not in the allowed set")
    return problems, warnings
