#!/usr/bin/env python3
"""
SurgiTwin - Member 2 - Synthetic CT test-case generator.

Creates a SYNTHETIC abdominal-style CT volume (NOT patient data) plus ground-truth
masks, following the Member 1 -> Member 2 contract (see docs/ct_metadata_spec.md).

Outputs (in --out):
  ct_volume.nii.gz              CT in Hounsfield Units (int16), RAS+ affine, mm
  ct_metadata.json              geometry + provenance (contract with Member 1)
  gt/kidney_right.nii.gz        ground-truth masks (uint8)
  gt/kidney_left.nii.gz
  gt/stones_labels.nii.gz       instance labels 1..N (uint16)
  gt/ground_truth.json          stone centres/radii/HU in world mm (for test assertions)

Orientation: NIfTI RAS+  (+x = patient RIGHT, +y = ANTERIOR, +z = SUPERIOR).
The case is deliberately ASYMMETRIC (right kidney larger, 2 stones right, 1 left)
so that left/right mirroring bugs are detectable by tests.
"""
import argparse
import datetime
import json
import os

import nibabel as nib
import numpy as np


def ellipsoid_mask(world, centre, radii, rot=None):
    d = world - np.asarray(centre, dtype=np.float32)[:, None, None, None]
    if rot is not None:
        d = np.tensordot(rot, d, axes=(1, 0))
    r = np.asarray(radii, dtype=np.float32)[:, None, None, None]
    return ((d / r) ** 2).sum(axis=0) <= 1.0


def rot_z(deg):
    a = np.deg2rad(deg)
    return np.array([[np.cos(a), -np.sin(a), 0], [np.sin(a), np.cos(a), 0], [0, 0, 1]])


STONES = [
    dict(centre=(60, -28, 12), radii=(5.0, 4.0, 4.0), hu=1100.0, side="right"),
    dict(centre=(50, -34, -8), radii=(2.0, 2.0, 2.0), hu=600.0, side="right"),  # tiny (4 mm)
    dict(centre=(-52, -30, -2), radii=(4.0, 3.5, 3.5), hu=850.0, side="left"),
]


def build(shape=(160, 160, 120), spacing=(1.5, 1.5, 2.0), seed=7):
    rng = np.random.default_rng(seed)
    nx, ny, nz = shape
    sx, sy, sz = spacing

    # RAS+ affine, origin chosen so the volume centre sits near world (0,0,0)
    origin = np.array([-(nx - 1) * sx / 2, -(ny - 1) * sy / 2, -(nz - 1) * sz / 2])
    affine = np.diag([sx, sy, sz, 1.0])
    affine[:3, 3] = origin

    ii, jj, kk = np.meshgrid(np.arange(nx), np.arange(ny), np.arange(nz), indexing="ij")
    vox = np.stack([ii, jj, kk]).astype(np.float32)
    world = np.tensordot(affine[:3, :3].astype(np.float32), vox, axes=(1, 0)) \
        + affine[:3, 3].astype(np.float32)[:, None, None, None]

    hu = np.full(shape, -1000.0, dtype=np.float32)  # air

    body = ellipsoid_mask(world, (0, 0, 0), (140, 95, 400))
    hu[body] = 40.0  # soft tissue
    fat = body & ~ellipsoid_mask(world, (0, 0, 0), (110, 70, 400))
    hu[fat] = -90.0  # fat ring
    spine = ellipsoid_mask(world, (0, -55, 0), (22, 20, 400))
    hu[spine] = 350.0  # vertebral body

    # Kidneys: RAS+ => patient-right kidney at +x. Asymmetric on purpose.
    k_right = ellipsoid_mask(world, (55, -30, 5), (22, 18, 55), rot_z(-15))
    k_left = ellipsoid_mask(world, (-55, -30, -5), (20, 16, 48), rot_z(15))
    hu[k_right | k_left] = 32.0  # non-contrast parenchyma

    labels = np.zeros(shape, dtype=np.uint16)
    for n, s in enumerate(STONES, start=1):
        m = ellipsoid_mask(world, s["centre"], s["radii"])
        hu[m] = s["hu"]
        labels[m] = n

    hu += rng.normal(0, 8.0, size=shape).astype(np.float32)  # CT-like noise
    hu = np.clip(np.rint(hu), -1024, 3071).astype(np.int16)

    gt = dict(
        kidney_right=k_right.astype(np.uint8),
        kidney_left=k_left.astype(np.uint8),
        stones_labels=labels,
    )
    return hu, affine, gt


def _save(arr, affine, path, dtype=None):
    img = nib.Nifti1Image(arr, affine)
    img.set_qform(affine, code=1)
    img.set_sform(affine, code=1)
    if dtype is not None:
        img.header.set_data_dtype(dtype)
    nib.save(img, path)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default="test_data/synthetic_case_001")
    ap.add_argument("--seed", type=int, default=7)
    a = ap.parse_args()

    shape, spacing = (160, 160, 120), (1.5, 1.5, 2.0)
    hu, affine, gt = build(shape, spacing, a.seed)

    os.makedirs(os.path.join(a.out, "gt"), exist_ok=True)
    _save(hu, affine, os.path.join(a.out, "ct_volume.nii.gz"), np.int16)
    for name, arr in gt.items():
        _save(arr, affine, os.path.join(a.out, "gt", f"{name}.nii.gz"))

    meta = {
        "schema_version": "1.0",
        "is_synthetic": True,
        "data_warning": "SYNTHETIC TEST DATA - not a patient scan",
        "patient_id": "ST-TEST-SYN",
        "study_id": "STUDY-SYN-001",
        "series_instance_uid": "SYNTHETIC",
        "volume_file": "ct_volume.nii.gz",
        "shape_voxels": list(shape),
        "voxel_spacing_mm": list(spacing),
        "orientation_code": "RAS",
        "origin_mm": [round(float(v), 4) for v in affine[:3, 3]],
        "affine_ras": affine.tolist(),
        "intensity_unit": "HU",
        "hu_rescale": {"slope": 1.0, "intercept": 0.0, "applied": True},
        "dtype": "int16",
        "preprocessing": {"denoised": False, "resampled": False, "windowed": False},
        "created_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"),
        "produced_by": "tools/make_synthetic_case.py",
    }
    with open(os.path.join(a.out, "ct_metadata.json"), "w") as f:
        json.dump(meta, f, indent=2)

    truth = {
        "coordinate_system": "NIfTI RAS+ world mm (+x right, +y anterior, +z superior)",
        "stones": [
            dict(id=i + 1, centre_mm=list(s["centre"]), radii_mm=list(s["radii"]),
                 mean_hu=s["hu"], side=s["side"],
                 analytic_volume_mm3=round(4 / 3 * np.pi * float(np.prod(s["radii"])), 3))
            for i, s in enumerate(STONES)
        ],
    }
    with open(os.path.join(a.out, "gt", "ground_truth.json"), "w") as f:
        json.dump(truth, f, indent=2)

    print(f"Wrote synthetic case to {a.out}")
    print(f"  shape={shape} spacing={spacing} mm, HU range [{hu.min()}, {hu.max()}]")
    for k, v in gt.items():
        print(f"  gt {k}: {int((v > 0).sum())} voxels")


if __name__ == "__main__":
    main()
