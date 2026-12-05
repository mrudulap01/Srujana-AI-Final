"""Compare detected stones (package metadata.json) with the planted truth.
  python compare_truth.py stone_ct.nii.gz.truth.json studies\\STUDY-X\\model\\patient_model\\metadata.json"""
import json, sys
import numpy as np
t = json.load(open(sys.argv[1])); m = json.load(open(sys.argv[2]))
print("stone detection:", m.get("stone_detection"))
stones = [s for s in m["structures"] if s["type"] == "stone"]
if not stones:
    sys.exit("NO stones detected (truth: %s mm3 at %s)" % (t["volume_mm3"], t["centre_ras_mm"]))
c = np.array(t["centre_ras_mm"])
best = min(stones, key=lambda s: np.linalg.norm(np.array(s["measurements"]["centroid_mm"]) - c))
ms = best["measurements"]; err = np.linalg.norm(np.array(ms["centroid_mm"]) - c)
print(f"detected {len(stones)} stone(s); closest = {best['id']}")
print(f"  position error : {err:.2f} mm   (voxel {t['voxel_mm']})")
print(f"  volume         : {ms['volume_mm3']:.1f} mm3 vs truth {t['volume_mm3']:.1f}  ({ms['volume_mm3']/t['volume_mm3']:.0%})")
print(f"  max diameter   : {ms['max_diameter_mm']:.1f} mm vs truth {max(t['size_mm']):.1f}")
extra = len(stones) - 1
print("  FALSE POSITIVES:", extra if extra > 0 else 0, "extra stone(s) detected" if extra > 0 else "")
