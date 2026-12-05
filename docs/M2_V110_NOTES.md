# Member 2 v1.1.0 Delivery Notes (`team_m2`)

Updated from `team_m2` v1.0 (backed up to `team_m2_v1_0_old/`) to Member 2 v1.1.0 (`D:\Downloads\SurgiTwin_Member2_v1.1.0\SurgiTwin_Member2_v1.1.0`).

---

## 1. What Changed from v1.0

1. **Collecting-System Centerlines (`Contract 4`):**
   - Added `surgitwin_recon/centerline.py`, `centerline_eval.py`, `generic_collecting_system.py`, `slicer_import.py`, and `urinary.py`.
   - Added `schemas/centerlines.schema.json` (copied to `docs/schema_proposal/centerlines.schema.json`) and `docs/04_centerlines_contract.md`.
   - Updated `schemas/model_package_metadata.schema.json` with optional `centerlines_file` and `centerline_warnings` fields.
   - `model_packages/m2_synthetic` (previously `m2_synthetic_old/`, without centerlines) now contains `centerlines.json` alongside the GLBs and `metadata.json`.
2. **Real-CT AI Evidence Package (`model_packages/m2_real_ai_one_case`):**
   - Added `evidence/real_ct_sample/patient_model` containing TotalSegmentator kidney meshes (`provenance: "ai_generated"`) and HU-threshold stone candidates (`stone_001..003`, `provenance: "threshold_derived"`) on one real CT.
   - Added `model_packages/m2_real_ai_one_case/README.md` with the mandatory non-clinical disclaimer.
3. **Additional Pipeline & Tooling Modules:**
   - Added `kidney_ai.py` (TotalSegmentator wrapper), `corrections.py` (3D Slicer diff/provenance manifest workflow, `docs/06_slicer_correction_workflow.md`), `nifti_import.py`, `package.py`, `evaluate.py` (lesion-wise stone metrics), and `patient_model.zip` at `team_m2/patient_model.zip`.
   - Expanded tests from 17 (`test_pipeline.py`) to 70 automated tests (`test_centerlines.py`, `test_new_modules.py`, `test_package.py`, `test_pipeline.py`).
4. **Docs Added / Updated in `docs/`:**
   - `04_centerlines_contract.md`, `05_module4_urinary_collecting_system.md`, `06_slicer_correction_workflow.md`, `07_STATUS_14_DELIVERABLES.md`, `08_findings_for_member1.md`.
   - `01_ct_input_contract.md` differed from the v1.0 copy, so v1.1.0 was preserved separately as `docs/m2v110_01_ct_input_contract.md`.
   - `02_coordinate_convention.md` and `03_model_package_contract.md` were byte-identical to v1.0.

---

## 2. Where Centerlines Live

- **Synthetic test package:** `model_packages/m2_synthetic/centerlines.json` (and `team_m2/patient_model_TEST/centerlines.json`).
- **Schema & contract:** `team_m2/schemas/centerlines.schema.json` (mirrored to `docs/schema_proposal/centerlines.schema.json`) and `docs/04_centerlines_contract.md`.
- **Example Slicer curve spec:** `team_m2/examples/centerline_spec_example/`.
- **Structure inside `centerlines.json`:** Organized under `sides.left` and `sides.right`, each containing:
  - `ureter`: distal-to-proximal (`points_m`, `radii_m`, `arclength_m`, `length_m`, `provenance_segments`), ending at `pelvis_hub`.
  - `calyces`: list (`calyx_upper_*`, `calyx_middle_*`, `calyx_lower_*`), each starting at `pelvis_hub` and ending at the calyx tip (`target_stone` set where a stone sits).
  - `landmarks`: `ureteropelvic_junction` and `pelvis_hub`.

---

## 3. Unity Sign-Flip Rule (`glTFast >= 4.0`)

From `docs/04_centerlines_contract.md` (`coordinate_system.unity_from_glb = [-1, 1, 1]`):

- `centerlines.json` stores points in **metres in the GLB frame** (`+X` = patient left, `+Y` = superior, `+Z` = anterior).
- `glTFast >= 4.0` inverts **X** on GLB import to convert right-handed glTF to left-handed Unity (`+X` = patient right, `+Y` = superior, `+Z` = anterior).
- Therefore, in Unity (under a parent with identity transform):
  ```text
  Unity position = (-x, y, z) of each centerline point
  ```
- **Apply this sign flip ONCE in the Unity JSON loader.** Using JSON coordinates directly without negating `x` mirrors all centerline paths left-to-right relative to the imported GLBs.

---

## 4. Honest Limits (from `team_m2/docs/07_STATUS_14_DELIVERABLES.md`)

- **10 of 14 deliverables done (with caveats), 4 partial** (deliverables 2, 5, 6, 7 are partial due to missing annotated clinical datasets, excretory CT test cases, and manual 3D Slicer GUI runs).
- **Unvalidated on real annotated data:** Nothing in `team_m2` has been compared against human reference annotations on real CT. TotalSegmentator regression on the single real CT (Dice 0.975 / 0.964) is `model_output` agreement against upstream TotalSegmentator, **not** clinical accuracy.
- **One real CT only (`m2_real_ai_one_case`):** Kidneys are unvalidated `ai_generated` output; the 3 flagged stone candidates (1 to 4 voxels, two marked low confidence, one 4-voxel 1092 HU candidate) are **unconfirmed** and not patient findings.
- **Stones vs contrast:** HU thresholding cannot separate stones from excreted contrast or calcifications by intensity alone.
- **Solid kidney meshes:** `kidney_left.glb` and `kidney_right.glb` are solid outer hulls with **no internal calyx/pelvis cavity** — scope collision against the kidney mesh would block navigation; navigation space must be derived from centerlines + radii (or lumen meshes).
- **Placeholder radii & clipped ureters in `m2_synthetic`:** `centerlines.json` in `patient_model_TEST` uses `generic_supplement` template paths with `placeholder_not_measured` radii (1.628–7.000 mm), and ureters stop at the CT field-of-view boundary rather than reaching the bladder.
- **Not yet imported into Unity:** Khronos glTF validator passed with 0 errors and Member 1's upload API accepted the packages, but Member 3/4 Unity import & mirror checks on v1.1.0 packages have not been executed inside Unity yet.
