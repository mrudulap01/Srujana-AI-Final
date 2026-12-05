"""Stored pixel values -> Hounsfield Units.   HU = stored * RescaleSlope + RescaleIntercept"""
from __future__ import annotations

import numpy as np

HU_MIN, HU_MAX = -1024, 3071  # contract: clip no tighter than this


def to_hu(stored, slope=1.0, intercept=0.0, pad_value=None, clip=(HU_MIN, HU_MAX)):
    """Convert stored values to HU. `slope`/`intercept` may be scalars or per-slice arrays
    (shape (n_slices,)) - scanners can vary them between slices. The input array is never modified.

    stored: ndarray [i, j, k]. pad_value: DICOM PixelPaddingValue (set to air = -1024 after conversion).
    Returns (hu, info). hu is int16 when the rescale is integral, else float32."""
    stored = np.asarray(stored)
    slope = np.asarray(slope, dtype=np.float64)
    intercept = np.asarray(intercept, dtype=np.float64)
    if slope.ndim:
        slope = slope.reshape(1, 1, -1)
    if intercept.ndim:
        intercept = intercept.reshape(1, 1, -1)
    if np.any(slope == 0):
        raise ValueError("RescaleSlope of 0 is invalid")
    hu = stored.astype(np.float64) * slope + intercept
    info = {"padding_voxels_replaced": 0, "clipped_voxels": 0}
    if pad_value is not None:
        mask = stored == pad_value
        info["padding_voxels_replaced"] = int(mask.sum())
        hu[mask] = HU_MIN
    if clip is not None:
        lo, hi = clip
        info["clipped_voxels"] = int(((hu < lo) | (hu > hi)).sum())
        hu = np.clip(hu, lo, hi)
    integral = bool(np.all(slope == np.round(slope)) and np.all(intercept == np.round(intercept)))
    if integral:
        hu = np.rint(hu).astype(np.int16)
        info["dtype"] = "int16"
    else:
        hu = hu.astype(np.float32)
        info["dtype"] = "float32"
    return hu, info


def verify_hu(hu) -> tuple:
    """Plausibility checks mirroring Member 2's validator. Returns (problems, warnings)."""
    problems, warnings = [], []
    a = np.asarray(hu)
    if not np.isfinite(a.astype(np.float64)).all():
        return ["volume contains NaN/Inf"], warnings
    lo, hi = float(a.min()), float(a.max())
    if lo > -500:
        problems.append(f"min HU {lo}: air (~-1000) expected - rescale probably not applied")
    if lo >= 0:
        problems.append("no negative values: looks like raw stored pixels, not HU")
    if hi < 300:
        warnings.append(f"max HU {hi}: no bone/stone-range values; volume may be windowed or clipped")
    return problems, warnings
