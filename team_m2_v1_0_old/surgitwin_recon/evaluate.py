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
