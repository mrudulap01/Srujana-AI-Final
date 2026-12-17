# Schema Validation Gaps: `model_packages/kits23_real/metadata.json`

Validated against: `team_m2/schemas/model_package_metadata.schema.json` (JSON Schema Draft 2020-12) using Python `jsonschema 4.26.0`.

## Summary

- **`model_packages/m2_synthetic/metadata.json`**: **PASS** (0 validation errors).
- **`model_packages/kits23_real/metadata.json`**: **FAIL** (8 direct Draft 2020-12 validator errors, plus nested object/field mismatches inside `coordinate_system`, `source_ct`, and `structures` that are masked because `structures` is a dict instead of an array).

---

## 1. Direct `jsonschema` Validator Errors on `kits23_real/metadata.json`

| # | JSON Path | Schema Path | Exact Validation Error | What the Schema Expects | What `kits23_real` Has Instead |
|---|---|---|---|---|---|
| 1 | `<root>` | `required` | `'schema_version' is a required property` | `"schema_version": "1.0"` (const `"1.0"`) | Missing (`"package_format": "SurgiTwin Patient Model Package v1"` is present instead) |
| 2 | `<root>` | `required` | `'is_synthetic' is a required property` | `"is_synthetic": boolean` | Missing at root (only `structures.stone_001.synthetic: true` exists) |
| 3 | `<root>` | `required` | `'patient_id' is a required property` | `"patient_id": string` | Missing |
| 4 | `<root>` | `required` | `'study_id' is a required property` | `"study_id": string` | Missing |
| 5 | `<root>` | `required` | `'coordinate_system' is a required property` | `"coordinate_system": object` (see Section 2) | Missing (split across `"coordinate_convention"`, `"transform"`, and `"units"` / `"source_units"`) |
| 6 | `<root>` | `required` | `'source_ct' is a required property` | `"source_ct": object` (see Section 2) | Missing (`"source_dataset"` object is present instead) |
| 7 | `<root>` | `required` | `'limitations' is a required property` | `"limitations": array of strings` (`minItems: 1`) | Missing |
| 8 | `structures` | `properties.structures.type` | `{...} is not of type 'array'` | `"structures": array of structure objects` | Object/dictionary keyed by structure name (`"kidney_left"`, `"kidney_right"`, `"tumor"`, `"cyst"`, `"stone_001"`) |

---

## 2. Nested Field & Format Mismatches (Beyond Top-Level Short-Circuit)

Because `coordinate_system` and `source_ct` are absent and `structures` failed its `type: array` check, the schema validator does not automatically recurse into their sub-properties. Inspecting `kits23_real/metadata.json` field-by-field reveals the following additional gaps:

### 2.1 `coordinate_system` (missing object; `kits23_real` uses `coordinate_convention` + `transform` + `units`)

| Expected Schema Field | Expected Type / Constraint | `kits23_real` Equivalent / Gap |
|---|---|---|
| `coordinate_system.source` | const `"NIfTI RAS+ mm"` | `coordinate_convention.source` is `"LPS (mm): +X=Left, +Y=Posterior, +Z=Superior"` (different string AND LPS vs RAS+ source convention) |
| `coordinate_system.glb_axes` | `string` | `coordinate_convention.exported` (`"glTF 2.0 right-handed +Y up (m): +X=Left, +Y=Superior, +Z=Anterior"`) |
| `coordinate_system.unity_axes_after_gltfast` | `string` | Missing |
| `coordinate_system.units` | const `"metres"` | Top-level `units` is `"m"` (does not match const `"metres"`) |
| `coordinate_system.glb_vertex_formula` | `string` | `transform.formula` (`"x_gltf = (Lx - cx) / 1000, y_gltf = (Sz - cz) / 1000, z_gltf = -(Py - cy) / 1000"`) — also note `kits23_real` centers coordinates on `combined kidney centroid`, whereas `team_m2` schema does not center vertices (`glb_vertex_formula` uses NIfTI origin) |
| `coordinate_system.model_centroid_m` | `array` of 3 `number`s | Missing (`transform.center_offset_gltf_m` is the subtracted offset, not `model_centroid_m`) |

### 2.2 `source_ct` (missing object; `kits23_real` uses `source_dataset`)

| Expected Schema Field | Expected Type / Constraint | `kits23_real` Equivalent / Gap |
|---|---|---|
| `source_ct.volume_file` | `string` | `source_dataset.ct_file` (`"imaging.nii.gz"`) |
| `source_ct.voxel_spacing_mm` | `array` of 3 `number`s | `source_dataset.voxel_spacing_mm` (`[5.0, 0.703125, 0.703125]`) |
| `source_ct.shape_voxels` | `array` of 3 `integer`s | `source_dataset.ct_dimensions_zyx` (`[512, 512, 53]`) |
| `source_ct.contrast_phase` *(optional)* | `string` | Missing |

### 2.3 `structures[]` Items (for each of `kidney_left`, `kidney_right`, `tumor`, `cyst`, `stone_001`)

The schema requires each item in the `structures` array to have: `id`, `type`, `file`, `provenance`, `validated`, `measurements`, `mesh_stats`.

| Expected Schema Field | Expected Type / Constraint | `kits23_real` Equivalent / Gap |
|---|---|---|
| `structures[].id` | `string` | Missing as a field inside each object (encoded only as the outer dictionary key) |
| `structures[].type` | enum: `["kidney", "stone", "ureter", "renal_pelvis", "calyx", "other"]` | Missing (note: `"tumor"` and `"cyst"` would need `"other"`, since they are not in the enum) |
| `structures[].side` *(optional)* | enum: `["left", "right", "unknown", null]` | Missing |
| `structures[].file` | `string` matching `\.glb$` | Present (`"kidney_left.glb"`, etc.) |
| `structures[].provenance` | enum: `["synthetic_ground_truth", "ai_generated", "manually_corrected", "threshold_derived", "generic_supplement", "not_visible_in_scan"]` | Invalid enum values: `"ground-truth annotation from KiTS23"` and `"SYNTHETIC – inserted for simulation testing, not a patient finding"` |
| `structures[].patient_specific` *(optional)* | `boolean` | Missing |
| `structures[].validated` | `boolean` | Missing |
| `structures[].measurements` | object requiring `volume_mm3` (number), `centroid_mm` ([3 numbers]), `bbox_min_mm` ([3 numbers]), `bbox_max_mm` ([3 numbers]) | Missing nested `measurements` object; flat metre/mL fields are used instead (`volume_m3`, `volume_ml`, `surface_area_m2`, `centroid_m`, `bounds_min_m`, `bounds_max_m`, `bbox_size_m`) |
| `structures[].mesh_stats` | object requiring `vertices` (int), `faces` (int), `watertight` (bool) | Missing nested `mesh_stats` object; `vertices`, `faces`, `watertight` are flat keys directly on each structure object |
| `structures[].validation` *(optional)* | `object` or `null` | Missing |

### 2.4 Optional Top-Level Fields Missing in `kits23_real`

- `created_utc` (`string`)
- `produced_by` (`string`)
- `data_warning` (`string`, recommended when synthetic stone is included)
- `not_available` (`array` of `{type, reason}` objects, e.g., documenting absent `ureter`, `renal_pelvis`, `calyx`)
