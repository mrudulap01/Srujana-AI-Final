# SurgiTwin: Member 2 (AI segmentation and 3D reconstruction)

Every command below is run from this folder and was re-run from a clean copy of the zip. `<angle brackets>` are placeholders.
**Read `docs/07_STATUS_14_DELIVERABLES.md` first**: it states what is done, what is partial, and what is not validated.

## 0. Environment (separate venv; see env/SETUP.md for the PyTorch CPU/GPU choice and the pitfalls we hit)
    python env/check_env.py

## 1. Synthetic case, validation, package for Member 3 and the upload zip for Member 1 (SYNTHETIC data)
    python tools/make_synthetic_case.py --out test_data/synthetic_case_001
    python tools/validate_ct_input.py test_data/synthetic_case_001
    python -m surgitwin_recon.pipeline --case test_data/synthetic_case_001 --out patient_model_TEST
    python tools/write_package_readme.py patient_model_TEST
    python tools/build_patient_model_zip.py --case test_data/synthetic_case_001 --out patient_model.zip

`patient_model.zip` = `metadata.json` + bare `.glb` files at the zip root; IDs come from `ct_metadata.json`.
Options: `--with-centerlines`, `--with-collision`, `--segment-urinary --bone-mask <m.nii.gz>` (the last two only with a case that supports them).

## 2. A REAL CT with a real AI result (public sample, downloaded, not redistributed)
    python tools/fetch_real_sample.py --run-totalseg                  # CT + TotalSegmentator kidneys (needs weights, ~1.5 GB RAM)
    python -m surgitwin_recon.pipeline --case test_data/real_sample/processed --kidney-masks test_data/real_sample/ts_out --out /tmp/real_pkg
    python tools/evaluate_segmentation.py --pred test_data/real_sample/ts_out --ref-multilabel test_data/real_sample/example_seg_fast_UPSTREAM.nii.gz \
           --task total --reference-kind model_output --ct test_data/real_sample/example_ct_sm.nii.gz --out /tmp/regression

Your own public NIfTI CT: `python tools/nifti_to_processed.py --in ct.nii.gz --out <studies/ID/processed> --patient-id ST-P010 --study-id ID`,
then `python tools/segment_kidneys.py --ct <processed>/ct_volume.nii.gz --out <totalseg_out>`.

## 3. Collecting system (ureter, pelvis, calyces): see docs/05
    python tools/make_excretory_case.py --src test_data/synthetic_case_001 --out test_data/synthetic_excretory_001
    python -m surgitwin_recon.pipeline --case test_data/synthetic_excretory_001 --out /tmp/exc_pkg --segment-urinary \
           --bone-mask test_data/synthetic_excretory_001/gt/bone.nii.gz
    python tools/build_centerlines.py examples/centerline_spec_example/spec.json --out /tmp/centerlines.json     # from Slicer curves
    python tools/centerlines_to_slicer.py patient_model_TEST/centerlines.json --out slicer_curves/                # check over the CT

## 4. Expert correction in 3D Slicer: see docs/06
    python tools/apply_corrections.py --ct <ct> --ai <totalseg_out> --corrected <corrected_masks> --annotator "<name>" --out corrections_manifest.json
    python -m surgitwin_recon.pipeline --case <processed> --kidney-masks <totalseg_out> --corrected-masks <corrected_masks> \
           --corrections-manifest corrections_manifest.json [--corrected-stones <stones.nii.gz>] --out <dir>

## 5. MONAI / PyTorch stone model (toy smoke test; real training needs real annotated data and a GPU)
    python tools/train_stone_monai.py --mode synthetic --steps 80
    python tools/train_stone_monai.py --mode nifti --images "<imgs/*.nii.gz>" --labels "<labs/*.nii.gz>" --val-images ... --val-labels ... --steps 3000 --device cuda

## 6. Tests
    python -m pytest tests -q                                          # default run
    RUN_TOTALSEG_TEST=1 python -m pytest tests -q -k totalsegmentator  # opt-in: runs the real model (needs RAM and weights)

## Layout
`surgitwin_recon/` library - `tools/` command-line tools (+ `tools/slicer/` UNTESTED Slicer scripts) - `docs/` contracts 01-04 and
notes 05-08 - `schemas/` - `env/` - `evidence/` real-run outputs - `examples/` - `tests/`
