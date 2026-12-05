"""AI kidney segmentation (TotalSegmentator) + checks that the masks can be trusted by the pipeline.

TotalSegmentator labels follow patient anatomy: `kidney_right` is the patient's RIGHT kidney.
In RAS+ world space that kidney has the larger x. check_masks() verifies this on every run, because a
silent left/right swap would mirror the whole surgical model.

Nothing here claims clinical accuracy. Reports describe plausibility (geometry, side, size, truncation),
not agreement with a reference annotation. Accuracy needs reference masks (see evaluate.py).
"""
import json
import os

import nibabel as nib
import numpy as np
from scipy import ndimage

KIDNEY_ROIS = ("kidney_left", "kidney_right")
# plausible adult kidney volume range in mL (very wide on purpose: this is a sanity net, not a diagnosis)
PLAUSIBLE_ML = (40.0, 400.0)


def run_totalsegmentator(ct_path, out_dir, fast=False, device="cpu", roi_subset=KIDNEY_ROIS, threads=1):
    """Run TotalSegmentator and return the output folder.

    IMPORTANT: call this from a real script guarded by `if __name__ == "__main__":`. nnU-Net starts worker
    processes that re-import the main module; from stdin or an unguarded script they die with
    'Background workers died'. Needs the totalsegmentator package and downloaded weights.
    """
    from totalsegmentator.python_api import totalsegmentator  # lazy: heavy import, optional dependency

    os.makedirs(out_dir, exist_ok=True)
    totalsegmentator(ct_path, out_dir, fast=fast, device=device, roi_subset=list(roi_subset),
                     nr_thr_resamp=threads, nr_thr_saving=threads, quiet=True)
    missing = [r for r in roi_subset if not os.path.isfile(os.path.join(out_dir, f"{r}.nii.gz"))]
    if missing:
        raise RuntimeError(f"TotalSegmentator did not write: {missing}")
    return out_dir


def _largest_component_fraction(mask):
    lab, n = ndimage.label(mask, structure=ndimage.generate_binary_structure(3, 3))
    if n == 0:
        return 0.0, 0
    sizes = ndimage.sum(mask, lab, range(1, n + 1))
    return float(sizes.max() / sizes.sum()), int(n)


def check_masks(ct_path, mask_dir, rois=KIDNEY_ROIS):
    """Plausibility report for AI kidney masks. Returns a dict; report['ok'] is False if anything blocks use."""
    ct = nib.load(ct_path)
    zooms = np.array(ct.header.get_zooms()[:3], dtype=float)
    vox_ml = float(np.prod(zooms)) / 1000.0
    rep = {"ct": os.path.basename(ct_path), "structures": {}, "problems": [], "warnings": []}
    cent = {}
    for r in rois:
        p = os.path.join(mask_dir, f"{r}.nii.gz")
        if not os.path.isfile(p):
            rep["problems"].append(f"{r}: mask file missing")
            continue
        m = nib.load(p)
        if m.shape[:3] != ct.shape[:3] or not np.allclose(m.affine, ct.affine, atol=1e-3):
            rep["problems"].append(f"{r}: mask geometry differs from the CT (shape/affine): resample to the CT first")
            continue
        a = np.asanyarray(m.dataobj) > 0
        s = {"voxels": int(a.sum()), "volume_ml": round(float(a.sum()) * vox_ml, 2)}
        if a.sum() == 0:
            rep["problems"].append(f"{r}: empty mask (kidney not found or outside the field of view)")
            rep["structures"][r] = s
            continue
        frac, ncomp = _largest_component_fraction(a)
        idx = np.argwhere(a)
        s["centroid_mm"] = [round(float(v), 2) for v in (ct.affine @ np.append(idx.mean(0), 1))[:3]]
        s["components"], s["largest_component_fraction"] = ncomp, round(frac, 3)
        touch = [ax for ax in range(3) if idx[:, ax].min() == 0 or idx[:, ax].max() == a.shape[ax] - 1]
        s["touches_volume_edge_axes"] = touch
        if frac < 0.9:
            rep["warnings"].append(f"{r}: {100*(1-frac):.0f}% of the mask is outside the largest component")
        if touch:
            rep["warnings"].append(f"{r}: mask touches the volume edge on axes {touch}: kidney is probably cut off by the field of view")
        if not (PLAUSIBLE_ML[0] <= s["volume_ml"] <= PLAUSIBLE_ML[1]):
            rep["warnings"].append(f"{r}: volume {s['volume_ml']} mL outside {PLAUSIBLE_ML}: partial kidney, cyst, atrophy or wrong structure")
        cent[r] = np.array(s["centroid_mm"])
        rep["structures"][r] = s
    if "kidney_right" in cent and "kidney_left" in cent:
        if not cent["kidney_right"][0] > cent["kidney_left"][0]:
            rep["problems"].append("LEFT/RIGHT SWAPPED: kidney_right is not on the patient's right (+x in RAS). Do not use.")
    rep["ok"] = not rep["problems"]
    return rep


def write_report(rep, path):
    with open(path, "w") as f:
        json.dump(rep, f, indent=2)
