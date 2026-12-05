# Member 2: honest status of the 14 deliverables

Reviewed against the evidence in this repository. "Done" means implemented, tested and demonstrated; it does **not** mean
clinically validated. Nothing here has been compared with a human reference annotation on real CT.

| # | Deliverable | Status | Evidence | What is still missing |
|---|---|---|---|---|
| 1 | PyTorch and MONAI setup | **Done** | `evidence/environment/` (checker output, pinned versions); MONAI 3D U-Net trained for real on CPU: `evidence/ai_training_smoke_test/` | Repeat on your own machine (GPU for real training). Smoke tests train a TOY network on synthetic data only |
| 2 | TotalSegmentator evaluation | **Partial** | Ran on a REAL CT; plausibility checks; regression vs upstream output: Dice 0.975 / 0.964 (`evidence/real_ct_sample/`, labelled `model_output`, so NOT an accuracy figure) | Accuracy against human reference masks (needs KiTS23 / TotalSegmentator dataset / Zenodo 6042410 with references) |
| 3 | Right kidney segmentation | **Done (one real case, unvalidated)** | AI mask on real CT, side check passed, overlay image | More cases; reference-based Dice |
| 4 | Left kidney segmentation | **Done (one real case, unvalidated)** | same | same |
| 5 | Kidney stone segmentation | **Partial** | HU-threshold baseline (tested on synthetic; on the real CT it flagged 3 candidates of 1 to 4 voxels. Two (1 and 2 voxels) are marked low confidence; the third (4 voxels, peak 1092 HU) is a plausible small stone or calcification. NONE is confirmed as a stone); expert-label path; MONAI training code tested on synthetic data | A real stone model needs real annotated data (Zenodo 6042410 access) and a GPU |
| 6 | Urinary structure segmentation | **Partial** | Classical excretory-phase extractor + visibility gate (`docs/05`). Synthetic: ureter 0.5 mm, 5 of 6 calyces. Real non-contrast CT: correctly "not visible" | Not tested on real excretory CT. Collecting system on non-contrast CT stays mostly `not_visible_in_scan` / generic |
| 7 | 3D Slicer correction workflow | **Partial** | Ingest, diff, provenance and refusal rules tested with a SIMULATED edit (`docs/06`) | The Slicer GUI work itself, and the two Slicer scripts are untested inside Slicer. No real expert correction exists yet |
| 8 | Segmentation evaluation | **Done (tooling)** | Dice, IoU, sensitivity, precision, surface distance, HD95, Hausdorff; lesion-wise stone metrics by size band; reference-kind guard | Real numbers need real reference annotations |
| 9 | VTK mesh generation | **Done** | VTK marching cubes via PyVista; volume-matched; exact under a rotated affine; closed at the field-of-view edge (found and fixed on real data) | |
| 10 | PyVista mesh optimization | **Done (with a note)** | Contouring in PyVista; smoothing (Taubin) and decimation via Trimesh with volume preservation; inspection report; collision proxies | PyVista's own decimation is not used |
| 11 | Trimesh validation | **Done** | Watertight, winding, non-manifold, degenerate faces, Euler number, triangle quality, boundary edges before repair, in every mesh's metadata | |
| 12 | GLB/GLTF export | **Done** | Khronos glTF validator: 0 errors; accepted and served by Member 1's UNMODIFIED upload API (synthetic and real packages) | Not imported into Unity yet (Member 3's mirror check) |
| 13 | Anatomical metadata manifest | **Done** | `metadata.json` + `centerlines.json` with provenance, limitations, quality, schemas | |
| 14 | Reconstruction tests | **Done** | 70 automated tests (69 in the default run + 1 opt-in test that runs the real model), re-run from a clean copy of the zip; the coordinate-mapping and centerline checks were mutation-tested (a deliberately wrong axis mapping and misplaced calyces are caught) | |

**By this count 10 of 14 are done (some with caveats) and 4 are partial.** The partial ones are partial because they need data,
a human expert or a GUI that this environment cannot provide, not because code is missing.

## What changed the AI claim
The kidneys in `patient_model_TEST` are still the synthetic generator's ground truth. The kidneys in
`evidence/real_ct_sample/patient_model` are a **TotalSegmentator result on a real CT** (provenance `ai_generated`).

## Problems found by running real data (and fixed)
1. Meshes of structures cut by the field of view were open. Now closed with a flagged cap; volume reported as an underestimate.
2. Stone threshold labelled excreted contrast as stone (volumes 10x too big). Now guarded; every stone marked low confidence.
3. Meshing ignored a small affine rotation (0.5 mm error at 1 degree). Now exact. Validator aligned with Member 1's 1 degree rule.
4. Tiny candidate "stones" of 3 voxels or fewer are flagged low confidence with a limitation, not silently reported. A 4-voxel candidate is not flagged but is still unverified.

## Limits you must keep stating
Unvalidated on real annotated data; one real CT; stones and contrast cannot be separated by HU alone; the kidney meshes are solid
(the calyx lumen is not a cavity inside them); the ureter ends at the visible contrast or the field of view, not at the bladder.
