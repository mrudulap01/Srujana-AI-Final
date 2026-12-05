"""Segmentation metrics vs a reference annotation.

These measure agreement with THAT reference only. They are not clinical accuracy.
"""
import numpy as np
from scipy import ndimage


def overlap_metrics(pred, ref):
    pred, ref = pred.astype(bool), ref.astype(bool)
    tp = float((pred & ref).sum())
    fp = float((pred & ~ref).sum())
    fn = float((~pred & ref).sum())
    dice = 2 * tp / (2 * tp + fp + fn) if (2 * tp + fp + fn) else 1.0
    iou = tp / (tp + fp + fn) if (tp + fp + fn) else 1.0
    sens = tp / (tp + fn) if (tp + fn) else 1.0
    prec = tp / (tp + fp) if (tp + fp) else 1.0
    return dict(dice=dice, iou=iou, sensitivity=sens, precision=prec)


def surface_metrics(pred, ref, spacing_mm):
    """Symmetric surface distances in mm (mean, 95th percentile Hausdorff, max Hausdorff)."""
    pred, ref = pred.astype(bool), ref.astype(bool)
    if not pred.any() or not ref.any():
        return dict(mean_surface_distance_mm=float("inf"), hausdorff_95_mm=float("inf"),
                    hausdorff_max_mm=float("inf"))
    sp = pred & ~ndimage.binary_erosion(pred)
    sr = ref & ~ndimage.binary_erosion(ref)
    d_to_ref = ndimage.distance_transform_edt(~sr, sampling=spacing_mm)
    d_to_pred = ndimage.distance_transform_edt(~sp, sampling=spacing_mm)
    d = np.concatenate([d_to_ref[sp], d_to_pred[sr]])
    return dict(mean_surface_distance_mm=float(d.mean()),
                hausdorff_95_mm=float(np.percentile(d, 95)),
                hausdorff_max_mm=float(d.max()))


def full_metrics(pred, ref, spacing_mm):
    out = overlap_metrics(pred, ref)
    out.update(surface_metrics(pred, ref, spacing_mm))
    return {k: round(float(v), 4) for k, v in out.items()}


def match_instances(pred_labels, ref_labels):
    """Match each predicted instance to the reference instance with the largest overlap.
    Returns {pred_label: ref_label or None}."""
    out = {}
    for p in np.unique(pred_labels):
        if p == 0:
            continue
        r = ref_labels[pred_labels == p]
        r = r[r > 0]
        out[int(p)] = int(np.bincount(r).argmax()) if r.size else None
    return out


# ------------------------------------------------------------------ stone-level (lesion-wise) metrics
SIZE_BANDS_MM = [("<3", 0, 3), ("3-5", 3, 5), ("5-10", 5, 10), (">10", 10, 1e9)]


def _equiv_diameter_mm(volume_mm3):
    return float((6.0 * volume_mm3 / np.pi) ** (1.0 / 3.0))


def stone_level_metrics(pred_labels, ref_labels, spacing_mm, min_overlap_voxels=1):
    """Lesion-wise detection metrics for stone instance maps (0 = background, 1..N = stones).

    A reference stone is DETECTED if some predicted stone overlaps it by >= min_overlap_voxels.
    A predicted stone with no overlap on any reference stone is a FALSE POSITIVE.
    Reported per size band (by equivalent diameter of the REFERENCE stone), because small stones are where
    thresholding fails and a single pooled number hides that.
    """
    vox = float(np.prod(spacing_mm))
    ref_ids = [int(i) for i in np.unique(ref_labels) if i > 0]
    pred_ids = [int(i) for i in np.unique(pred_labels) if i > 0]
    per_ref, matched_pred = [], set()
    for r in ref_ids:
        rm = ref_labels == r
        ov = pred_labels[rm]
        ov = ov[ov > 0]
        hit = [int(p) for p in np.unique(ov) if int((ov == p).sum()) >= min_overlap_voxels]
        matched_pred.update(hit)
        vol = float(rm.sum() * vox)
        entry = dict(ref_id=r, volume_mm3=round(vol, 2), equiv_diameter_mm=round(_equiv_diameter_mm(vol), 2),
                     detected=bool(hit))
        if hit:
            pm = np.isin(pred_labels, hit)
            pvol = float(pm.sum() * vox)
            c_ref = np.argwhere(rm).mean(0) * spacing_mm
            c_pred = np.argwhere(pm).mean(0) * spacing_mm
            entry.update(pred_volume_mm3=round(pvol, 2), volume_error_pct=round(100 * (pvol / vol - 1), 1),
                         centroid_error_mm=round(float(np.linalg.norm(c_ref - c_pred)), 2))
        per_ref.append(entry)
    fps = [p for p in pred_ids if p not in matched_pred]
    bands = {}
    for name, lo, hi in SIZE_BANDS_MM:
        sel = [e for e in per_ref if lo <= e["equiv_diameter_mm"] < hi]
        if sel:
            bands[name] = dict(n=len(sel), detected=sum(e["detected"] for e in sel),
                               sensitivity=round(sum(e["detected"] for e in sel) / len(sel), 3))
    det = [e for e in per_ref if e["detected"]]
    return dict(
        n_reference=len(ref_ids), n_predicted=len(pred_ids), detected=len(det),
        sensitivity=round(len(det) / len(ref_ids), 3) if ref_ids else None,
        false_positives=len(fps),
        mean_abs_volume_error_pct=round(float(np.mean([abs(e["volume_error_pct"]) for e in det])), 1) if det else None,
        mean_centroid_error_mm=round(float(np.mean([e["centroid_error_mm"] for e in det])), 2) if det else None,
        by_size_band=bands, per_reference_stone=per_ref)


REFERENCE_KINDS = {
    "human_annotation": "Agreement with a human reference annotation (itself imperfect). Still NOT clinical accuracy.",
    "synthetic_ground_truth": "Synthetic data: proves the code works, says nothing about real-scan performance.",
    "model_output": ("The reference is ANOTHER MODEL'S OUTPUT, not human annotation. This is a regression / reproducibility "
                     "check only. It does not measure accuracy."),
}
