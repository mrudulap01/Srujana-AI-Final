# Contract 4: Collecting-system centerlines (Member 2 → Member 4, Member 3 informed)

**Status:** PROPOSED by Member 2. Members 3 and 4 to confirm or amend. Version 1.0.
Schema: `schemas/centerlines.schema.json` · File: `centerlines.json` (sits next to `metadata.json`)

## What it is

For each kidney side: one **ureter path** that runs from the **bladder end up to the renal pelvis hub**, plus **one path per calyx** from the hub to the calyx tip. Every point has a lumen radius.

```
patient_model/
├── ...GLBs...
├── metadata.json          # has "centerlines_file": "centerlines.json"
└── centerlines.json
```

## Frame and units (read this twice)

- Points are in **metres**, in the **same frame as the GLB files**: `GLB = (−x_R, z_S, y_A) × 0.001`.
  GLB axes: **+X patient LEFT, +Y superior (up), +Z anterior**.
- **Unity is different.** glTFast ≥ 4.0 inverts X on import, so a mesh vertex that is `(x, y, z)` in the GLB sits at `(−x, y, z)` in Unity. The same applies to every centerline point.
  → **Unity position = (−x, y, z) of the JSON point**, under a parent with identity transform. The file states this in `coordinate_system.unity_from_glb = [-1, 1, 1]`.
- Apply that sign flip **once, in the loader**. If you use the JSON values directly in Unity, the paths appear mirrored left-to-right against the imported meshes.
- Test: for the test package, the right kidney's pelvis hub must land **inside the larger kidney on Unity +X**.

## Structure

```jsonc
{
  "schema_version": "1.0", "is_synthetic": true, "patient_id": "...", "study_id": "...",
  "coordinate_system": { "frame": "glb_m", "units": "metres", "unity_from_glb": [-1, 1, 1], ... },
  "sides": {
    "right": {
      "kidney_id": "kidney_right",
      "ureter": { "id": "ureter_right", "type": "ureter", "direction": "distal_to_proximal", ... },
      "calyces": [ { "id": "calyx_middle_right", "type": "calyx", "direction": "pelvis_to_tip",
                     "parent": { "path": "ureter_right", "index": 137 }, "target_stone": "stone_001", ... } ],
      "landmarks": [ { "name": "ureteropelvic_junction", "path": "ureter_right", "index": 119, "point_m": [...] },
                     { "name": "pelvis_hub",             "path": "ureter_right", "index": 137, "point_m": [...] } ]
    },
    "left": { ... }
  },
  "limitations": [ ... ]
}
```

Each path has parallel arrays of equal length:

| Field | Meaning |
|---|---|
| `points_m` | `[[x,y,z], ...]` ordered along the path, about 1 mm apart |
| `radii_m` | lumen radius at each point (metres) |
| `arclength_m` | cumulative distance from the first point (metres) |
| `length_m` | total length |

### Order and connectivity

- **Ureter:** index 0 = distal end (bladder side), last index = **renal pelvis hub**.
- **Calyx:** index 0 = the hub (identical to the ureter's last point), last = calyx tip.
- `parent.index` says which point of the parent the branch starts at. `landmarks` name the pelvis hub and the ureteropelvic junction.
- `target_stone` (calyx only): the id of the stone sitting at that calyx tip, matching `metadata.json`. The tip point equals the stone centroid.
- `ends.distal.reaches_bladder`: `false` means the ureter was cut off (CT field of view, or not visible) and does **not** end at the bladder.

## Provenance (mandatory, honest)

Every path carries `provenance_segments`: index ranges, each with one provenance value (`manually_corrected`, `ai_generated`, `generic_supplement`, `not_visible_in_scan`, …). A path that mixes real and guessed parts has several segments. `patient_specific` is true **only** if every segment is patient-specific.

In the **current test package everything is `generic_supplement`**, `radius_source = placeholder_not_measured`, and the file has `is_synthetic: true`. The anatomy is a template fitted inside the synthetic kidneys; it is **not** derived from a CT lumen.

## What Member 4 must NOT assume

1. **The radii are placeholders** (hub 7 mm, ureter 1.6 to 2.0 mm, calyx 2.5 to about 5 mm). Do not tune instrument constraints to them, and do not quote them as realistic.
2. **The kidney meshes are solid.** A calyx centerline runs *inside* `kidney_*.glb`, which has no internal cavity. Collision against the kidney mesh will block any instrument following the path. Navigation space must come from the centerline + radius (for example a tube generated from it), not from the kidney mesh interior. Say if you want Member 2 to generate lumen tube meshes.
3. **The ureter stops at the CT edge**, not at the bladder, in the synthetic case.
4. **The left test stone sits only about 6.6 mm from the pelvis hub**, so it behaves like a pelvic stone, not a calyceal one. The right kidney has one stone in the middle calyx and one in the lower calyx.
5. Centerlines do not model anatomical variation (duplicated systems, strictures, dilatation) or tissue deformation.

## Loading in Unity (UNTESTED, written without Unity)

```csharp
// Requires the Newtonsoft JSON package (com.unity.nuget.newtonsoft-json). JsonUtility cannot read float[][].
using System.IO; using System.Linq; using Newtonsoft.Json.Linq; using UnityEngine;

static Vector3[] ToUnity(JToken points) =>
    points.Select(p => new Vector3(-(float)p[0], (float)p[1], (float)p[2])).ToArray();   // X inverted, once

var doc = JObject.Parse(File.ReadAllText(path));
var ureter = ToUnity(doc["sides"]["right"]["ureter"]["points_m"]);
var radii  = doc["sides"]["right"]["ureter"]["radii_m"].Select(r => (float)r).ToArray();
```

## Producing REAL centerlines later (3D Slicer)

1. Load the CT NIfTI from Member 1. Do not apply any transform to it.
2. **Markups → Curve.** Click control points along the ureter from the **bladder end up to the renal pelvis hub**, then, as separate curves, one per calyx **starting at the hub**. Save each as `.mrk.json`.
3. For radii: segment the lumen where visible and save it as NIfTI in the CT's geometry. The radius is then the distance to the nearest non-lumen voxel (maximum inscribed sphere, the quantity VMTK centerlines report). Without a lumen mask the file records a flagged constant placeholder radius.
4. Write a small spec JSON (format in `surgitwin_recon/slicer_import.py`), including `generic_ranges_mm` for any stretch you could not see, and run
   `python tools/build_centerlines.py spec.json --out centerlines.json`.
5. **Check:** `python tools/centerlines_to_slicer.py centerlines.json --out curves/` and load the curves over the CT in Slicer to confirm they sit inside the lumen.

VMTK (SlicerVMTK extension) can extract centerlines from a lumen segmentation between chosen end points. This repository has not been tested with its output, so verify the export format before relying on it.

Slicer curves and lumen masks are only usable where the collecting system is visible. On non-contrast CT the ureter and calyces often are not; that is what `generic_supplement` and `not_visible_in_scan` are for.
