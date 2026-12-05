"""Kidney segmentation step. Runs TotalSegmentator as a SEPARATE program (so it can live in its own Python
environment with PyTorch) or takes masks from a folder (e.g. masks corrected by hand in 3D Slicer, or test data).

Output: <out_dir>/kidney_right.nii.gz and kidney_left.nii.gz on exactly the CT's grid (same shape + affine).
"""
import os
import shutil
import subprocess

import nibabel as nib
import numpy as np
from nibabel.processing import resample_from_to

SIDES = ("kidney_right", "kidney_left")
PLAUSIBLE_ML = (20.0, 400.0)  # a single adult kidney; outside this we warn, we do not fail


class SegmentationError(Exception):
    pass


def find_totalseg(explicit: str | None = None) -> str:
    exe = explicit or os.environ.get("SURGITWIN_TOTALSEG") or shutil.which("TotalSegmentator")
    if not exe:
        raise SegmentationError(
            "TotalSegmentator not found. Install it in its own environment, then either put it on PATH or set "
            "SURGITWIN_TOTALSEG to its full path (e.g. D:\\ts_env\\Scripts\\TotalSegmentator.exe).")
    return exe


def run_segmentation(ct_path: str, out_dir: str, method: str = "totalsegmentator", fast: bool = True,
                     device: str = "gpu", exe: str | None = None) -> dict:
    os.makedirs(out_dir, exist_ok=True)
    ct = nib.load(ct_path)
    if method.startswith("folder:"):
        src = method.split(":", 1)[1]
        used = f"masks from folder {src}"
        for s in SIDES:
            p = os.path.join(src, f"{s}.nii.gz")
            if not os.path.isfile(p):
                raise SegmentationError(f"{p} not found")
            shutil.copy(p, os.path.join(out_dir, f"{s}.nii.gz"))
    elif method == "totalsegmentator":
        exe = find_totalseg(exe)
        cmd = [exe, "-i", ct_path, "-o", out_dir, "--roi_subset", "kidney_left", "kidney_right", "--device", device]
        if fast:
            cmd.append("--fast")   # 3 mm model: much lighter on a 4 GB GPU, coarser kidney boundary
        used = " ".join(cmd)
        r = subprocess.run(cmd, capture_output=True, text=True)
        if r.returncode != 0:
            raise SegmentationError(f"TotalSegmentator failed ({r.returncode}): {(r.stderr or r.stdout)[-1500:]}")
    else:
        raise SegmentationError(f"unknown segmentation method {method!r}")

    info = {"method": method, "command": used, "kidneys": {}, "warnings": []}
    zooms = np.array(ct.header.get_zooms()[:3], float)
    cents = {}
    for s in SIDES:
        p = os.path.join(out_dir, f"{s}.nii.gz")
        if not os.path.isfile(p):
            raise SegmentationError(f"segmentation produced no {s}.nii.gz")
        m = nib.load(p)
        if m.shape[:3] != ct.shape[:3] or not np.allclose(m.affine, ct.affine, atol=1e-3):
            m = resample_from_to(m, (ct.shape[:3], ct.affine), order=0)   # nearest neighbour keeps it a mask
            info["warnings"].append(f"{s}: mask was resampled onto the CT grid")
        a = np.asanyarray(m.dataobj) > 0
        if not a.any():
            raise SegmentationError(f"{s} is empty: kidney not found (is the scan cropped away from the abdomen?)")
        nib.save(nib.Nifti1Image(a.astype(np.uint8), ct.affine), p)
        ml = float(a.sum() * zooms.prod() / 1000.0)
        cents[s] = (nib.affines.apply_affine(ct.affine, np.argwhere(a).mean(0)))
        info["kidneys"][s] = {"volume_ml": round(ml, 1), "centroid_mm": [round(float(x), 1) for x in cents[s]]}
        if not PLAUSIBLE_ML[0] <= ml <= PLAUSIBLE_ML[1]:
            info["warnings"].append(f"{s}: volume {ml:.0f} mL is outside the usual {PLAUSIBLE_ML} range - check it")
    if cents["kidney_right"][0] <= cents["kidney_left"][0]:
        info["warnings"].append("kidney_right is not on the patient's right (+x) side: possible left/right flip or "
                                "orientation problem - verify before using")
    return info
