#!/usr/bin/env python3
"""Generate a Contract-1 ct_metadata.json for an EXISTING RAS+ NIfTI volume (dependency-free).
Used for Member 2's synthetic case, whose zip shipped without ct_metadata.json.
  python tools/make_metadata_for_nifti.py ct_volume.nii.gz --patient-id ST-TEST-SYN --study-id STUDY-SYN-001 --synthetic"""
import argparse
import json
import os
import sys

import numpy as np

root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, root)
sys.path.insert(0, os.path.join(root, "tools"))
from check_nifti_header import check, read  # noqa: E402
from surgitwin_ct import export as exp  # noqa: E402

ap = argparse.ArgumentParser()
ap.add_argument("nifti"); ap.add_argument("--patient-id", required=True); ap.add_argument("--study-id", required=True)
ap.add_argument("--synthetic", action="store_true"); ap.add_argument("--contrast", default="non_contrast")
a = ap.parse_args()
n, problems, _ = check(a.nifti)
if problems:
    sys.exit("refusing: volume itself violates Contract 1: " + "; ".join(problems))
data = n["data"]
meta = exp.build_metadata(
    patient_id=a.patient_id, study_id=a.study_id, series_uid="SYNTHETIC" if a.synthetic else "UNKNOWN", data=data,
    affine=n["sform"], hu_slope_intercept={"slope": 1.0, "intercept": 0.0}, scan_date=None,
    contrast_phase=a.contrast, slice_thickness_mm=float(n["zooms"][2]),
    preprocessing={"denoised": False, "resampled": False, "windowed": False}, is_synthetic=a.synthetic,
    extras={"note": "metadata generated from an existing NIfTI by make_metadata_for_nifti.py"})
meta["produced_by"] = "member1 tools/make_metadata_for_nifti.py"
out = os.path.join(os.path.dirname(os.path.abspath(a.nifti)), "ct_metadata.json")
json.dump(meta, open(out, "w"), indent=2)
print("wrote", out)
