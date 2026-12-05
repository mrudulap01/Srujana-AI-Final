"""Baseline kidney-stone segmentation: HU threshold inside the kidney mask + connected components.

This is the BASELINE (docs: do not assume TotalSegmentator solves stones). It works best on
non-contrast CT. Contrast in the collecting system can exceed the threshold and be mislabelled.
"""
import numpy as np
from scipy import ndimage


def segment_stones(ct_hu, kidney_masks, spacing_mm, hu_threshold=200.0, min_volume_mm3=4.0):
    """
    ct_hu        : 3D array in HU
    kidney_masks : dict {"kidney_right": bool array, "kidney_left": bool array}
    returns      : (labels uint16 array, list of dict per stone) ordered by volume (largest first)
    """
    union = np.zeros(ct_hu.shape, dtype=bool)
    for m in kidney_masks.values():
        union |= m.astype(bool)

    candidate = (ct_hu >= hu_threshold) & union
    structure = ndimage.generate_binary_structure(3, 3)  # 26-connectivity
    lab, n = ndimage.label(candidate, structure=structure)

    vox_vol = float(np.prod(spacing_mm))
    found = []
    for i in range(1, n + 1):
        m = lab == i
        vol = m.sum() * vox_vol
        if vol < min_volume_mm3:
            continue
        parent = max(kidney_masks, key=lambda k: int((m & kidney_masks[k].astype(bool)).sum()))
        found.append(dict(mask=m, volume_mm3=vol, parent_kidney=parent, n_voxels=int(m.sum()),
                          mean_hu=float(ct_hu[m].mean()), max_hu=float(ct_hu[m].max())))
    found.sort(key=lambda d: -d["volume_mm3"])

    out = np.zeros(ct_hu.shape, dtype=np.uint16)
    stones = []
    for k, d in enumerate(found, start=1):
        out[d["mask"]] = k
        stones.append(dict(id=f"stone_{k:03d}", label=k, **{x: d[x] for x in d if x != "mask"}))
    return out, stones


LOW_CONFIDENCE_VOXELS = 3        # at or below this many voxels a "stone" cannot be told from noise or a small calcification
CONTRAST_MEDIAN_HU = 80.0        # kidney median above this => probably contrast-enhanced (non-contrast kidney is ~20-45 HU)


def assess_contrast(ct_hu, kidney_masks):
    """Median kidney HU as a crude contrast check. Non-contrast kidney parenchyma is roughly 20-45 HU;
    enhanced parenchyma or contrast-filled collecting system is far higher and breaks the stone threshold."""
    vals = np.concatenate([ct_hu[m.astype(bool)] for m in kidney_masks.values() if m.any()])
    med = float(np.median(vals)) if vals.size else float("nan")
    return dict(kidney_median_hu=round(med, 1), kidney_p90_hu=round(float(np.percentile(vals, 90)), 1) if vals.size else None,
                likely_contrast=bool(med > CONTRAST_MEDIAN_HU), threshold_hu=CONTRAST_MEDIAN_HU)


def touches_volume_edge(mask):
    idx = np.argwhere(mask)
    return [ax for ax in range(3) if idx[:, ax].min() == 0 or idx[:, ax].max() == mask.shape[ax] - 1]


def stones_from_labels(ct_hu, label_map, kidney_masks, spacing_mm, affine=None):
    """Stones from an EXPERT label map (e.g. corrected in 3D Slicer). Binary maps are split into 26-connected components.
    Stones need not lie inside a kidney (ureteral stones): `location` is 'intrarenal' if the stone overlaps a kidney mask,
    else 'extrarenal' and parent_kidney is the NEAREST kidney by centroid."""
    lab = np.asarray(label_map)
    if lab.max() <= 1:
        lab, _ = ndimage.label(lab > 0, structure=ndimage.generate_binary_structure(3, 3))
    vox = float(np.prod(spacing_mm))
    cents = {k: np.argwhere(m).mean(0) * np.asarray(spacing_mm) for k, m in kidney_masks.items() if m.any()}
    found = []
    for i in [int(v) for v in np.unique(lab) if v > 0]:
        m = lab == i
        ov = {k: int((m & kidney_masks[k].astype(bool)).sum()) for k in kidney_masks}
        intrarenal = max(ov.values()) > 0
        c = np.argwhere(m).mean(0) * np.asarray(spacing_mm)
        parent = max(ov, key=ov.get) if intrarenal else min(cents, key=lambda k: np.linalg.norm(cents[k] - c))
        found.append(dict(mask=m, volume_mm3=float(m.sum() * vox), parent_kidney=parent, n_voxels=int(m.sum()),
                          location="intrarenal" if intrarenal else "extrarenal",
                          mean_hu=float(ct_hu[m].mean()), max_hu=float(ct_hu[m].max())))
    found.sort(key=lambda d: -d["volume_mm3"])
    out = np.zeros(ct_hu.shape, dtype=np.uint16)
    stones = []
    for k, d in enumerate(found, start=1):
        out[d["mask"]] = k
        stones.append(dict(id=f"stone_{k:03d}", label=k, **{x: d[x] for x in d if x != "mask"}))
    return out, stones
