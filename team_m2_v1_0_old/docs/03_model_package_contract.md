# Contract 3: Anatomical model package (Member 2 → Member 3)

**Status:** PROPOSED by Member 2. Member 3 to confirm. Version 1.0.
Schema: `schemas/model_package_metadata.schema.json`

## Folder layout

```
patient_model/
├── kidney_right.glb
├── kidney_left.glb
├── stone_001.glb          # one file per stone: stone_001, stone_002, ...
├── stone_002.glb
├── ureter.glb             # ONLY if visible and validated
├── renal_pelvis.glb       # ONLY if visible and validated
└── metadata.json
```

Rules:

1. **Only structures that actually exist for that patient are included.** Missing = file absent AND an entry in `not_available` with a reason. Member 3 must treat absence as normal, not as an error.
2. One GLB per structure so Member 3 can toggle visibility and select individually.
3. Each GLB has one mesh node named exactly the structure `id` (e.g. `stone_001`).
4. Coordinates, units and handedness: see `02_coordinate_convention.md`. Import with identity transforms.
5. Test packages have `"is_synthetic": true` and a `data_warning`. Member 3's UI should show a visible "SYNTHETIC / TEST DATA" label when this is true.

## What Member 3 reads from `metadata.json`

| Need | Field |
|---|---|
| What to load | `structures[].file`, `structures[].type`, `structures[].side` |
| Is it patient anatomy? | `structures[].patient_specific` and `provenance` (show generic anatomy in a different colour/label) |
| Info panel | `measurements.volume_mm3`, `max_diameter_mm`, `mean_hu`, `parent_kidney` |
| Which stone is in which kidney | `measurements.parent_kidney` |
| Collision / physics hints | `mesh_stats.watertight`, `vertices`, `faces` |
| Warnings to show | `limitations[]`, `not_available[]` |
| Camera recentring | `coordinate_system.model_centroid_m` |

## Provenance values (must be shown honestly)

| Value | Meaning |
|---|---|
| `synthetic_ground_truth` | Mask taken from the synthetic test generator (test packages only). Not an AI result, not patient data |
| `ai_generated` | Direct output of an AI model (e.g. TotalSegmentator), not reviewed |
| `threshold_derived` | HU threshold + connected components (baseline stone method) |
| `manually_corrected` | Edited by an expert in 3D Slicer |
| `generic_supplement` | Standard anatomy added because the scan did not show it. **Not patient-specific.** |
| `not_visible_in_scan` | Looked for, not usable (listed under `not_available`, no mesh) |

## Validation honesty

`validated: true` only when a reference annotation exists and the `validation` block is filled. Metrics such as Dice are agreement with *that reference*, not clinical accuracy. Synthetic-case metrics only prove the code works.

## Known limitation to display

A kidney mesh plus stone meshes does **not** give a continuous, navigable urinary lumen. Member 4's navigation needs either expert-reviewed geometry or clearly labelled generic supplementary anatomy. Member 2 will mark any such geometry `generic_supplement`.
