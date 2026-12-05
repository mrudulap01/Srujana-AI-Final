SURGITWIN patient_model_TEST  -- SYNTHETIC TEST DATA, NOT A PATIENT SCAN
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
  kidney_right  right  centre=(+0.0548, +0.0050, -0.0300)  size=(0.0437 x 0.1099 x 0.0362)
  kidney_left   left   centre=(-0.0554, -0.0050, -0.0300)  size=(0.0394 x 0.0943 x 0.0332)
  stone_001     right  centre=(+0.0600, +0.0120, -0.0278)  size=(0.0093 x 0.0083 x 0.0078)
  stone_002     left   centre=(-0.0518, -0.0020, -0.0300)  size=(0.0078 x 0.0083 x 0.0063)
  stone_003     right  centre=(+0.0496, -0.0080, -0.0344)  size=(0.0034 x 0.0043 x 0.0034)

  PASS: the larger kidney (kidney_right) is on +X, stones sit inside their kidney, and the positions
        above match to within ~1 mm (0.001 m).
  FAIL: if kidney_right appears on -X, or the model is rotated 180 deg about Y, the importer is
        probably an old glTFast version. Report it to Member 2 before building anything on top.
  docs/unity/MirrorCheck.cs logs the same numbers (untested script; review it first).

CENTERLINES  (centerlines.json, see docs/04_centerlines_contract.md)  -- GENERIC PLACEHOLDER ANATOMY
  * Ureter path: bladder end -> renal pelvis hub. One path per calyx: hub -> calyx tip. Radius at every point.
  * Points are METRES in the GLB frame (+X patient LEFT). Unity position = (-x, y, z) of each JSON point.
    Apply the X sign flip ONCE in your loader; otherwise the paths are mirrored against the meshes.
  * Everything is provenance generic_supplement and radii are placeholders, not measurements.
  * Kidney meshes are solid; the calyx lumen is NOT a cavity inside them.
  * Check (Unity world space, parent at identity): each hub must lie INSIDE its kidney.
  right  pelvis hub  Unity = (+0.0454, +0.0050, -0.0300)   ureter 137 mm, 3 calyx branches
  left   pelvis hub  Unity = (-0.0461, -0.0050, -0.0300)   ureter 126 mm, 3 calyx branches
