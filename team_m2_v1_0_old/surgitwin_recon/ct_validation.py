#!/usr/bin/env python3
"""
Validate a Member 1 CT delivery against docs/01_ct_input_contract.md.

Usage:  python tools/validate_ct_input.py <folder containing ct_volume.nii.gz + ct_metadata.json>
Exit code 0 = pass, 1 = fail. Prints every problem found (not just the first).
Works for synthetic and real data. Member 1 can run it on their own exporter output.
"""
import json
import os
import sys

import nibabel as nib
import numpy as np

REQUIRED_KEYS = ["schema_version", "patient_id", "study_id", "volume_file", "shape_voxels",
                 "voxel_spacing_mm", "orientation_code", "affine_ras", "intensity_unit",
                 "hu_rescale", "preprocessing"]


def validate(folder):
    problems, warnings = [], []
    meta_path = os.path.join(folder, "ct_metadata.json")
    if not os.path.isfile(meta_path):
        return [f"missing {meta_path}"], warnings
    meta = json.load(open(meta_path))

    for k in REQUIRED_KEYS:
        if k not in meta:
            problems.append(f"metadata missing key: {k}")
    vol_path = os.path.join(folder, meta.get("volume_file", "ct_volume.nii.gz"))
    if not os.path.isfile(vol_path):
        return problems + [f"missing volume file {vol_path}"], warnings

    img = nib.load(vol_path)
    data = np.asanyarray(img.dataobj)

    # 1. affine matches metadata
    if "affine_ras" in meta:
        if not np.allclose(img.affine, np.array(meta["affine_ras"]), atol=1e-3):
            problems.append("NIfTI affine does not match metadata affine_ras")
    # sform/qform agreement
    if not np.allclose(img.get_sform(), img.get_qform(), atol=1e-3):
        problems.append("sform and qform disagree")
    # 2. orientation
    codes = nib.aff2axcodes(img.affine)
    if codes != ("R", "A", "S"):
        problems.append(f"orientation is {codes}, expected ('R','A','S')")
    # 3. spacing
    zooms = np.array(img.header.get_zooms()[:3], dtype=float)
    if np.any(zooms <= 0) or np.any(zooms >= 10):
        problems.append(f"implausible voxel spacing {zooms.tolist()}")
    if "voxel_spacing_mm" in meta and not np.allclose(zooms, meta["voxel_spacing_mm"], atol=1e-3):
        problems.append("header spacing differs from metadata voxel_spacing_mm")
    if "shape_voxels" in meta and list(data.shape[:3]) != list(meta["shape_voxels"]):
        problems.append("data shape differs from metadata shape_voxels")
    if zooms.max() / zooms.min() > 1.5:
        warnings.append(f"anisotropic voxels {zooms.tolist()}; mesh quality may suffer unless resampled")
    # 4. HU plausibility
    if meta.get("intensity_unit") != "HU":
        problems.append("intensity_unit is not HU")
    if not np.isfinite(data.astype(np.float64)).all():
        problems.append("volume contains NaN/Inf")
    else:
        lo, hi = float(data.min()), float(data.max())
        if lo > -500:
            problems.append(f"min HU {lo} but air (~-1000) expected: HU rescale probably not applied")
        if hi < 300:
            warnings.append(f"max HU {hi}: no bone/stone-range values; was the volume windowed or clipped?")
        if lo >= 0:
            problems.append("no negative values: looks like raw stored pixels, not HU")
        if meta.get("preprocessing", {}).get("windowed"):
            problems.append("volume flagged as windowed; stone detection needs the full HU range")
    return problems, warnings


if __name__ == "__main__":
    folder = sys.argv[1] if len(sys.argv) > 1 else "test_data/synthetic_case_001"
    probs, warns = validate(folder)
    for w in warns:
        print("WARN :", w)
    for p in probs:
        print("FAIL :", p)
    print("RESULT:", "PASS" if not probs else "FAIL")
    sys.exit(1 if probs else 0)
