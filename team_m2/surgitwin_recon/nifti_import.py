"""Public/de-identified NIfTI CT -> Contract 1 'processed' folder (ct_volume.nii.gz + ct_metadata.json).

For datasets that arrive as NIfTI (TotalSegmentator dataset, KiTS23, Zenodo kidney-stone set). DICOM goes through
Member 1's pipeline instead. Only axis permutation/flips are applied (never resampling): the intensity data and the
physical position of every voxel stay exactly the same, only the array layout changes to RAS+.
"""
import datetime
import json
import os

import nibabel as nib
import numpy as np

from . import ct_validation


def nifti_to_processed(src_path, out_dir, patient_id, study_id, contrast_phase="unknown", is_synthetic=False,
                       source_note=""):
    img = nib.load(src_path)
    if img.ndim != 3:
        raise ValueError(f"expected a 3D volume, got {img.ndim}D")
    ras = nib.as_closest_canonical(img)                         # permute/flip axes to RAS+, no interpolation
    data = np.asanyarray(ras.dataobj)
    if np.issubdtype(data.dtype, np.floating):
        data = np.rint(data)
    lo, hi = float(data.min()), float(data.max())
    if lo >= 0:
        raise ValueError(f"min value {lo} >= 0: this does not look like Hounsfield Units (raw pixel values?)")
    data = np.clip(data, -1024, 3071).astype(np.int16)
    aff = ras.affine
    os.makedirs(out_dir, exist_ok=True)
    out = nib.Nifti1Image(data, aff)
    out.set_sform(aff, code=1)
    out.set_qform(aff, code=1)
    out.header.set_data_dtype(np.int16)
    nib.save(out, os.path.join(out_dir, "ct_volume.nii.gz"))
    zooms = [float(z) for z in ras.header.get_zooms()[:3]]
    meta = {
        "schema_version": "1.0", "is_synthetic": bool(is_synthetic),
        "patient_id": patient_id, "study_id": study_id, "series_instance_uid": "unknown (NIfTI import)",
        "volume_file": "ct_volume.nii.gz", "shape_voxels": [int(s) for s in data.shape],
        "voxel_spacing_mm": zooms, "orientation_code": "RAS",
        "origin_mm": [round(float(v), 4) for v in aff[:3, 3]], "affine_ras": aff.tolist(),
        "intensity_unit": "HU", "hu_rescale": {"slope": 1.0, "intercept": 0.0, "applied": True}, "dtype": "int16",
        "preprocessing": {"denoised": False, "resampled": False, "windowed": False,
                          "clipped_range_hu": [-1024, 3071], "reoriented_from": "".join(nib.aff2axcodes(img.affine))},
        "scan": {"contrast_phase": contrast_phase, "slice_thickness_mm": zooms[2]},
        "created_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
        "produced_by": "surgitwin_recon.nifti_import (Member 2)", "processing_notes": source_note,
    }
    with open(os.path.join(out_dir, "ct_metadata.json"), "w") as f:
        json.dump(meta, f, indent=2)
    problems, warnings = ct_validation.validate(out_dir)
    return meta, problems, warnings
