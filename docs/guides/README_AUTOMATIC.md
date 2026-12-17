# SurgiTwin – automatic CT -> 3D model (merged M1 + M2 + glue)

```
D:\surgitwin\
  m1\    Member 1: DICOM -> HU -> CT volume, FastAPI backend   (patched: auto model step after CT processing)
  m2\    Member 2: masks -> stones -> meshes -> GLB package     (patched: stone estimates, kidney scale)
  auto\  NEW: segmentation runner + one-command pipeline
  .venv\ your main environment (Python 3.14 is fine for everything EXCEPT TotalSegmentator, see step 1)
```

## What happens when a CT is uploaded
upload zip -> validate DICOM -> HU volume (NIfTI) -> **TotalSegmentator kidneys** -> stones (HU threshold inside kidneys)
-> meshes (marching cubes, volume-preserving) -> stone estimates -> GLB package -> validated + registered -> Unity can load it.
Everything runs as one background job (`POST /api/process`); poll `GET /api/process/{job}` / `GET /api/studies/{id}`.

## 1. Install TotalSegmentator in its OWN environment (one-time)
PyTorch may not yet ship wheels for Python 3.14 (not verified), so use Python 3.11 or 3.12 for this one:
```powershell
py -3.12 -m venv D:\ts_env
D:\ts_env\Scripts\activate
# install PyTorch with CUDA from https://pytorch.org (pick Windows / pip / CUDA), THEN:
pip install TotalSegmentator
deactivate
setx SURGITWIN_TOTALSEG "D:\ts_env\Scripts\TotalSegmentator.exe"      # then open a NEW terminal
```
First run downloads model weights (needs internet once). Check TotalSegmentator's licence terms for your use.
Your RTX 3050 (4 GB) -> keep the default **fast** mode (3 mm model). `--full-res` may run out of GPU memory; `--device cpu` always works, slower.

## 2. Try it WITHOUT a real CT (synthetic data, no TotalSegmentator needed)
```powershell
cd D:\surgitwin\auto
python make_dicom_from_nifti.py ..\m2\test_data\synthetic_case_001\ct_volume.nii.gz D:\sample_dicom
python run_auto.py D:\sample_dicom --patient-id ST-TEST --study-id STUDY-1 --out D:\studies --method folder:..\m2\test_data\synthetic_case_001\gt --synthetic
cd ..\m1
python scripts\e2e_check.py D:\sample_dicom ..\m2\test_data\synthetic_case_001\gt      # same flow through the real API
```

## 3. Real CT
```powershell
cd D:\surgitwin\auto
python run_auto.py D:\my_ct_dicom --patient-id ST-P001 --study-id STUDY-001 --out D:\studies
#   optional: --kidney-scale 1.2   --device cpu   --full-res
```
Output: `D:\studies\STUDY-001\model\patient_model\` (GLB files + metadata.json) and `patient_model.zip`; `auto_report.json` lists every stage, warnings and stone numbers.
Server mode: `cd m1 && uvicorn backend.app.main:app` (set `SEGMENTATION_DEVICE=cpu` etc. as environment variables if needed).

## What is exact, what is estimated
| Item | Status |
|---|---|
| Stone position, orientation, size (W/H/L, max diameter), volume, kidney shape | measured from the CT; accuracy limited by voxel size (small stones are approximate) |
| Stone composition, density, **weight**, **colour** | **ESTIMATES** from brightness via an editable table (`m2/surgitwin_recon/stone_props.py`). A CT is grayscale: true colour/weight cannot be measured. Needs urologist review |
| Kidney scale | `--kidney-scale`: kidney scaled about its centre, its stones move with it, stone SIZE unchanged; metadata flags the model as MODIFIED |

## Not done / known
- Never run on a real patient CT or with real TotalSegmentator in my tests (no GPU/weights in my sandbox) – the synthetic test uses ground-truth masks for the kidney step.
- Stone detection is a plain HU threshold (200): contrast agent or calcified vessels near the kidney can be mislabelled. Always eyeball the result in 3D Slicer.
- No ureter / renal pelvis / calyces yet (needed later for RIRS navigation, not for CT -> 3D model).
- One pre-existing M1 test (`test_api.py::test_patient_pseudonymisation...`) errors in its own fixture setup (module reload); the real API runs fine (see e2e_check).
- PostgreSQL, migrations, encryption: unchanged from M1 (SQLite default).


---
# v1.2 additions

## The model opens as separate pieces - why, and the fix
Each structure is saved as its own GLB (so Unity can show/hide the left kidney, right kidney and every stone individually).
They share ONE coordinate frame, so they line up when loaded together in Unity - but a normal viewer opens one file at a time.
**New:** every package now also contains `patient_model_combined.glb` - all structures in one file, correctly positioned relative to each other.
Open that one in https://gltf-viewer.donmccurdy.com or Blender. (Kidneys are deliberately semi-transparent so the stones show through;
some simple viewers draw transparency badly - use the viewer above or Blender.) Unity keeps using the individual GLBs listed in `metadata.json`.

## No stone dataset? Test with KiTS23 + a planted stone
KiTS23: 489 contrast-enhanced abdominal CTs (NIfTI) with kidney/tumour/cyst masks, open download, licence CC BY-NC-SA (non-commercial). It has NO stones,
so we plant one of known size/position/brightness and check that the pipeline recovers it.
```powershell
# download (official helper; it fetches the whole dataset - large - stop it or fetch only the cases you need)
git clone https://github.com/neheller/kits23 ; cd kits23 ; pip install -e . ; kits23_download_data
# case folder contains imaging.nii.gz and segmentation.nii.gz

cd D:\surgitwin\auto
# A) kidneys only (contrast scan -> stones off) with real TotalSegmentator
python run_auto.py --nifti D:\kits23\dataset\case_00010\imaging.nii.gz --patient-id ST-K10 --study-id KITS-10 --out D:\studies --no-stones --contrast portal_venous
# B) plant a stone inside the right kidney, on the same (RAS) grid the pipeline produced
python inject_stone.py D:\studies\KITS-10\processed\ct_volume.nii.gz D:\studies\KITS-10\segmentation\kidney_right.nii.gz D:\stone_case.nii.gz --size-mm 9 6 5 --hu 900 --rot-deg 30
# C) run the full pipeline on it - contrast scan, so use a high stone threshold (~400)
python run_auto.py --nifti D:\stone_case.nii.gz --patient-id ST-K10S --study-id KITS-10S --out D:\studies --stone-hu 400 --contrast portal_venous
# D) compare with the truth
python compare_truth.py D:\stone_case.nii.gz.truth.json D:\studies\KITS-10S\model\patient_model\metadata.json
```
Safety: if kidneys look contrast-enhanced and the stone threshold is too low, stone detection is SKIPPED (with a suggested threshold) instead of
inventing hundreds of fake stones. Residual risk: bright excreted contrast in the collecting system (delayed-phase scans) can still pass 400 HU.
What this does and doesn't prove: it tests kidney segmentation on real anatomy and the stone-measurement chain against known truth.
It does NOT prove detection of real stones (shape, texture, partial volume) - that still needs a real stone CT.

## New options
`--nifti FILE` (CT already NIfTI; reoriented to RAS by axis flips only, oblique scans rejected), `--hu-offset`, `--contrast`, `--stone-hu`, `--no-stones`.
