#!/usr/bin/env python3
"""
Evaluate predicted masks against a reference and write a JSON + Markdown report.

Binary reference masks (one file per structure, same names as the predictions):
  python tools/evaluate_segmentation.py --pred ts_out --ref ref_masks --reference-kind human_annotation \
      --ct ct_volume.nii.gz --structures kidney_left kidney_right --out report
TotalSegmentator multilabel reference (labels decoded with TotalSegmentator's own class map):
  python tools/evaluate_segmentation.py --pred ts_out --ref-multilabel example_seg_fast.nii.gz --task total \
      --reference-kind model_output --ct ct.nii.gz --structures kidney_left kidney_right --out report
--reference-kind is REQUIRED so a report can never overstate what it shows.
"""
import argparse, json, os, sys
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
import nibabel as nib, numpy as np
from surgitwin_recon import evaluate


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--pred", required=True); ap.add_argument("--ct", required=True)
    ap.add_argument("--ref"); ap.add_argument("--ref-multilabel"); ap.add_argument("--task", default="total")
    ap.add_argument("--structures", nargs="+", default=["kidney_left", "kidney_right"])
    ap.add_argument("--reference-kind", required=True, choices=sorted(evaluate.REFERENCE_KINDS))
    ap.add_argument("--out", default="evaluation_report")
    a = ap.parse_args()
    ct = nib.load(a.ct); sp = [float(z) for z in ct.header.get_zooms()[:3]]
    refs = {}
    if a.ref_multilabel:
        from totalsegmentator.map_to_binary import class_map
        inv = {v: k for k, v in class_map[a.task].items()}
        ml = nib.load(a.ref_multilabel); arr = np.asanyarray(ml.dataobj)
        if ml.shape != ct.shape or not np.allclose(ml.affine, ct.affine, atol=1e-3):
            sys.exit("reference geometry differs from the CT")
        for s in a.structures:
            refs[s] = arr == inv[s]
    elif a.ref:
        for s in a.structures:
            refs[s] = np.asanyarray(nib.load(os.path.join(a.ref, f"{s}.nii.gz")).dataobj) > 0
    else:
        sys.exit("give --ref or --ref-multilabel")
    rep = dict(reference_kind=a.reference_kind, caveat=evaluate.REFERENCE_KINDS[a.reference_kind], ct=a.ct, structures={})
    for s in a.structures:
        pm = nib.load(os.path.join(a.pred, f"{s}.nii.gz"))
        if pm.shape != ct.shape or not np.allclose(pm.affine, ct.affine, atol=1e-3):
            sys.exit(f"{s}: prediction geometry differs from the CT")
        rep["structures"][s] = evaluate.full_metrics(np.asanyarray(pm.dataobj) > 0, refs[s], sp)
    os.makedirs(os.path.dirname(os.path.abspath(a.out)) or ".", exist_ok=True)
    json.dump(rep, open(a.out + ".json", "w"), indent=2)
    md = [f"# Segmentation evaluation", "", f"**Reference kind:** `{a.reference_kind}`", "", f"> {rep['caveat']}", "",
          "| Structure | Dice | IoU | Sensitivity | Precision | Mean surf. dist (mm) | HD95 (mm) | Hausdorff max (mm) |", "|---|---|---|---|---|---|---|---|"]
    for s, m in rep["structures"].items():
        md.append(f"| {s} | {m['dice']} | {m['iou']} | {m['sensitivity']} | {m['precision']} | {m['mean_surface_distance_mm']} | {m['hausdorff_95_mm']} | {m['hausdorff_max_mm']} |")
    open(a.out + ".md", "w").write("\n".join(md) + "\n")
    print("\n".join(md))


if __name__ == "__main__":
    main()
