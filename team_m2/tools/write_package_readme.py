#!/usr/bin/env python3
"""Write README_TEST.txt for a patient_model package from its metadata.json / centerlines.json.
Usage: python tools/write_package_readme.py patient_model_TEST"""
import json, os, sys

pkg = sys.argv[1] if len(sys.argv) > 1 else "patient_model_TEST"
m = json.load(open(os.path.join(pkg, "metadata.json")))
rows = []
for s in m["structures"]:
    me = s["measurements"]; lo, hi = me["bbox_min_mm"], me["bbox_max_mm"]
    c = [(lo[0] + hi[0]) / 2e3, (lo[2] + hi[2]) / 2e3, (lo[1] + hi[1]) / 2e3]      # Unity (x_R, z_S, y_A)
    sz = [(hi[0] - lo[0]) / 1e3, (hi[2] - lo[2]) / 1e3, (hi[1] - lo[1]) / 1e3]
    rows.append(f"  {s['id']:<14}{s['side']:<7}centre=({c[0]:+.4f}, {c[1]:+.4f}, {c[2]:+.4f})  "
                f"size=({sz[0]:.4f} x {sz[1]:.4f} x {sz[2]:.4f})")

cl_txt = ""
cpath = os.path.join(pkg, "centerlines.json")
if os.path.isfile(cpath):
    d = json.load(open(cpath)); lines = []
    for side, s in d["sides"].items():
        hub = s["ureter"]["points_m"][-1]
        lines.append(f"  {side:<6} pelvis hub  Unity = ({-hub[0]:+.4f}, {hub[1]:+.4f}, {hub[2]:+.4f})   "
                     f"ureter {s['ureter']['length_m']*1000:.0f} mm, {len(s['calyces'])} calyx branches")
    cl_txt = f"""
CENTERLINES  (centerlines.json, see docs/04_centerlines_contract.md)  -- GENERIC PLACEHOLDER ANATOMY
  * Ureter path: bladder end -> renal pelvis hub. One path per calyx: hub -> calyx tip. Radius at every point.
  * Points are METRES in the GLB frame (+X patient LEFT). Unity position = (-x, y, z) of each JSON point.
    Apply the X sign flip ONCE in your loader; otherwise the paths are mirrored against the meshes.
  * Everything is provenance generic_supplement and radii are placeholders, not measurements.
  * Kidney meshes are solid; the calyx lumen is NOT a cavity inside them.
  * Check (Unity world space, parent at identity): each hub must lie INSIDE its kidney.
{chr(10).join(lines)}
"""

txt = f"""SURGITWIN patient_model_TEST  -- SYNTHETIC TEST DATA, NOT A PATIENT SCAN
=======================================================================
Made by Member 2 from tools/make_synthetic_case.py. Kidney shapes are the generator's ground-truth
masks (not an AI result). Stones are threshold-derived. No ureter / renal pelvis / calyx MESHES exist yet.

Files: kidney_right.glb, kidney_left.glb, stone_001..003.glb, metadata.json, centerlines.json
Structure -> file mapping, provenance, volumes and warnings are in metadata.json.

IMPORT RULES (see docs/02_coordinate_convention.md)
  * Use Unity glTFast >= 4.0 (com.unity.cloud.gltfast). Older versions rotate the model 180 deg.
  * Instantiate every GLB under ONE parent with identity transform (pos 0, rot 0, scale 1).
  * Units are metres. A kidney is ~0.1 m. Set the endoscope camera near clip very small.
  * Kidney material is semi-transparent (alpha 0.45, BLEND) so stones inside are visible.
  * Show a visible "SYNTHETIC / TEST DATA" label while metadata.is_synthetic is true.
  * Structures absent from the folder are listed in metadata.not_available. Not an error.

MIRROR CHECK  (expected Unity world-space renderer BOUNDS CENTRE, metres, parent at identity)
  Unity axes: +X = patient right, +Y = up/superior, +Z = anterior.
{chr(10).join(rows)}

  PASS: the larger kidney (kidney_right) is on +X, stones sit inside their kidney, and the positions
        above match to within ~1 mm (0.001 m).
  FAIL: if kidney_right appears on -X, or the model is rotated 180 deg about Y, the importer is
        probably an old glTFast version. Report it to Member 2 before building anything on top.
  docs/unity/MirrorCheck.cs logs the same numbers (untested script; review it first).
{cl_txt}"""
open(os.path.join(pkg, "README_TEST.txt"), "w").write(txt)
print("wrote", os.path.join(pkg, "README_TEST.txt"))
