# Schema Proposal: `model_package_metadata.schema.v1.1.json` (For Member 2 Review)

**Proposed schema file:** `docs/schema_proposal/model_package_metadata.schema.v1.1.json`  
**Base schema (unchanged):** `team_m2/schemas/model_package_metadata.schema.json` (v1.0)

## Summary of Proposed Changes (2 Enum Additions Only)

To allow real clinical/public segmentation datasets like **KiTS23** (which segment kidney, tumor, and cyst from expert annotations) and **explicitly labeled synthetic simulation stones** (inserted for testing when real scans lack stones) to validate cleanly without mislabeling them as `"other"` or `"ai_generated"`, we propose **only two additive enum extensions** (100% backwards-compatible with v1.0):

### 1. Add `"tumor"` and `"cyst"` to `structures[].type` enum

- **v1.0 enum:** `["kidney", "stone", "ureter", "renal_pelvis", "calyx", "other"]`
- **v1.1 proposed enum:** `["kidney", "stone", "ureter", "renal_pelvis", "calyx", "tumor", "cyst", "other"]`
- **Rationale:** KiTS23 provides separate anatomical labels for renal tumors (label 2) and renal cysts (label 3). Grouping both under `"other"` loses clinical structure identity for Unity visibility toggles, colors, selection, and reporting.

### 2. Add `"expert_annotation"` and `"synthetic_inserted"` to `structures[].provenance` enum

- **v1.0 enum:**
  `["synthetic_ground_truth", "ai_generated", "manually_corrected", "threshold_derived", "generic_supplement", "not_visible_in_scan"]`
- **v1.1 proposed enum:**
  `["synthetic_ground_truth", "ai_generated", "manually_corrected", "threshold_derived", "generic_supplement", "not_visible_in_scan", "expert_annotation", "synthetic_inserted"]`
- **Rationale:**
  - **`expert_annotation`:** Distinguishes reference-standard human/expert annotations from public datasets (such as KiTS23 `case_00064` kidneys, tumor, and cyst) from `"synthetic_ground_truth"` (generated test phantoms), `"ai_generated"` (unreviewed model output), or `"manually_corrected"` (AI output edited in Slicer).
  - **`synthetic_inserted`:** Explicitly flags structures algorithmically inserted into an otherwise real-CT model (such as `stone_001.glb` placed in the `kidney_left` renal sinus for simulation testing). This prevents downstream UIs or reports from confusing a synthetic inserted stone with `"threshold_derived"` (measured from CT HU) or `"synthetic_ground_truth"`.

---

## Coordinate Source Note (Honest Implementation Detail)

- `kits_pipeline` loads CT/mask volumes with **SimpleITK**, whose native physical frame is **LPS (mm)** (`+X=Left, +Y=Posterior, +Z=Superior`).
- Before writing `metadata.json` measurements (`centroid_mm`, `bbox_min_mm`, `bbox_max_mm`) and exporting GLBs (`glb = (-x_R, z_S, y_A) * 0.001`), `kits_pipeline/core/package_builder.py` explicitly converts every vertex and coordinate from SimpleITK LPS mm to RAS+ mm via `ras = (-Lx, -Py, Sz)`.
- For `KiTS23 case_00064` (`imaging.nii.gz`, a NIfTI file whose native world frame is RAS+), converting SimpleITK LPS back via `(-Lx, -Py, Sz)` recovers `NIfTI RAS+ mm` exactly, so `coordinate_system.source = "NIfTI RAS+ mm"` is accurate for NIfTI inputs.
- **Future note for DICOM inputs:** When `kits_pipeline` processes a raw DICOM series (rather than NIfTI), `"NIfTI RAS+ mm"` would describe the converted RAS+ frame rather than the original DICOM file format; Member 2 may optionally consider relaxing `coordinate_system.source` from `"const": "NIfTI RAS+ mm"` to an enum such as `["NIfTI RAS+ mm", "DICOM LPS converted to RAS+ mm"]` in a future revision if DICOM-sourced packages are validated directly against this schema.
