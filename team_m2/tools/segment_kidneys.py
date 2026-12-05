#!/usr/bin/env python3
"""
AI kidney segmentation with TotalSegmentator + plausibility checks.

  python tools/segment_kidneys.py --ct <processed>/ct_volume.nii.gz --out <totalseg_out> [--fast] [--device cpu|cuda]

Writes kidney_left.nii.gz / kidney_right.nii.gz (same geometry as the CT) and ai_kidney_report.json.
Exit code 1 if the checks find a blocking problem (empty mask, geometry mismatch, left/right swap).
The `if __name__ == "__main__"` guard is REQUIRED: nnU-Net worker processes re-import this file.
"""
import argparse, os, sys
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--ct", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--fast", action="store_true", help="3 mm model: quicker, less accurate")
    ap.add_argument("--device", default="cpu")
    ap.add_argument("--threads", type=int, default=1)
    ap.add_argument("--skip-run", action="store_true", help="only check masks already in --out")
    a = ap.parse_args()
    from surgitwin_recon import kidney_ai
    if not a.skip_run:
        kidney_ai.run_totalsegmentator(a.ct, a.out, fast=a.fast, device=a.device, threads=a.threads)
    rep = kidney_ai.check_masks(a.ct, a.out)
    kidney_ai.write_report(rep, os.path.join(a.out, "ai_kidney_report.json"))
    for k, s in rep["structures"].items():
        print(f"  {k:13s} {s['volume_ml']:8.1f} mL  voxels={s['voxels']}")
    for w in rep["warnings"]:
        print("WARN :", w)
    for p in rep["problems"]:
        print("FAIL :", p)
    print("RESULT:", "OK" if rep["ok"] else "BLOCKED")
    sys.exit(0 if rep["ok"] else 1)


if __name__ == "__main__":
    main()
