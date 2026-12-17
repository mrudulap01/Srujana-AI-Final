# `model_packages/kits23_real_nav` — Navigable KiTS23 Package Notes

Generated from `kits_pipeline/data/sample/kits23_case_00064` using `core.package_builder.build_patient_model_package(..., insert_synthetic_stone=True, add_generic_centerlines=True)`.
The non-navigable baseline package `model_packages/kits23_real` is untouched.

---

## Contents (`model_packages/kits23_real_nav/`)

- `kidney_left.glb`, `kidney_right.glb`, `tumor.glb`, `cyst.glb` (KiTS23 `case_00064` expert annotation meshes, uncentred RAS+ -> glTF metres)
- `stone_001.glb` (`provenance: synthetic_inserted`, `patient_specific: false`, `is_synthetic: true`)
- `centerlines.json` (`provenance: generic_supplement`, `patient_specific: false`, `radius_source: placeholder_not_measured`)
- `metadata.json` (`centerlines_file: "centerlines.json"`, `centerlines_source: "generic"`)

---

## Schema & Structural Validation

- `metadata.json` validates with **0 errors** against `docs/schema_proposal/model_package_metadata.schema.v1.1.json`.
- `centerlines.json` validates with **0 errors** against `team_m2/schemas/centerlines.schema.json`.
- `core.m2_generic.centerline.validate_document(centerlines)` returns `problems = []`, `warnings = []`.

---

## Geometry Audit (KiTS23 Sample + Unmodified Member 2 Generator)

| Check | Measured Output | Notes |
|---|---|---|
| Right pelvis hub (GLB m) | `[0.125142, -0.129061, -0.216992]` | Generated from right kidney CT mask |
| Right pelvis hub (Unity `(-x, y, z)` m) | `(-0.125142, -0.129061, -0.216992)` | `+0.128146 m` more `+X` than left hub (`-0.253288 m`) and `+0.063771 m` relative to `model_centroid_m` |
| Left pelvis hub (GLB m) | `[0.253288, -0.132176, -0.216315]` | Generated from left kidney CT mask |
| Left pelvis hub (Unity `(-x, y, z)` m) | `(-0.253288, -0.132176, -0.216315)` | Lateral order (`right.x > left.x` in Unity) is anatomically correct |
| `points_inside_mesh` (`kidney_right.glb`, right hub) | `False` | See hilum/EDT limitation below |
| `points_inside_mesh` (`kidney_left.glb`, left hub) | `False` | See hilum/EDT limitation below |
| Min / Max centerline radius | `1.614 mm` / `7.000 mm` | Clears `1.4 mm` check; placeholder values, NOT CT measurements |
| Ureter path lengths | Right `0.140244 m` (141 pts), Left `0.140917 m` (142 pts) | Both stop at CT FOV (`reaches_bladder: false`) |
| Stone-targeting calyx | `calyx_middle_left` (`0.018961 m`), `target_stone = "stone_001"` | Ends at synthetic `stone_001` inside `kidney_left` |

### Why KiTS23 `pelvis_hub` Falls Outside `points_inside_mesh` (Honest Gap Report)

1. **`core/m2_generic/generic_collecting_system.py` is unmodified Member 2 code** (`nudge(p, min_clear=4.0)` walks toward mask center-of-mass `c = world.mean(axis=0)` and falls back to `return c` if `clearance < 4.0 mm`).
2. **Real KiTS23 kidney masks segment parenchyma only (C-shaped cross-section around the hollow renal hilum)** with **5.0 mm** axial slice spacing:
   - Along the `nudge` segment (`p0 -> c`), maximum Euclidean distance transform inside the parenchyma mask is `2.90 mm` (`kidney_right`) and `0.70 mm` (`kidney_left`), both `< 4.0 mm`.
   - `c` itself sits at `EDT = 0.0 mm` inside the concave renal hilum pocket (4 ray intersections along `+Z`: `[-24.9, -3.5, +6.2, +23.3] mm` in `kidney_right`, `[-23.8, -4.1, +12.7, +23.4] mm` in `kidney_left`), which also triggers Member 2's own `6%–58%` outside-kidney-mask calyx warnings recorded in `centerlines.json["limitations"]` and `metadata.json["limitations"]`.
3. **Uncentred KiTS23 NIfTI origin:** `case_00064/imaging.nii.gz` sets voxel `(0,0,0)` at `(0,0,0) mm` with negative X direction (`-0.703125 mm/vx`), so all anatomical `x_R` values in this scan are negative (`[-283, -92] mm`). Without recentring (forbidden by Contract 2), Unity `+X` asymmetry appears relative to `model_centroid_m` and between sides (`hub_right.x - hub_left.x = +0.128 m > 0`), rather than `hub_right.x > 0` around world `x = 0`.
