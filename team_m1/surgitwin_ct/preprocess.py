"""Preprocessing: denoise, window/normalise, resample, and before/after comparison.

Rule from Contract 1: the PRIMARY ct_volume.nii.gz is never denoised, windowed or normalised.
Anything derived goes to a separate file, and `compare_volumes` quantifies what changed so we can show
that no anatomical information was lost (PDF Module 5)."""
from __future__ import annotations

import numpy as np
from scipy import ndimage

from .geometry import resample_spacing, voxel_to_world, voxel_spacing


def denoise(hu, method: str = "gaussian", sigma_mm=0.7, spacing=(1, 1, 1), median_size: int = 3):
    """Edge-aware-ish light denoising. Gaussian sigma is given in mm so it is scanner independent."""
    a = np.asarray(hu, dtype=np.float32)
    if method == "gaussian":
        sig = np.asarray(sigma_mm, dtype=float) / np.asarray(spacing, dtype=float)
        return ndimage.gaussian_filter(a, sigma=sig)
    if method == "median":
        return ndimage.median_filter(a, size=median_size)
    raise ValueError(f"unknown denoise method {method!r}")


def window(hu, level: float = 40.0, width: float = 400.0):
    """Clip to [level-width/2, level+width/2] and scale to 0..1 (float32). For viewing / ML only."""
    lo, hi = level - width / 2.0, level + width / 2.0
    return ((np.clip(np.asarray(hu, dtype=np.float32), lo, hi) - lo) / (hi - lo)).astype(np.float32)


def normalise_minmax(hu, lo: float = -1024.0, hi: float = 3071.0):
    return ((np.clip(np.asarray(hu, dtype=np.float32), lo, hi) - lo) / (hi - lo)).astype(np.float32)


def make_isotropic(hu, affine, target_mm=None, order: int = 1):
    """Resample to isotropic voxels (default: the smallest current spacing)."""
    sp = voxel_spacing(affine)
    target = float(sp.min()) if target_mm is None else float(target_mm)
    out, aff = resample_spacing(hu, affine, [target] * 3, order=order)
    return out, aff


def compare_volumes(original, original_affine, processed, processed_affine,
                    stone_hu: float = 200.0, tissue_range=(-100.0, 300.0)) -> dict:
    """Quantify what preprocessing changed. Works when shapes differ (resampling) by comparing
    world-space statistics, and voxel-wise when shapes match."""
    o, p = np.asarray(original, dtype=np.float32), np.asarray(processed, dtype=np.float32)
    res = {}
    if o.shape == p.shape and np.allclose(original_affine, processed_affine, atol=1e-6):
        d = p - o
        res["same_grid"] = True
        res["mean_abs_diff_hu"] = float(np.abs(d).mean())
        res["p99_abs_diff_hu"] = float(np.percentile(np.abs(d), 99))
        res["max_abs_diff_hu"] = float(np.abs(d).max())
        go = np.sqrt(sum(g ** 2 for g in np.gradient(o)))
        gp = np.sqrt(sum(g ** 2 for g in np.gradient(p)))
        res["edge_strength_ratio"] = float(gp.mean() / max(go.mean(), 1e-6))  # <1 = blurring
    else:
        res["same_grid"] = False
    # world-space, grid independent: physical volume of high-density material (stones/bone)
    vox_o = abs(np.linalg.det(np.asarray(original_affine)[:3, :3]))
    vox_p = abs(np.linalg.det(np.asarray(processed_affine)[:3, :3]))
    vo, vp = (o >= stone_hu).sum() * vox_o, (p >= stone_hu).sum() * vox_p
    res["dense_volume_mm3_original"], res["dense_volume_mm3_processed"] = float(vo), float(vp)
    res["dense_volume_change_pct"] = float(100.0 * (vp - vo) / vo) if vo > 0 else 0.0
    res["max_hu_original"], res["max_hu_processed"] = float(o.max()), float(p.max())
    for name, vol, aff in (("original", o, original_affine), ("processed", p, processed_affine)):
        idx = np.argwhere(vol >= stone_hu)
        res[f"dense_centroid_mm_{name}"] = voxel_to_world(aff, idx).mean(axis=0).tolist() if len(idx) else None
    if res["dense_centroid_mm_original"] and res["dense_centroid_mm_processed"]:
        res["dense_centroid_shift_mm"] = float(np.linalg.norm(
            np.array(res["dense_centroid_mm_original"]) - np.array(res["dense_centroid_mm_processed"])))
    # noise: measured only in the ERODED interior of soft tissue so blurred edges do not pollute it
    if res["same_grid"]:
        lo, hi = tissue_range
        core = ndimage.binary_erosion((o > lo) & (o < hi), iterations=3)
        if core.sum() > 100:
            res["interior_noise_std_original"] = float(o[core].std())
            res["interior_noise_std_processed"] = float(p[core].std())
    return res


def acceptable(report: dict, max_dense_change_pct: float = 10.0, max_centroid_shift_mm: float = 1.0,
               max_hu_drop: float = 300.0) -> tuple:
    """Gate: did preprocessing (probably) preserve stones/bone and their location? Returns (ok, reasons).
    Denoising legitimately lowers the single-voxel max HU of tiny stones, hence the generous max_hu_drop.
    NOTE: at a FIXED threshold, smoothing makes small stones look bigger (partial-volume effect). This is why
    the primary volume is never denoised, and why `stone_hu` should be near the half-maximum of the stones."""
    reasons = []
    if abs(report.get("dense_volume_change_pct", 0.0)) > max_dense_change_pct:
        reasons.append(f"dense-material volume changed {report['dense_volume_change_pct']:.1f}%")
    if report.get("dense_centroid_shift_mm", 0.0) > max_centroid_shift_mm:
        reasons.append(f"dense-material centroid moved {report['dense_centroid_shift_mm']:.2f} mm")
    if report["max_hu_original"] - report["max_hu_processed"] > max_hu_drop:
        reasons.append("peak HU dropped substantially (small stones may be washed out)")
    return (not reasons), reasons
