#!/usr/bin/env python3
"""
Compare masks corrected in 3D Slicer with the AI masks and write corrections_manifest.json.

  python tools/apply_corrections.py --ct processed/ct_volume.nii.gz --ai totalseg_out --corrected corrected_masks \
         --annotator "A. Name" --tool "3D Slicer 5.x" --out corrections_manifest.json

Then build the package from the corrected masks:
  python -m surgitwin_recon.pipeline --case processed --kidney-masks totalseg_out \
         --corrected-masks corrected_masks --corrections-manifest corrections_manifest.json --out patient_model
"""
import argparse, os, sys
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
from surgitwin_recon import corrections

ap = argparse.ArgumentParser()
ap.add_argument("--ct", required=True); ap.add_argument("--ai", required=True); ap.add_argument("--corrected", required=True)
ap.add_argument("--structures", nargs="+", default=["kidney_left", "kidney_right"])
ap.add_argument("--annotator", required=True); ap.add_argument("--tool", default="3D Slicer (version not recorded)")
ap.add_argument("--protocol-version", default="1.0"); ap.add_argument("--reviewed-unchanged", nargs="*", default=[])
ap.add_argument("--notes", default=""); ap.add_argument("--out", default="corrections_manifest.json")
a = ap.parse_args()
stats = corrections.compare(a.ct, a.ai, a.corrected, a.structures)
corrections.write_manifest(a.out, stats, a.annotator, a.tool, a.protocol_version, a.reviewed_unchanged, a.notes)
for s, v in stats.items():
    print(f"{s:13s} {v['provenance']:18s} +{v['voxels_added']} -{v['voxels_removed']} voxels, volume {v['volume_change_pct']:+.2f}%, Dice vs AI {v['dice_corrected_vs_ai']}")
print("wrote", a.out)
