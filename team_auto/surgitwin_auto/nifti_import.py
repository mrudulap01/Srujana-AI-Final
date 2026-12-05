"""Import a CT that is already a NIfTI file (KiTS23, Zenodo datasets, ...) into the pipeline's 'processed' layout:
  <study_root>/processed/ct_volume.nii.gz + ct_metadata.json     (RAS+, HU, int16)

Public NIfTI CTs come in all sorts of orientations (KiTS is not RAS), so this reorients to RAS+ by flipping/permuting
axes only - no interpolation, no change to voxel values or spacing. Oblique (tilted) scans are rejected, not resampled.
"""
import datetime
import json
import os

import nibabel as nib
import numpy as np


class NiftiImportError(Exception):
    pass


def import_nifti(nifti_path, study_root, patient_id, study_id, hu_offset=0.0, contrast=None):
    img = nib.load(nifti_path)
    if img.ndim != 3:
        raise NiftiImportError(f"expected a 3D volume, got shape {img.shape}")
    img = nib.as_closest_canonical(img)            # axis flips/permutes only
    A = img.affine
    off = np.abs(A[:3, :3]) - np.diag(np.abs(np.diag(A[:3, :3])))
    if np.abs(off).max() > 1e-3 * np.abs(np.diag(A)[:3]).max():
        raise NiftiImportError("scan is oblique/tilted (affine has shear/rotation); resample it to axial first")
    data = np.asanyarray(img.dataobj).astype(np.float32) + float(hu_offset)
    lo, hi = float(data.min()), float(data.max())
    if lo > -500:
        raise NiftiImportError(f"min value {lo:.0f}: no air (-1000 HU). Not in Hounsfield units? "
                               f"If values are shifted (e.g. stored +1024), pass hu_offset=-1024.")
    data = np.clip(np.rint(data), -32768, 32767).astype(np.int16)
    zooms = np.array(img.header.get_zooms()[:3], float)
    out = nib.Nifti1Image(data, A)
    out.set_sform(A, code=1); out.set_qform(A, code=1)
    out.header.set_data_dtype(np.int16)
    pdir = os.path.join(study_root, "processed")
    os.makedirs(pdir, exist_ok=True)
    nib.save(out, os.path.join(pdir, "ct_volume.nii.gz"))
    meta = {
        "schema_version": "1.0", "is_synthetic": False, "patient_id": patient_id, "study_id": study_id,
        "series_instance_uid": "IMPORTED_NIFTI", "volume_file": "ct_volume.nii.gz",
        "shape_voxels": list(data.shape), "voxel_spacing_mm": [float(x) for x in zooms], "orientation_code": "RAS",
        "origin_mm": [float(x) for x in A[:3, 3]], "affine_ras": A.tolist(), "intensity_unit": "HU",
        "hu_rescale": {"slope": 1.0, "intercept": float(hu_offset), "applied": True}, "dtype": "int16",
        "preprocessing": {"denoised": False, "resampled": False, "windowed": False},
        "scan": {"contrast_phase": contrast or "unknown"},
        "created_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
        "produced_by": f"surgitwin_auto.nifti_import (source {os.path.basename(nifti_path)}, original axcodes "
                       f"{''.join(nib.aff2axcodes(nib.load(nifti_path).affine))})",
    }
    json.dump(meta, open(os.path.join(pdir, "ct_metadata.json"), "w"), indent=2)
    return {"status": "processed", "shape": list(data.shape), "spacing_mm": meta["voxel_spacing_mm"],
            "hu_range": [lo, hi], "warnings": ([f"max {hi:.0f} HU: no bone-range values"] if hi < 300 else [])}
