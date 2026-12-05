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
    # 2b. grid geometry. Contract 1 v1.1: Member 1 resamples oblique scans above 1 degree to an axis-aligned
    #     grid, so a delivered affine may carry up to 1 degree of rotation. Meshing applies the full affine, so
    #     small rotations are handled exactly. Shear (non-orthogonal axes) and larger rotations are rejected.
    lin = np.asarray(img.affine)[:3, :3]
    cn = np.sqrt((lin ** 2).sum(axis=0))
    unit = lin / cn
    if np.any(np.diag(lin) <= 0):
        problems.append("affine has a non-positive diagonal: not RAS+")
    elif np.abs(unit.T @ unit - np.eye(3)).max() > 1e-3:
        problems.append("affine has shear (non-orthogonal axes): resample to an axis-aligned RAS grid first")
    else:
        ang = float(np.degrees(np.arccos(np.clip(np.abs(np.diag(unit)), 0, 1))).max())
        if ang > 1.05:
            problems.append(f"affine is oblique by {ang:.1f} degrees (> 1): resample to an axis-aligned RAS grid first")
        elif ang > 0.05:
            warnings.append(f"affine carries {ang:.2f} degrees of rotation (<= 1 allowed); meshing applies it exactly")
    # 2c. HU rescale metadata: slope may be a number or the string "per_slice" (v1.1); the NIfTI itself must
    #     already be in HU either way. Extra keys in the metadata are allowed.
    rs = meta.get("hu_rescale")
    if isinstance(rs, dict):
        for key in ("slope", "intercept"):
            v = rs.get(key, 1.0 if key == "slope" else 0.0)
            if isinstance(v, str):
                if v != "per_slice":
                    problems.append(f'hu_rescale.{key} must be a number or "per_slice", got {v!r}')
            elif not isinstance(v, (int, float)) or (key == "slope" and v <= 0):
                problems.append(f"hu_rescale.{key} invalid: {v!r}")
        if rs.get("applied") is False:
            problems.append("hu_rescale.applied is false: volume must already be in Hounsfield Units")
    elif rs is not None:
        problems.append("hu_rescale must be an object")
    # 3. spacing
    zooms = np.array(img.header.get_zooms()[:3], dtype=float)
    if np.any(zooms <= 0) or np.any(zooms >= 10):
        problems.append(f"implausible voxel spacing {zooms.tolist()}")
    if "voxel_spacing_mm" in meta and not np.allclose(zooms, meta["voxel_spacing_mm"], atol=1e-3):
        problems.append("header spacing differs from metadata voxel_spacing_mm")
    if "shape_voxels" in meta and list(data.shape[:3]) != list(meta["shape_voxels"]):
        problems.append("data shape differs from metadata shape_voxels")
    if zooms[2] > 3.0:
        warnings.append(f"slice spacing {zooms[2]:.1f} mm: stones under ~5 mm will be unreliable (partial volume)")
    if zooms.max() / zooms.min() > 1.5:
        warnings.append(f"anisotropic voxels {zooms.tolist()}; mesh quality may suffer unless resampled")
    # 4. HU plausibility
    if meta.get("intensity_unit") != "HU":
        problems.append("intensity_unit is not HU")
    if not np.isfinite(data.astype(np.float64)).all():
        problems.append("volume contains NaN/Inf")
    else:
        lo, hi = float(data.min()), float(data.max())
        if -500 < lo < 0:
            warnings.append(f"min HU {lo}: no air-range values (cropped CT?). Fine if the volume is already in HU")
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
