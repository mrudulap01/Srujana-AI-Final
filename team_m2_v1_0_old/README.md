# SurgiTwin - Member 2 workspace (AI Segmentation & 3D Reconstruction)

## Status
- [x] Step 1: contracts (docs/01-03, schemas/)
- [x] Step 2: synthetic test case + CT input validator
- [x] Step 3: reconstruction pipeline (surgitwin_recon/): stones (HU threshold baseline), VTK marching cubes,
      Trimesh optimisation (volume-preserving), GLB export, metadata.json, Dice/IoU/surface metrics
- [x] Step 4: 17 automated tests (tests/)
- [x] Step 5: patient_model_TEST/ for Member 3 (SYNTHETIC)
- [ ] NOT DONE: real TotalSegmentator run, Slicer correction, ureter/pelvis/calyx segmentation (Module 4),
      MONAI custom stone model, validation on real annotated CT, import test inside Unity

## Run
    pip install nibabel numpy scipy scikit-image vtk pyvista trimesh jsonschema pytest fast-simplification
    python tools/make_synthetic_case.py --out test_data/synthetic_case_001
    python tools/validate_ct_input.py test_data/synthetic_case_001
    python -m surgitwin_recon.pipeline --case test_data/synthetic_case_001 --out patient_model_TEST
    python -m pytest tests -q

Real data (after TotalSegmentator has produced kidney_left/right.nii.gz on Member 1's NIfTI):
    python -m surgitwin_recon.pipeline --case <processed folder> --kidney-masks <totalseg output> --out patient_model

Synthetic data is NOT patient data.
