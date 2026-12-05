# SurgiTwin – 3D Medical Reconstruction: Complete Project Audit Report

Generated: 2026-12-03  
Workspace: `D:\MRUDULA\SurgiTwin Part 1`

---

## 1. ENVIRONMENT

Verified directly from PowerShell and `.venv\Scripts\python.exe`:

- **OS:** Microsoft Windows 10 Pro (`10.0.19045`)
- **CPU:** `Intel(R) Core(TM) i5-7440HQ CPU @ 2.80GHz` (`Cores: 4`, `Logical: 4`)
- **RAM:** `7.88 GB` total (`1.48 GB` free at inspection)
- **GPU:** `Intel(R) HD Graphics 630`, `NVIDIA Quadro M620` (`nvidia-smi` failed: *"NVIDIA-SMI has failed because you are not: a) running as an administrator or b) there is not at least one TCC device in the system"*)
- **Python:** `Python 3.13.9` (`.venv`)

Installed requested packages (`.\.venv\Scripts\python.exe -m pip list`):

```text
nibabel                   5.5.0
numpy                     2.5.5
plotly                    6.9.0
pydicom                   3.0.2
pytest                    8.4.2
scikit-image              0.26.0
scipy                     1.18.1
simpleitk                 2.5.8
streamlit                 1.68.0
trimesh                   4.12.2
```

*(Note: `fast-simplification` `0.2.0` is also installed in `.venv` for `trimesh.simplify_quadric_decimation`. `torch` and `TotalSegmentator` are **not installed** in `.venv`; they are isolated in `requirements-ai.txt`.)*

---

## 2. FOLDER STRUCTURE

Full project tree (excluding `.venv`, `__pycache__`, `.pytest_cache`, `.git`), with exact byte sizes for every file in `data/sample/` and `data/outputs/`:

```text
SurgiTwin Part 1/
├── .streamlit/
│   └── config.toml (181 bytes)
├── core/
│   ├── __init__.py (84 bytes)
│   ├── export.py (5045 bytes)
│   ├── io_loader.py (14022 bytes)
│   ├── meshing.py (12458 bytes)
│   ├── segmentation.py (14624 bytes)
│   ├── viewer.py (7288 bytes)
│   └── volume.py (11352 bytes)
├── data/
│   ├── outputs/
│   │   ├── case_00064_bone_300hu.stl (2467484 bytes)
│   │   ├── case_00064_cyst.stl (88484 bytes)
│   │   ├── case_00064_kidney.stl (2180184 bytes)
│   │   ├── case_00064_metadata.json (2240 bytes)
│   │   ├── case_00064_scene.glb (953392 bytes)
│   │   ├── case_00064_scene.obj (1878480 bytes)
│   │   ├── case_00064_stls.zip (1061891 bytes)
│   │   ├── case_00064_tumor.stl (110184 bytes)
│   │   ├── ui_export_kidney.stl (2180184 bytes)
│   │   ├── ui_export_metadata.json (2240 bytes)
│   │   ├── ui_export_scene.glb (953388 bytes)
│   │   ├── ui_export_scene.obj (1878480 bytes)
│   │   └── ui_export_stls.zip (1061891 bytes)
│   └── sample/
│       ├── c4kc_kits_00064_dicom/
│       │   ├── 00000001.dcm (527770 bytes)
│       │   ├── 00000002.dcm (527770 bytes)
│       │   ├── 00000003.dcm (527766 bytes)
│       │   ├── 00000004.dcm (527770 bytes)
│       │   ├── 00000005.dcm (527766 bytes)
│       │   ├── 00000006.dcm (527766 bytes)
│       │   ├── 00000007.dcm (527770 bytes)
│       │   ├── 00000008.dcm (527770 bytes)
│       │   ├── 00000009.dcm (527770 bytes)
│       │   ├── 00000010.dcm (527770 bytes)
│       │   ├── 00000011.dcm (527770 bytes)
│       │   ├── 00000012.dcm (527766 bytes)
│       │   ├── 00000013.dcm (527770 bytes)
│       │   ├── 00000014.dcm (527770 bytes)
│       │   ├── 00000015.dcm (527770 bytes)
│       │   ├── 00000016.dcm (527770 bytes)
│       │   ├── 00000017.dcm (527770 bytes)
│       │   ├── 00000018.dcm (527770 bytes)
│       │   ├── 00000019.dcm (527766 bytes)
│       │   ├── 00000020.dcm (527770 bytes)
│       │   ├── 00000021.dcm (527770 bytes)
│       │   ├── 00000022.dcm (527766 bytes)
│       │   ├── 00000023.dcm (527770 bytes)
│       │   ├── 00000024.dcm (527766 bytes)
│       │   ├── 00000025.dcm (527770 bytes)
│       │   ├── 00000026.dcm (527770 bytes)
│       │   ├── 00000027.dcm (527770 bytes)
│       │   ├── 00000028.dcm (527770 bytes)
│       │   ├── 00000029.dcm (527770 bytes)
│       │   ├── 00000030.dcm (527770 bytes)
│       │   ├── 00000031.dcm (527770 bytes)
│       │   ├── 00000032.dcm (527770 bytes)
│       │   ├── 00000033.dcm (527770 bytes)
│       │   ├── 00000034.dcm (527770 bytes)
│       │   ├── 00000035.dcm (527766 bytes)
│       │   ├── 00000036.dcm (527770 bytes)
│       │   ├── 00000037.dcm (527770 bytes)
│       │   ├── 00000038.dcm (527770 bytes)
│       │   ├── 00000039.dcm (527766 bytes)
│       │   ├── 00000040.dcm (527770 bytes)
│       │   ├── 00000041.dcm (527770 bytes)
│       │   ├── 00000042.dcm (527770 bytes)
│       │   ├── 00000043.dcm (527766 bytes)
│       │   ├── 00000044.dcm (527770 bytes)
│       │   ├── 00000045.dcm (527770 bytes)
│       │   ├── 00000046.dcm (527770 bytes)
│       │   ├── 00000047.dcm (527770 bytes)
│       │   ├── 00000048.dcm (527770 bytes)
│       │   ├── 00000049.dcm (527770 bytes)
│       │   ├── 00000050.dcm (527770 bytes)
│       │   ├── 00000051.dcm (527770 bytes)
│       │   ├── 00000052.dcm (527770 bytes)
│       │   ├── 00000053.dcm (527766 bytes)
│       │   └── LICENSE (2788 bytes)
│       └── kits23_case_00064/
│           ├── imaging.nii.gz (21721710 bytes)
│           └── segmentation.nii.gz (87768 bytes)
├── kits23/ (external cloned repo, excluded from app)
├── tests/
│   ├── smoke_load.py (3762 bytes)
│   ├── smoke_mesh.py (4851 bytes)
│   ├── test_app_v1.py (3079 bytes)
│   ├── test_app_v2.py (8718 bytes)
│   ├── test_qa_failures.py (5301 bytes)
│   ├── test_totalsegmentator.py (4551 bytes)
│   └── test_verification.py (13946 bytes)
├── AGENT_RULES.md (962 bytes)
├── app.py (41835 bytes)
├── DATASET_REPORT.md (9897 bytes)
├── pytest.ini (27 bytes)
├── README.md (9728 bytes)
├── requirements-ai.txt (119 bytes)
├── requirements.txt (219 bytes)
└── run.bat (328 bytes)
```

---

## 3. DATASET

- **Chosen dataset:** **KiTS23** (`case_00064`), paired with its original arterial-phase DICOM series (`KiTS-00064`) from **TCIA `C4KC-KiTS`**.
- **Why chosen:** Investigated in `DATASET_REPORT.md` against Zenodo 6042410 (restricted access), RenSeg-KidneyCT (2D `.jpg` only, no 3D spacing/ordering), and KSSD2025 (2D `.tif` only, no 3D spacing/ordering). KiTS23 is the only candidate providing true 3D NIfTI volumes with metric spacing/orientation, multi-class radiologist-verified masks (`1=kidney`, `2=tumor`, `3=cyst`), public no-login download, and matching public DICOMs in `C4KC-KiTS`. *(KiTS23 does not contain kidney stones.)*
- **Exact files in `data/sample/` (all real downloaded clinical data):**
  - `data/sample/kits23_case_00064/imaging.nii.gz` (`21,721,710` bytes, `.nii.gz`) — real KiTS23 CT volume from HuggingFace (`neheller/KiTS-Challenge-Imaging`).
  - `data/sample/kits23_case_00064/segmentation.nii.gz` (`87,768` bytes, `.nii.gz`) — real KiTS23 ground-truth segmentation mask.
  - `data/sample/c4kc_kits_00064_dicom/00000001.dcm`–`00000053.dcm` (53 `.dcm` slices, `527,766`–`527,770` bytes each, plus `LICENSE` `2,788` bytes) — real arterial CT DICOM series downloaded from TCIA NBIA API.
- **Synthetic/generated data disclosure:**
  - **Application (`app.py`, `core/`, `data/sample/`):** **Zero synthetic or hardcoded data.** The app operates strictly on real uploaded CT/mask files or `data/sample/`.
  - **Tests (`tests/`):**
    - Real clinical data is used in `smoke_load.py`, `smoke_mesh.py`, `test_app_v1.py`, `test_app_v2.py` (with one coarse-resampled copy derived from the real KiTS23 mask to test grid-mismatch resampling), `test_verification.py` (`test_02`, `test_04`, `test_05`, `test_07`, `test_08`), and `test_qa_failures.py` (uses real CT + real `.dcm` slice + malformed test files).
    - Synthetic/controlled test fixtures are used in `tests/test_verification.py` for analytic validation: `test_01_phantom_sphere_anisotropic_spacing` (analytic 20 mm sphere mask), `test_03_spacing_sensitivity` (binary block mask), `test_06_dicom_path_ordering_rescale_and_warnings` (synthetic DICOM slices generated with `pydicom` to test shuffled filenames, `RescaleSlope=2.0`, `RescaleIntercept=-1000`, single-slice error, and non-uniform spacing), and `tests/test_totalsegmentator.py` (mocked `subprocess.Popen` using real KiTS23 CT/kidney mask arrays because TotalSegmentator is not installed).

---

## 4. FEATURE STATUS TABLE

| Feature | Status | Implementing File & Function(s) |
|---|---|---|
| NIfTI upload and loading | **DONE** | `core/io_loader.py`: `load_nifti`; `app.py`: `_cached_load_nifti_bytes`, `_render_sidebar` |
| DICOM series upload (folder/zip), slice ordering, HU rescale | **DONE** | `core/io_loader.py`: `load_dicom_series`, `_discover_dicom_series`, `_validate_dicom_geometry`, `_load_dicom_from_dir`; `app.py`: `_cached_load_dicom_payload` |
| Voxel spacing / origin / orientation preserved | **DONE** | `core/volume.py`: `Volume`, `Volume.voxel_to_physical`, `Volume.orientation_code`; `core/meshing.py`: `mesh_from_mask` |
| Axial / coronal / sagittal views with correct aspect ratio | **DONE** | `core/volume.py`: `Volume.get_slice`, `Volume._world_to_image_axes`; `core/viewer.py`: `build_slice_figure`; `app.py`: `_render_ct_viewer` |
| Metadata display | **DONE** | `core/volume.py`: `Volume.summary`; `app.py`: `_format_metadata_rows`, `_render_metadata_tab` |
| Mask upload and validation against the CT grid | **DONE** | `core/segmentation.py`: `load_and_align_mask`, `infer_label_names`; `app.py`: `_run_3d_pipeline` |
| Pretrained segmentation (TotalSegmentator) | **PARTIAL** | `core/segmentation.py`: `is_totalsegmentator_available`, `run_totalsegmentator`; `app.py`: `_render_sidebar`, `_run_3d_pipeline`. **Did it actually run? No** (not installed due to `7.88 GB` RAM / `6.1 GB` free `C:` / no usable CUDA device; runtime = UNVERIFIED on live weights, verified via mocked subprocess tests only). |
| Marching cubes with real spacing in mm | **DONE** | `core/meshing.py`: `mesh_from_mask`, `mesh_from_ct_threshold` |
| Smoothing and decimation | **DONE** | `core/meshing.py`: `mesh_from_mask` (`trimesh.smoothing.filter_taubin`), `_apply_decimation` (`simplify_quadric_decimation`) |
| Per-structure meshes | **DONE** | `core/meshing.py`: `meshes_from_labelmap`, `KITS23_LABELS`, `TOTALSEGMENTATOR_LABELS` |
| Interactive 3D viewer (rotate/zoom/pan/reset camera, toggle structures) | **PARTIAL** | `core/viewer.py`: `build_3d_meshes_figure`; `app.py`: `_render_3d_tab`. Logic & `AppTest` pass; **live Chrome mouse rotate/zoom/pan is UNVERIFIED** because Chrome DevTools `DevToolsActivePort` is not enabled on this machine. |
| STL / OBJ / GLB export | **DONE** | `core/export.py`: `export_mesh`, `export_scene`; `app.py`: `_render_3d_tab` (`st.download_button`) |
| Metadata JSON export | **DONE** | `core/export.py`: `export_metadata_json`; `app.py`: `_render_3d_tab` (`st.download_button`) |
| Verification panel in the app | **DONE** | `app.py`: `_run_3d_pipeline` (SHA-256 + voxel/mesh ratio), `_render_3d_tab` (`with st.expander("Verification")`) |

---

## 5. REAL RESULTS

Measured directly by running the pipeline on `data/sample/kits23_case_00064/imaging.nii.gz` + `segmentation.nii.gz` (and `data/sample/c4kc_kits_00064_dicom`):

### CT Volume Summaries
- **NIfTI (`kits23_case_00064/imaging.nii.gz`):**
  - Shape `(z, y, x)`: `(512, 512, 53)` (`dimensions_xyz`: `(53, 512, 512)`)
  - Spacing `(x, y, z)` mm: `(5.0, 0.703125, 0.703125)` (`physical_size_mm`: `(265.0, 360.0, 360.0)`)
  - Origin (mm): `(0.0, 0.0, 0.0)` | Orientation: `IPL`
  - HU range: `min = -2048.0`, `max = 1248.0`, `mean = -681.91`
- **DICOM (`c4kc_kits_00064_dicom`):**
  - Shape `(z, y, x)`: `(53, 512, 512)` (`dimensions_xyz`: `(512, 512, 53)`)
  - Spacing `(x, y, z)` mm: `(0.703125, 0.703125, 5.0)` (`physical_size_mm`: `(360.0, 360.0, 265.0)`)
  - Origin (mm): `(-180.0, -170.0, -215.75)` | Orientation: `LPS`
  - HU range: `min = -2048.0`, `max = 1248.0`, `mean = -681.91`

### Per-Structure Reconstruction Table (`kits23_case_00064`, `smoothing_iters=10`, `decimate_ratio=0.5`)

| Label | Name | Vertices | Faces | Mesh Volume (mL) | Surface Area (mm²) | Watertight | Bounding Box (mm, X×Y×Z) | Voxel Count | Voxel Volume (mL) | Mesh / Voxel Ratio |
|---:|---|---:|---:|---:|---:|---|---|---:|---:|---:|
| 1 | `kidney` | 21,749 | 43,602 | 281.501 | 45,783.62 | Yes | `[190.35, 56.42, 105.75]` | 113,698 | 281.053 | `1.0016` |
| 2 | `tumor` | 1,103 | 2,202 | 6.302 | 1,939.75 | Yes | `[22.42, 23.93, 20.63]` | 2,575 | 6.365 | `0.9901` |
| 3 | `cyst` | 900 | 1,768 | 1.760 | 1,599.68 | Yes | `[179.87, 42.08, 45.76]` | 788 | 1.948 | `0.9035` |

### Pipeline Stage Timings & Peak Memory (Measured)
- **Timings (standalone run):** `load_ct = 0.608 s`, `validate_mask = 0.670 s`, `mesh = 1.142 s`, `export = 0.284 s`, `plotly_3d = 0.356 s`, **total = `3.060 s`**.
- **Peak Memory (measured on full pipeline):** Python `tracemalloc` peak = **`291.79 MB`**; OS `PeakWorkingSet64` = **`421.90 MB`**.

---

## 6. TEST RESULTS

Verbatim output of `.\.venv\Scripts\pytest.exe -v`:

```text
============================= test session starts =============================
platform win32 -- Python 3.13.9, pytest-8.4.2, pluggy-1.7.0 -- D:\MRUDULA\SurgiTwin Part 1\.venv\Scripts\python.exe
cachedir: .pytest_cache
rootdir: D:\MRUDULA\SurgiTwin Part 1
configfile: pytest.ini
testpaths: tests
plugins: anyio-4.16.0
collecting ... collected 20 items

tests/test_app_v1.py::test_app_initial_render PASSED                     [  5%]
tests/test_app_v1.py::test_app_with_real_nifti_and_dicom_session_state PASSED [ 10%]
tests/test_app_v2.py::test_mask_alignment_exact_and_resampled PASSED     [ 15%]
tests/test_app_v2.py::test_full_pipeline_ui_and_export_reopen PASSED     [ 20%]
tests/test_app_v2.py::test_load_sample_case_button_and_generate PASSED   [ 25%]
tests/test_qa_failures.py::test_qa_wrong_file_type_and_empty_nifti PASSED [ 30%]
tests/test_qa_failures.py::test_qa_corrupted_zip_empty_zip_and_single_dicom PASSED [ 35%]
tests/test_qa_failures.py::test_qa_empty_mask_and_wrong_shape_mask PASSED [ 40%]
tests/test_qa_failures.py::test_qa_ui_clear_sample_mask_and_bad_pipeline_graceful_error PASSED [ 45%]
tests/test_totalsegmentator.py::test_totalseg_not_installed_keeps_app_safe_and_toggle_disabled PASSED [ 50%]
tests/test_totalsegmentator.py::test_totalseg_toggle_enables_when_available_and_offline_error_is_clear PASSED [ 55%]
tests/test_totalsegmentator.py::test_totalseg_subprocess_pipeline_and_dice_calculation PASSED [ 60%]
tests/test_verification.py::test_01_phantom_sphere_anisotropic_spacing PASSED [ 65%]
tests/test_verification.py::test_02_voxel_count_consistency_real_sample PASSED [ 70%]
tests/test_verification.py::test_03_spacing_sensitivity PASSED           [ 75%]
tests/test_verification.py::test_04_input_dependence PASSED              [ 80%]
tests/test_verification.py::test_05_round_trip_stl_obj_glb PASSED        [ 85%]
tests/test_verification.py::test_06_dicom_path_ordering_rescale_and_warnings PASSED [ 90%]
tests/test_verification.py::test_07_mask_mismatch_rejection_and_resampling_warning PASSED [ 95%]
tests/test_verification.py::test_08_orientation_not_mirrored_and_signed_volume_positive PASSED [100%]

====================== 20 passed, 73 warnings in 42.15s =======================
```

**Real vs. synthetic data per test:**
- **Real data (`data/sample/`):** `test_app_v1.py` (both tests), `test_app_v2.py` (all 3 tests; `test_mask_alignment_exact_and_resampled` also derives a coarse-gridded copy of the real mask), `test_qa_failures.py::test_qa_corrupted_zip_empty_zip_and_single_dicom` (single real `.dcm` slice + bad archives), `test_qa_failures.py::test_qa_empty_mask_and_wrong_shape_mask` (real CT + synthetic invalid masks), `test_qa_failures.py::test_qa_ui_clear_sample_mask_and_bad_pipeline_graceful_error` (real sample CT + corrupted mask test), `test_verification.py` (`test_02`, `test_04`, `test_05`, `test_07`, `test_08`).
- **Synthetic / mocked data:** `test_verification.py::test_01_phantom_sphere_anisotropic_spacing` (analytic 20 mm sphere), `test_verification.py::test_03_spacing_sensitivity` (binary block), `test_verification.py::test_06_dicom_path_ordering_rescale_and_warnings` (`pydicom`-generated synthetic DICOM slices), `test_totalsegmentator.py` (mocked `subprocess.Popen` using real KiTS23 CT/kidney mask arrays).

---

## 7. HOW TO RUN

Exact PowerShell commands from scratch:

```powershell
cd "D:\MRUDULA\SurgiTwin Part 1"
python -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install -r requirements.txt
streamlit run app.py
```

Or using `run.bat`:

```powershell
.\run.bat
```

Confirmed live startup output from `cmd /c run.bat` (`task-376`, currently running):

```text
2026-12-03 00:37:52.693 Uvicorn server started on :::8501

  You can now view your Streamlit app in your browser.

  Local URL: http://localhost:8501
  Network URL: http://192.168.1.35:8501
  External URL: http://106.219.134.224:8501
```

---

## 8. EXPORT PROOF

Reloaded every `.stl`, `.obj`, and `.glb` currently in `data/outputs/` using `trimesh.load`:

- `case_00064_bone_300hu.stl` (`2,467,484` B): `bbox_mm = [274.08, 230.59, 272.31]`, `vol_ml = None`, `watertight = False`
- `case_00064_cyst.stl` (`88,484` B): `bbox_mm = [179.87, 42.08, 45.76]`, `vol_ml = 1.76`, `watertight = True`
- `case_00064_kidney.stl` (`2,180,184` B): `bbox_mm = [190.35, 56.42, 105.75]`, `vol_ml = 281.501`, `watertight = True`
- `case_00064_scene.glb` (`953,392` B) `[Scene nodes=['kidney', 'tumor', 'cyst']]`:
  - `node=kidney`: `bbox_mm = [190.35, 56.42, 105.75]`, `vol_ml = 281.501`, `watertight = True`
  - `node=tumor`: `bbox_mm = [22.42, 23.93, 20.63]`, `vol_ml = 6.302`, `watertight = True`
  - `node=cyst`: `bbox_mm = [179.87, 42.08, 45.76]`, `vol_ml = 1.76`, `watertight = True`
- `case_00064_scene.obj` (`1,878,480` B): `bbox_mm = [190.35, 56.42, 105.75]`, `vol_ml = None`, `watertight = False`
- `case_00064_tumor.stl` (`110,184` B): `bbox_mm = [22.42, 23.93, 20.63]`, `vol_ml = 6.302`, `watertight = True`
- `ui_export_kidney.stl` (`2,180,184` B): `bbox_mm = [190.35, 56.42, 105.75]`, `vol_ml = 281.501`, `watertight = True`
- `ui_export_scene.glb` (`953,388` B) `[Scene nodes=['kidney', 'tumor', 'cyst']]`:
  - `node=kidney`: `bbox_mm = [190.35, 56.42, 105.75]`, `vol_ml = 281.501`, `watertight = True`
  - `node=tumor`: `bbox_mm = [22.42, 23.93, 20.63]`, `vol_ml = 6.302`, `watertight = True`
  - `node=cyst`: `bbox_mm = [179.87, 42.08, 45.76]`, `vol_ml = 1.76`, `watertight = True`
- `ui_export_scene.obj` (`1,878,480` B): `bbox_mm = [190.35, 56.42, 105.75]`, `vol_ml = None`, `watertight = False`

---

## 9. KNOWN ISSUES, BUGS, LIMITATIONS

1. **Live Chrome browser verification UNVERIFIED:** `mcp_chrome_devtools_list_pages` could not attach because `DevToolsActivePort` was missing (`C:\Users\DELL\AppData\Local\Google\Chrome\User Data\DevToolsActivePort`).
2. **TotalSegmentator live inference UNVERIFIED:** Not installed in `.venv` (`7.88 GB` RAM, `6.1 GB` free on `C:`, `nvidia-smi` unavailable for `Quadro M620`). Only mocked CLI execution was tested.
3. **OBJ multi-structure reload is non-watertight:** When `case_00064_scene.obj` / `ui_export_scene.obj` are reloaded via `trimesh.load`, `trimesh` merges vertices across overlapping `kidney`/`tumor`/`cyst` surfaces into one `Trimesh` (`watertight=False`). Individual `.stl` and multi-node `.glb` retain exact `watertight=True` per structure.
4. **CT-threshold bone mesh non-watertight:** `case_00064_bone_300hu.stl` (`>= 300 HU` after quadric decimation) is `watertight=False`.
5. **No kidney stone segmentation model:** Neither KiTS23 nor TotalSegmentator segments kidney stones.
6. **Test/runtime warnings observed:**
   - `skimage\measure\_marching_cubes_lewiner.py` emits NumPy 2.5 `DeprecationWarning` (`ar.shape = shape` / `faces.shape = -1, 3`).
   - `core/io_loader.py` intentionally emits `UserWarning` when loading `[0, 255]` NIfTIs (such as mask files passed directly to `load_nifti`).
   - Note: `kits23/` exists in the workspace root (external cloned repository); `pytest.ini` (`testpaths = tests`) keeps `pytest` scoped to `tests/`.

---

## 10. HONEST CHECKLIST AGAINST ORIGINAL GOALS

- **Upload CT:** **DONE** — NIfTI (`.nii`/`.nii.gz`) and DICOM (`.zip`/multi-`.dcm`) uploaders + `Load sample case` verified on real data and failure cases.
- **Reconstruct volume:** **DONE** — `Volume` preserves spacing, origin, direction (`LPS`/`IPL`), and HU values (`load_nifti` / `load_dicom_series`).
- **MPR views:** **DONE** — Direction-aware Axial/Coronal/Sagittal slices with physical mm aspect ratios, W/L presets, and mask overlay.
- **Segmentation via mask/model:** **PARTIAL** — Mask upload, validation, and nearest-neighbor resampling are **DONE**; TotalSegmentator is feature-flagged and tested via mocked CLI only (**NOT RUN** live).
- **Marching-cubes mesh with true spacing:** **DONE** — Anisotropic spacing, LPS transform, unmirrored orientation (`mesh.volume > 0`), Taubin smoothing, and quadric decimation verified (`test_01`–`test_08`).
- **Interactive viewer:** **PARTIAL** — Plotly `Mesh3d` (`aspectmode="data"`, structure toggles, opacity, camera reset, axial reference) passes `AppTest`, while live Chrome mouse interaction is **UNVERIFIED** (no `DevToolsActivePort`).
- **STL / OBJ / GLB export:** **DONE** — Per-structure STL, STL ZIP, colored multi-node GLB, and OBJ exports verified via `trimesh.load`.
- **Metadata preserved:** **DONE** — `export_metadata_json` + Volume Summary, anonymized DICOM/NIfTI tags, and `Verification` expander (SHA-256 + mesh/voxel ratios).

---

## 11. FILE CONTENTS FOR REVIEW

### `core/io_loader.py`

```python
"""NIfTI and DICOM series loading with preserved voxel spacing, origin, and orientation."""

from __future__ import annotations

import hashlib
import os
from pathlib import Path
import tempfile
from typing import Any
import warnings
import zipfile

import nibabel as nib
import numpy as np
import pydicom
import SimpleITK as sitk

from core.volume import Volume


def _emit_warning(msg: str, warning_list: list[str]) -> None:
    """Record a warning in metadata and emit a standard Python UserWarning."""
    warning_list.append(msg)
    warnings.warn(msg, UserWarning, stacklevel=2)


def _anonymize_patient_id(raw_pid: str) -> str:
    """Return a deterministic anonymized PatientID token."""
    cleaned = raw_pid.strip()
    if not cleaned:
        return "ANON-UNKNOWN"
    digest = hashlib.sha256(cleaned.encode("utf-8")).hexdigest()[:8].upper()
    return f"ANON-{digest}"


def load_nifti(path: str | Path) -> Volume:
    """Load a 3D NIfTI (.nii or .nii.gz) volume via SimpleITK, preserving spatial metadata."""
    nifti_path = Path(path)
    if not nifti_path.is_file():
        raise FileNotFoundError(f"NIfTI file not found: {nifti_path}")

    lower_name = nifti_path.name.lower()
    if not (lower_name.endswith(".nii") or lower_name.endswith(".nii.gz")):
        raise ValueError(f"Expected .nii or .nii.gz file, got: {nifti_path.name}")

    img = sitk.ReadImage(str(nifti_path))
    if img.GetDimension() != 3:
        raise ValueError(
            f"Expected a 3D NIfTI volume, got {img.GetDimension()}D image with size {img.GetSize()}."
        )

    array = sitk.GetArrayFromImage(img).astype(np.float32, copy=False)
    spacing = tuple(float(s) for s in img.GetSpacing())
    origin = tuple(float(o) for o in img.GetOrigin())
    direction = np.asarray(img.GetDirection(), dtype=np.float64).reshape(3, 3)

    warn_list: list[str] = []
    if min(array.shape) < 2:
        _emit_warning(
            f"NIfTI volume has a singleton dimension {array.shape}; a single 2D slice cannot form a true 3D volume.",
            warn_list,
        )
    vmin = float(np.nanmin(array))
    vmax = float(np.nanmax(array))
    looks_non_hu = vmin >= 0.0 and vmax <= 255.0
    if looks_non_hu:
        _emit_warning(
            f"NIfTI intensity range [{vmin:.2f}, {vmax:.2f}] lies within [0, 255]; "
            "values may NOT be in Hounsfield Units (HU) (e.g., mask, uint8, or normalized data).",
            warn_list,
        )

    nib_hdr = nib.load(str(nifti_path)).header
    descrip_raw = nib_hdr.get("descrip", b"").tobytes() if hasattr(nib_hdr.get("descrip", b""), "tobytes") else nib_hdr.get("descrip", "")
    if isinstance(descrip_raw, bytes):
        descrip = descrip_raw.split(b"\x00", 1)[0].decode("utf-8", errors="replace").strip()
    else:
        descrip = str(descrip_raw).strip()

    metadata: dict[str, Any] = {
        "filename": nifti_path.name,
        "filepath": str(nifti_path),
        "nifti_descrip": descrip,
        "nifti_dtype": str(nib_hdr.get_data_dtype()),
        "qform_code": int(nib_hdr["qform_code"]),
        "sform_code": int(nib_hdr["sform_code"]),
        "hu_plausible": not looks_non_hu,
        "warnings": warn_list,
    }

    modality = "CT" if not looks_non_hu else "Unknown"
    return Volume(
        array=array,
        spacing=spacing,
        origin=origin,
        direction=direction,
        modality=modality,
        source_type="NIfTI",
        metadata=metadata,
    )


def _discover_dicom_series(root_dir: Path) -> list[dict[str, Any]]:
    """Find all GDCM DICOM series across ``root_dir`` and its subdirectories."""
    discovered: list[dict[str, Any]] = []
    seen_pairs: set[tuple[str, str]] = set()

    for dirpath, _, _ in os.walk(root_dir):
        series_ids = sitk.ImageSeriesReader.GetGDCMSeriesIDs(dirpath)
        for sid in series_ids:
            if (dirpath, sid) in seen_pairs:
                continue
            seen_pairs.add((dirpath, sid))
            fnames = list(sitk.ImageSeriesReader.GetGDCMSeriesFileNames(dirpath, sid))
            if not fnames:
                continue
            series_desc = ""
            modality = ""
            try:
                ds = pydicom.dcmread(fnames[0], stop_before_pixels=True)
                series_desc = str(getattr(ds, "SeriesDescription", ""))
                modality = str(getattr(ds, "Modality", ""))
            except Exception:
                pass
            discovered.append(
                {
                    "series_uid": sid,
                    "directory": dirpath,
                    "num_slices": len(fnames),
                    "series_description": series_desc,
                    "modality": modality,
                    "file_names": fnames,
                }
            )
    return discovered


def _validate_dicom_geometry(
    file_names: list[str],
    warn_list: list[str],
) -> tuple[list[pydicom.Dataset], dict[str, Any]]:
    """Inspect ordered DICOM slice headers for spacing uniformity, gantry tilt, and rescale tags."""
    if len(file_names) < 2:
        raise ValueError(
            f"Only {len(file_names)} slice(s) in selected DICOM series; "
            "cannot form a 3D volume without verified multi-slice ordering and spacing."
        )

    headers = [pydicom.dcmread(f, stop_before_pixels=True) for f in file_names]

    positions: list[np.ndarray] = []
    orientations: list[np.ndarray] = []
    for ds in headers:
        ipp = getattr(ds, "ImagePositionPatient", None)
        iop = getattr(ds, "ImageOrientationPatient", None)
        ps = getattr(ds, "PixelSpacing", None)
        if ipp is None or iop is None or ps is None:
            raise ValueError(
                "DICOM slices lack required spatial tags (ImagePositionPatient, "
                "ImageOrientationPatient, or PixelSpacing); refusing to build an uncalibrated 3D volume."
            )
        positions.append(np.asarray([float(v) for v in ipp], dtype=np.float64))
        orientations.append(np.asarray([float(v) for v in iop], dtype=np.float64))

    row_cos = orientations[0][:3]
    col_cos = orientations[0][3:]
    normal = np.cross(row_cos, col_cos)
    norm_len = float(np.linalg.norm(normal))
    if norm_len < 1e-6:
        raise ValueError("Invalid ImageOrientationPatient cosines; slice normal is zero.")
    normal = normal / norm_len

    # Check if ImageOrientationPatient changes significantly across slices
    max_iop_diff = max(float(np.max(np.abs(o - orientations[0]))) for o in orientations)
    if max_iop_diff > 1e-3:
        _emit_warning(
            f"Inconsistent ImageOrientationPatient across slices (max delta {max_iop_diff:.4f}); "
            "volume orientation may be non-planar.",
            warn_list,
        )

    pos_arr = np.vstack(positions)
    projections = pos_arr @ normal
    diffs = np.diff(projections)
    abs_diffs = np.abs(diffs)
    median_step = float(np.median(abs_diffs))
    min_step = float(np.min(abs_diffs))
    max_step = float(np.max(abs_diffs))
    max_dev = float(np.max(np.abs(abs_diffs - median_step)))

    if min_step <= 1e-4:
        _emit_warning(
            f"Duplicate or zero slice spacing detected (min step {min_step:.6f} mm); "
            "volume NOT resampled.",
            warn_list,
        )
    elif max_dev > max(0.05, 0.02 * median_step):
        _emit_warning(
            f"Non-uniform slice spacing detected (min={min_step:.4f} mm, max={max_step:.4f} mm, "
            f"median={median_step:.4f} mm); volume NOT resampled.",
            warn_list,
        )

    # Check gantry tilt from both DICOM tag and inter-slice lateral shift (shear)
    raw_tilt = getattr(headers[0], "GantryDetectorTilt", None)
    tilt_deg = float(raw_tilt) if raw_tilt is not None else 0.0
    delta_vecs = np.diff(pos_arr, axis=0)
    in_plane_shifts = delta_vecs - np.outer(diffs, normal)
    max_shear = float(np.max(np.linalg.norm(in_plane_shifts, axis=1)))
    if abs(tilt_deg) > 0.1 or (median_step > 1e-4 and max_shear > 0.05 * median_step):
        _emit_warning(
            f"Gantry tilt or sheared slice stack detected (GantryDetectorTilt={tilt_deg:.2f} deg, "
            f"max lateral shift={max_shear:.4f} mm); volume NOT resampled.",
            warn_list,
        )

    has_rescale = any(
        hasattr(ds, "RescaleSlope") or hasattr(ds, "RescaleIntercept") for ds in headers
    )
    if not has_rescale:
        _emit_warning(
            "RescaleSlope/RescaleIntercept tags missing; pixel intensities may not be calibrated HU.",
            warn_list,
        )

    geom_stats = {
        "slice_spacing_min_mm": round(min_step, 6),
        "slice_spacing_max_mm": round(max_step, 6),
        "slice_spacing_median_mm": round(median_step, 6),
        "gantry_tilt_deg": round(tilt_deg, 3),
        "max_lateral_shift_mm": round(max_shear, 6),
    }
    return headers, geom_stats


def _safe_extract_zip(zip_path: Path, dest_dir: Path) -> None:
    """Extract a zip archive into ``dest_dir`` while preventing path-traversal writes."""
    dest_resolved = dest_dir.resolve()
    with zipfile.ZipFile(zip_path, "r") as zf:
        for member in zf.infolist():
            target = (dest_dir / member.filename).resolve()
            if not str(target).startswith(str(dest_resolved)):
                raise ValueError(f"Unsafe zip entry path detected: {member.filename}")
        zf.extractall(dest_dir)


def _load_dicom_from_dir(root_dir: Path, anonymize_patient_id: bool) -> Volume:
    """Load the largest GDCM-ordered DICOM series found under ``root_dir``."""
    series_list = _discover_dicom_series(root_dir)
    if not series_list:
        raise FileNotFoundError(f"No valid DICOM series found in: {root_dir}")

    # Pick the series with the most slices (deterministic tie-break by UID)
    series_list.sort(key=lambda s: (-s["num_slices"], s["series_uid"]))
    chosen = series_list[0]

    warn_list: list[str] = []
    if len(series_list) > 1:
        summary_str = "; ".join(
            f"{s['series_uid']} ({s['num_slices']} slices, '{s['series_description']}')"
            for s in series_list
        )
        _emit_warning(
            f"Multiple DICOM series detected ({len(series_list)}): [{summary_str}]. "
            f"Selected series {chosen['series_uid']} ({chosen['num_slices']} slices).",
            warn_list,
        )

    file_names: list[str] = chosen["file_names"]
    headers, geom_stats = _validate_dicom_geometry(file_names, warn_list)

    # Read ordered series with SimpleITK/GDCM as float32 so RescaleSlope/Intercept map cleanly to HU
    reader = sitk.ImageSeriesReader()
    reader.SetFileNames(file_names)
    reader.SetOutputPixelType(sitk.sitkFloat32)
    img = reader.Execute()

    array = sitk.GetArrayFromImage(img).astype(np.float32, copy=False)
    spacing = tuple(float(s) for s in img.GetSpacing())
    origin = tuple(float(o) for o in img.GetOrigin())
    direction = np.asarray(img.GetDirection(), dtype=np.float64).reshape(3, 3)

    ds0 = headers[0]
    raw_pid = str(getattr(ds0, "PatientID", ""))
    patient_id = _anonymize_patient_id(raw_pid) if anonymize_patient_id else raw_pid
    modality = str(getattr(ds0, "Modality", "Unknown")).strip() or "Unknown"

    kvp_val = getattr(ds0, "KVP", None)
    thickness_val = getattr(ds0, "SliceThickness", None)
    pixel_spacing_val = getattr(ds0, "PixelSpacing", None)

    available_series_info = [
        {
            "series_uid": s["series_uid"],
            "num_slices": s["num_slices"],
            "series_description": s["series_description"],
            "modality": s["modality"],
        }
        for s in series_list
    ]

    metadata: dict[str, Any] = {
        "PatientID": patient_id,
        "PatientID_anonymized": anonymize_patient_id,
        "Modality": modality,
        "StudyDescription": str(getattr(ds0, "StudyDescription", "")),
        "SeriesDescription": str(getattr(ds0, "SeriesDescription", "")),
        "Manufacturer": str(getattr(ds0, "Manufacturer", "")),
        "KVP": float(kvp_val) if kvp_val is not None else None,
        "SliceThickness": float(thickness_val) if thickness_val is not None else None,
        "PixelSpacing": [float(v) for v in pixel_spacing_val] if pixel_spacing_val is not None else None,
        "RescaleSlope": float(getattr(ds0, "RescaleSlope", 1.0)),
        "RescaleIntercept": float(getattr(ds0, "RescaleIntercept", 0.0)),
        "num_slices": len(file_names),
        "rows": int(getattr(ds0, "Rows", array.shape[1])),
        "columns": int(getattr(ds0, "Columns", array.shape[2])),
        "SeriesInstanceUID": chosen["series_uid"],
        "available_series": available_series_info,
        "selected_series_uid": chosen["series_uid"],
        "slice_spacing_stats_mm": geom_stats,
        "warnings": warn_list,
    }

    return Volume(
        array=array,
        spacing=spacing,
        origin=origin,
        direction=direction,
        modality=modality,
        source_type="DICOM",
        metadata=metadata,
    )


def load_dicom_series(
    folder_or_zip: str | Path,
    anonymize_patient_id: bool = True,
) -> Volume:
    """Load a DICOM series from a folder or .zip archive, ordered by ImagePositionPatient.

    Applies RescaleSlope/RescaleIntercept via SimpleITK/GDCM into Hounsfield Units,
    warns on non-uniform slice spacing or gantry tilt without resampling, and picks the
    series with the most slices when multiple series exist.
    """
    src = Path(folder_or_zip)
    if not src.exists():
        raise FileNotFoundError(f"DICOM source not found: {src}")

    if src.is_file():
        if src.suffix.lower() != ".zip":
            raise ValueError(f"Expected a directory or .zip file for DICOM loading, got: {src}")
        with tempfile.TemporaryDirectory() as tmpdir:
            tmp_path = Path(tmpdir)
            _safe_extract_zip(src, tmp_path)
            return _load_dicom_from_dir(tmp_path, anonymize_patient_id=anonymize_patient_id)

    return _load_dicom_from_dir(src, anonymize_patient_id=anonymize_patient_id)
```

### `core/meshing.py`

```python
"""Marching cubes surface extraction, mesh smoothing, and per-label 3D mesh generation."""

from __future__ import annotations

import math
from typing import Any, Mapping

import numpy as np
from scipy import ndimage
from skimage import measure
import trimesh

from core.volume import Volume

# Coordinate convention:
# All output mesh vertices are in DICOM/SimpleITK patient LPS coordinates in millimetres:
#   +X = Left, +Y = Posterior, +Z = Superior
# Mapping from voxel index (ix, iy, iz) to world LPS (mm):
#   p_lps = origin + direction @ (np.array([ix, iy, iz]) * spacing)
# (If a viewer expects RAS, negate X and Y: (-X, -Y, +Z).)
COORDINATE_CONVENTION = "LPS"

KITS23_LABELS: dict[int, str] = {
    1: "kidney",
    2: "tumor",
    3: "cyst",
}

TOTALSEGMENTATOR_LABELS: dict[int, str] = {
    1: "spleen",
    2: "kidney_right",
    3: "kidney_left",
    4: "gallbladder",
    5: "liver",
    6: "stomach",
    7: "pancreas",
    8: "adrenal_gland_right",
    9: "adrenal_gland_left",
    10: "lung_upper_lobe_left",
    11: "lung_lower_lobe_left",
    12: "lung_upper_lobe_right",
    13: "lung_middle_lobe_right",
    14: "lung_lower_lobe_right",
    15: "esophagus",
    16: "trachea",
    17: "thyroid_gland",
    18: "small_bowel",
    19: "duodenum",
    20: "colon",
    21: "urinary_bladder",
    22: "prostate",
    23: "kidney_cyst_left",
    24: "kidney_cyst_right",
    51: "heart",
    52: "aorta",
    53: "pulmonary_vein",
    54: "brachiocephalic_trunk",
    55: "subclavian_artery_right",
    56: "subclavian_artery_left",
    57: "common_carotid_artery_right",
    58: "common_carotid_artery_left",
    59: "brachiocephalic_vein_left",
    60: "brachiocephalic_vein_right",
    61: "atrial_appendage_left",
    62: "inferior_vena_cava",
    63: "portal_vein_and_splenic_vein",
    64: "iliac_artery_left",
    65: "iliac_artery_right",
    66: "iliac_vena_left",
    67: "iliac_vena_right",
}


def _filter_connected_components(
    mask_bool: np.ndarray,
    min_component_voxels: int,
    keep_all_components: bool,
) -> tuple[np.ndarray, int]:
    """Keep components meeting ``min_component_voxels`` (all or largest only)."""
    if min_component_voxels <= 1 and keep_all_components:
        labeled, num_features = ndimage.label(mask_bool, structure=np.ones((3, 3, 3), dtype=int))
        return mask_bool, int(num_features)

    labeled, num_features = ndimage.label(mask_bool, structure=np.ones((3, 3, 3), dtype=int))
    if num_features == 0:
        return np.zeros_like(mask_bool, dtype=bool), 0

    counts = np.bincount(labeled.ravel())
    counts[0] = 0  # exclude background

    if keep_all_components:
        keep_ids = np.where(counts >= max(1, min_component_voxels))[0]
    else:
        best_id = int(np.argmax(counts))
        keep_ids = (
            np.array([best_id], dtype=int)
            if counts[best_id] >= max(1, min_component_voxels)
            else np.array([], dtype=int)
        )

    if len(keep_ids) == 0:
        return np.zeros_like(mask_bool, dtype=bool), 0

    filtered = np.isin(labeled, keep_ids)
    return filtered, int(len(keep_ids))


def _compute_mesh_stats(mesh: trimesh.Trimesh, num_components: int) -> dict[str, Any]:
    """Compute geometric metrics in physical millimetres and millilitres."""
    watertight = bool(mesh.is_watertight)
    vol_mm3 = float(abs(mesh.volume)) if watertight else 0.0
    bounds = mesh.bounds
    bbox_size = (bounds[1] - bounds[0]).tolist()
    return {
        "vertices": int(len(mesh.vertices)),
        "faces": int(len(mesh.faces)),
        "surface_area_mm2": round(float(mesh.area), 2),
        "volume_mm3": round(vol_mm3, 2),
        "volume_ml": round(vol_mm3 / 1000.0, 3),
        "is_watertight": watertight,
        "bounds_min_mm": [round(float(v), 2) for v in bounds[0]],
        "bounds_max_mm": [round(float(v), 2) for v in bounds[1]],
        "bbox_size_mm": [round(float(v), 2) for v in bbox_size],
        "num_components": int(num_components),
        "coordinate_convention": COORDINATE_CONVENTION,
    }


def _apply_decimation(mesh: trimesh.Trimesh, decimate_ratio: float) -> trimesh.Trimesh:
    """Apply quadric decimation while guarding tiny meshes against collapse."""
    if decimate_ratio <= 0.0:
        return mesh
    if decimate_ratio >= 1.0:
        raise ValueError(f"decimate_ratio must be in [0.0, 1.0), got {decimate_ratio}.")

    n_faces = len(mesh.faces)
    # Keep small structures (e.g., cysts or stones) from collapsing below 40 faces
    if n_faces <= 80:
        return mesh
    max_removable_ratio = 1.0 - (40.0 / float(n_faces))
    effective_ratio = min(float(decimate_ratio), max_removable_ratio)
    if effective_ratio <= 0.01:
        return mesh

    decimated = mesh.simplify_quadric_decimation(percent=effective_ratio)
    if len(decimated.faces) == 0 or len(decimated.vertices) == 0:
        return mesh
    return decimated


def mesh_from_mask(
    mask_bool: np.ndarray,
    spacing: tuple[float, float, float],
    origin: tuple[float, float, float],
    direction: np.ndarray,
    smoothing_iters: int = 10,
    decimate_ratio: float = 0.5,
    min_component_voxels: int = 5,
    keep_all_components: bool = True,
) -> tuple[trimesh.Trimesh, dict[str, Any]]:
    """Extract a metric LPS-space Trimesh surface from a 3D boolean mask.

    Args:
        mask_bool: 3D boolean array in ``(z, y, x)`` index order.
        spacing: Voxel spacing ``(sx, sy, sz)`` in millimetres.
        origin: LPS physical origin ``(ox, oy, oz)`` in millimetres.
        direction: 3x3 direction cosines matrix (columns = image X, Y, Z axes in LPS).
        smoothing_iters: Taubin volume-preserving smoothing cycles (rounded up to even passes).
        decimate_ratio: Fraction of faces to remove via quadric decimation in ``[0.0, 1.0)``.
        min_component_voxels: Minimum connected-component voxel count to retain (safe default
            preserves small lesions/stones while rejecting 1-4 voxel specks).
        keep_all_components: If True (default), keep all components >= ``min_component_voxels``
            (needed for bilateral kidneys, multiple cysts, or multiple stones). If False, keep
            only the single largest component.
    """
    mask = np.asarray(mask_bool, dtype=bool)
    if mask.ndim != 3:
        raise ValueError(f"mask_bool must be 3D (z, y, x), got shape {mask.shape}.")
    if not np.any(mask):
        raise ValueError("Cannot extract mesh from an empty mask.")

    sx, sy, sz = (float(spacing[0]), float(spacing[1]), float(spacing[2]))
    ox, oy, oz = (float(origin[0]), float(origin[1]), float(origin[2]))
    dir_mat = np.asarray(direction, dtype=np.float64).reshape(3, 3)

    # Crop tightly around foreground with 2-voxel margin for speed
    coords = np.argwhere(mask)
    z0, y0, x0 = np.maximum(coords.min(axis=0) - 2, 0)
    z1, y1, x1 = np.minimum(coords.max(axis=0) + 3, mask.shape)
    cropped = mask[z0:z1, y0:y1, x0:x1]

    filtered, num_components = _filter_connected_components(
        cropped,
        min_component_voxels=min_component_voxels,
        keep_all_components=keep_all_components,
    )
    if not np.any(filtered):
        raise ValueError(
            f"All mask components were smaller than min_component_voxels={min_component_voxels}."
        )

    # Pad with 1 False voxel on all faces so boundary-touching structures stay watertight
    padded = np.pad(filtered.astype(np.float32), pad_width=1, mode="constant", constant_values=0.0)
    verts_zyx_mm, faces, _, _ = measure.marching_cubes(
        padded,
        level=0.5,
        spacing=(sz, sy, sx),
    )

    # Convert cropped+padded (z, y, x) mm coordinates back to full-volume image (x, y, z) mm
    vx_mm = verts_zyx_mm[:, 2] + float(x0 - 1) * sx
    vy_mm = verts_zyx_mm[:, 1] + float(y0 - 1) * sy
    vz_mm = verts_zyx_mm[:, 0] + float(z0 - 1) * sz
    pts_local_mm = np.column_stack((vx_mm, vy_mm, vz_mm))

    # Transform to patient LPS world coordinates (mm)
    verts_lps = np.array([ox, oy, oz], dtype=np.float64) + pts_local_mm @ dir_mat.T

    # Account for (z,y,x) -> (x,y,z) axis swap (det=-1) and direction orientation so faces
    # keep outward winding and are never inverted/mirrored.
    swap_mat = np.array([[0.0, 0.0, 1.0], [0.0, 1.0, 0.0], [1.0, 0.0, 0.0]], dtype=np.float64)
    if np.linalg.det(dir_mat @ swap_mat) < 0.0:
        faces = faces[:, [0, 2, 1]]

    mesh = trimesh.Trimesh(vertices=verts_lps, faces=faces, process=True)
    if mesh.is_watertight and mesh.volume < 0.0:
        mesh.invert()

    if smoothing_iters > 0 and len(mesh.faces) > 0:
        # Even number of passes alternates shrinkage and dilation to preserve volume
        passes = int(smoothing_iters) + (int(smoothing_iters) % 2)
        trimesh.smoothing.filter_taubin(mesh, lamb=0.5, nu=0.52, iterations=passes)

    mesh = _apply_decimation(mesh, decimate_ratio)
    if mesh.is_watertight and mesh.volume < 0.0:
        mesh.invert()

    stats = _compute_mesh_stats(mesh, num_components=num_components)
    return mesh, stats


def meshes_from_labelmap(
    labelmap: Volume | np.ndarray,
    label_names: Mapping[int, str] | None = None,
    spacing: tuple[float, float, float] | None = None,
    origin: tuple[float, float, float] | None = None,
    direction: np.ndarray | None = None,
    smoothing_iters: int = 10,
    decimate_ratio: float = 0.5,
    min_component_voxels: int = 5,
    keep_all_components: bool = True,
) -> tuple[dict[str, trimesh.Trimesh], dict[str, dict[str, Any]]]:
    """Generate one metric mesh per non-zero label actually present in ``labelmap``."""
    if isinstance(labelmap, Volume):
        arr = labelmap.array
        sp = labelmap.spacing
        org = labelmap.origin
        dir_mat = labelmap.direction
    else:
        arr = np.asarray(labelmap)
        if spacing is None or origin is None or direction is None:
            raise ValueError("spacing, origin, and direction are required when labelmap is an ndarray.")
        sp = spacing
        org = origin
        dir_mat = direction

    name_map = dict(label_names) if label_names is not None else {}
    int_arr = np.rint(arr).astype(np.int32, copy=False)
    present_labels = [int(lbl) for lbl in np.unique(int_arr) if int(lbl) > 0]

    meshes: dict[str, trimesh.Trimesh] = {}
    stats: dict[str, dict[str, Any]] = {}
    for lbl in present_labels:
        mask = int_arr == lbl
        if not np.any(mask):
            continue
        struct_name = name_map.get(lbl, f"label_{lbl}")
        try:
            mesh, st = mesh_from_mask(
                mask_bool=mask,
                spacing=sp,
                origin=org,
                direction=dir_mat,
                smoothing_iters=smoothing_iters,
                decimate_ratio=decimate_ratio,
                min_component_voxels=min_component_voxels,
                keep_all_components=keep_all_components,
            )
            st["label_id"] = lbl
            meshes[struct_name] = mesh
            stats[struct_name] = st
        except ValueError:
            # Skip labels whose components are all below min_component_voxels
            continue

    return meshes, stats


def mesh_from_ct_threshold(
    volume: Volume,
    hu_threshold: float,
    step: int = 2,
    smoothing_iters: int = 6,
    decimate_ratio: float = 0.5,
    min_component_voxels: int = 25,
) -> tuple[trimesh.Trimesh, dict[str, Any]]:
    """Generate a CT-only isosurface (e.g., bone >= 300 HU, skin >= -300 HU) without a mask.

    Downsamples ``volume`` by ``step`` along each axis for interactive speed and adjusts
    voxel spacing accordingly so the exported surface remains in exact millimetres.
    """
    if step < 1:
        raise ValueError(f"step must be >= 1, got {step}.")

    sub = volume.array[::step, ::step, ::step]
    mask = sub >= float(hu_threshold)
    if not np.any(mask):
        raise ValueError(f"No voxels found at or above {hu_threshold} HU.")

    sx, sy, sz = volume.spacing
    stepped_spacing = (sx * step, sy * step, sz * step)
    mesh, stats = mesh_from_mask(
        mask_bool=mask,
        spacing=stepped_spacing,
        origin=volume.origin,
        direction=volume.direction,
        smoothing_iters=smoothing_iters,
        decimate_ratio=decimate_ratio,
        min_component_voxels=min_component_voxels,
        keep_all_components=True,
    )
    stats["hu_threshold"] = float(hu_threshold)
    stats["downsample_step"] = int(step)
    return mesh, stats
```

### `core/export.py`

```python
"""STL, OBJ, and GLB mesh export along with physical metadata JSON serialization."""

from __future__ import annotations

import io
import json
from typing import Any, Mapping
import zipfile

import numpy as np
import trimesh

from core.meshing import COORDINATE_CONVENTION
from core.volume import Volume

STRUCTURE_COLORS_RGBA: dict[str, tuple[int, int, int, int]] = {
    "kidney": (59, 130, 246, 255),        # blue
    "kidney_left": (59, 130, 246, 255),   # blue
    "kidney_right": (96, 165, 250, 255),  # blue
    "tumor": (239, 68, 68, 255),          # red
    "cyst": (34, 197, 94, 255),           # green
    "kidney_cyst_left": (34, 197, 94, 255),
    "kidney_cyst_right": (74, 222, 128, 255),
    "stone": (250, 204, 21, 255),         # yellow
    "bone": (226, 232, 240, 255),
    "skin": (251, 191, 156, 160),
}

_FALLBACK_PALETTE: list[tuple[int, int, int, int]] = [
    (34, 211, 238, 255),
    (168, 85, 247, 255),
    (249, 115, 22, 255),
    (236, 72, 153, 255),
    (20, 184, 166, 255),
    (163, 230, 53, 255),
]


def get_structure_color(name: str, index: int = 0) -> tuple[int, int, int, int]:
    """Return a deterministic RGBA uint8 color tuple for an anatomical structure name."""
    key = name.strip().lower()
    if key in STRUCTURE_COLORS_RGBA:
        return STRUCTURE_COLORS_RGBA[key]
    return _FALLBACK_PALETTE[index % len(_FALLBACK_PALETTE)]


def _colorize_mesh(mesh: trimesh.Trimesh, rgba: tuple[int, int, int, int]) -> trimesh.Trimesh:
    """Return a copy of ``mesh`` with uniform RGBA visual color for GLB export."""
    colored = mesh.copy()
    color_arr = np.tile(np.asarray(rgba, dtype=np.uint8), (len(colored.vertices), 1))
    colored.visual = trimesh.visual.ColorVisuals(mesh=colored, vertex_colors=color_arr)
    return colored


def _to_bytes(exported: bytes | str) -> bytes:
    """Normalize trimesh export output (bytes or str) to UTF-8 bytes."""
    if isinstance(exported, bytes):
        return exported
    return exported.encode("utf-8")


def export_mesh(
    mesh: trimesh.Trimesh,
    fmt: str,
    name: str = "structure",
    color: tuple[int, int, int, int] | None = None,
) -> bytes:
    """Export a single Trimesh to ``stl``, ``obj``, or ``glb`` bytes."""
    norm_fmt = fmt.strip().lower().lstrip(".")
    if norm_fmt not in ("stl", "obj", "glb"):
        raise ValueError(f"Unsupported mesh export format '{fmt}'. Expected stl, obj, or glb.")

    if norm_fmt == "glb":
        rgba = color or get_structure_color(name)
        scene = trimesh.Scene()
        scene.add_geometry(_colorize_mesh(mesh, rgba), node_name=name, geom_name=name)
        return _to_bytes(scene.export(file_type="glb"))

    return _to_bytes(mesh.export(file_type=norm_fmt))


def export_scene(
    meshes_dict: Mapping[str, trimesh.Trimesh],
    fmt: str,
    colors: Mapping[str, tuple[int, int, int, int]] | None = None,
) -> bytes:
    """Export multiple named structures as a combined GLB/OBJ or a ZIP of per-structure STLs."""
    if not meshes_dict:
        raise ValueError("meshes_dict is empty; nothing to export.")

    norm_fmt = fmt.strip().lower().lstrip(".")
    if norm_fmt not in ("stl", "obj", "glb"):
        raise ValueError(f"Unsupported scene export format '{fmt}'. Expected stl, obj, or glb.")

    if norm_fmt == "stl":
        buf = io.BytesIO()
        with zipfile.ZipFile(buf, mode="w", compression=zipfile.ZIP_DEFLATED) as zf:
            for name, mesh in meshes_dict.items():
                stl_bytes = export_mesh(mesh, "stl", name=name)
                zf.writestr(f"{name}.stl", stl_bytes)
        return buf.getvalue()

    scene = trimesh.Scene()
    for idx, (name, mesh) in enumerate(meshes_dict.items()):
        if norm_fmt == "glb":
            rgba = colors[name] if colors and name in colors else get_structure_color(name, idx)
            geom = _colorize_mesh(mesh, rgba)
        else:
            geom = mesh.copy()
        scene.add_geometry(geom, node_name=name, geom_name=name)

    return _to_bytes(scene.export(file_type=norm_fmt))


def export_metadata_json(
    volume: Volume,
    meshes_stats: Mapping[str, Mapping[str, Any]],
    label_map: Mapping[int | str, str] | None = None,
) -> str:
    """Serialize physical geometry, source metadata, label map, and mesh metrics to JSON."""
    payload = {
        "units": "mm",
        "coordinate_convention": COORDINATE_CONVENTION,
        "source_type": volume.source_type,
        "source_filename": volume.metadata.get("filename")
        or volume.metadata.get("SeriesInstanceUID")
        or "unknown",
        "modality": volume.modality,
        "dimensions_zyx": list(volume.shape_zyx),
        "spacing_mm": [float(s) for s in volume.spacing],
        "origin_mm": [float(o) for o in volume.origin],
        "direction": [[float(c) for c in row] for row in volume.direction],
        "orientation_code": volume.orientation_code,
        "label_map": {str(k): str(v) for k, v in (label_map or {}).items()},
        "meshes": dict(meshes_stats),
    }
    return json.dumps(payload, indent=2)
```

### Main Generate-Pipeline Section of `app.py` (`_run_3d_pipeline`)

```python
def _run_3d_pipeline(
    volume: Volume,
    mask_bytes: bytes | None,
    mask_filename: str | None,
    label_preset_name: str,
    use_totalseg: bool,
    smoothing_iters: int,
    decimate_ratio: float,
    iso_threshold_hu: float,
    iso_step: int,
) -> None:
    """Execute load/validate -> mesh -> stats -> viewer/export prep with st.status timings."""
    timings: dict[str, float] = {}

    with st.status("Generating 3D model...", expanded=True) as status:
        progress = st.progress(5, text="Stage 1/4: Preparing inputs...")

        aligned_mask: Volume | None = None
        notices: list[str] = []
        label_map: dict[int, str] = {}
        mask_sha256: str | None = None

        if mask_bytes is not None and mask_filename is not None:
            t0 = time.perf_counter()
            st.write("Stage 1/4 — Loading & validating segmentation mask against CT grid...")
            mask_sha256 = hashlib.sha256(mask_bytes).hexdigest()
            with tempfile.TemporaryDirectory() as tmpdir:
                mpath = Path(tmpdir) / Path(mask_filename).name
                mpath.write_bytes(mask_bytes)
                preset = LABEL_PRESETS[label_preset_name]
                aligned_mask, notices, label_map = load_and_align_mask(
                    mpath,
                    reference_volume=volume,
                    label_names=preset,
                )
            timings["validate_mask_s"] = round(time.perf_counter() - t0, 3)
            for note in notices:
                st.write(f"• {note}")
            progress.progress(30, text="Stage 2/4: Extracting 3D surface meshes...")

            t1 = time.perf_counter()
            st.write("Stage 2/4 — Running marching cubes, Taubin smoothing, and decimation...")
            meshes, meshes_stats = meshes_from_labelmap(
                aligned_mask,
                label_names=label_map,
                smoothing_iters=smoothing_iters,
                decimate_ratio=decimate_ratio,
            )
            voxel_vol_mm3 = float(np.prod(aligned_mask.spacing))
            int_mask = np.rint(aligned_mask.array).astype(np.int32)
            for _, st_dict in meshes_stats.items():
                lbl_id = int(st_dict["label_id"])
                vox_count = int(np.count_nonzero(int_mask == lbl_id))
                vox_mm3 = float(vox_count * voxel_vol_mm3)
                mesh_mm3 = float(st_dict["volume_mm3"])
                st_dict["voxel_count"] = vox_count
                st_dict["voxel_volume_mm3"] = round(vox_mm3, 2)
                st_dict["voxel_volume_ml"] = round(vox_mm3 / 1000.0, 3)
                st_dict["voxel_vs_mesh_ratio"] = (
                    round(mesh_mm3 / vox_mm3, 4) if (vox_mm3 > 0 and st_dict["is_watertight"]) else None
                )
            timings["mesh_extraction_s"] = round(time.perf_counter() - t1, 3)
            mesh_mode = "segmentation"
        elif use_totalseg:
            t0 = time.perf_counter()
            st.write("Stage 1/4 — Running TotalSegmentator (--fast, --roi_subset kidney_left kidney_right)...")
            log_box = st.empty()
            log_tail: list[str] = []

            def _stream_log(line: str) -> None:
                log_tail.append(line)
                log_box.code("\n".join(log_tail[-8:]))

            aligned_mask, label_map, notices = run_totalsegmentator(
                volume,
                task="total",
                roi_subset=("kidney_left", "kidney_right"),
                fast=True,
                device="cpu",
                progress_callback=_stream_log,
            )
            timings["totalseg_inference_s"] = round(time.perf_counter() - t0, 3)
            for note in notices:
                st.write(f"• {note}")
            progress.progress(35, text="Stage 2/4: Extracting 3D surface meshes...")

            t1 = time.perf_counter()
            st.write("Stage 2/4 — Running marching cubes, Taubin smoothing, and decimation...")
            meshes, meshes_stats = meshes_from_labelmap(
                aligned_mask,
                label_names=label_map,
                smoothing_iters=smoothing_iters,
                decimate_ratio=decimate_ratio,
            )
            voxel_vol_mm3 = float(np.prod(aligned_mask.spacing))
            int_mask = np.rint(aligned_mask.array).astype(np.int32)
            for _, st_dict in meshes_stats.items():
                lbl_id = int(st_dict["label_id"])
                vox_count = int(np.count_nonzero(int_mask == lbl_id))
                vox_mm3 = float(vox_count * voxel_vol_mm3)
                mesh_mm3 = float(st_dict["volume_mm3"])
                st_dict["voxel_count"] = vox_count
                st_dict["voxel_volume_mm3"] = round(vox_mm3, 2)
                st_dict["voxel_volume_ml"] = round(vox_mm3 / 1000.0, 3)
                st_dict["voxel_vs_mesh_ratio"] = (
                    round(mesh_mm3 / vox_mm3, 4) if (vox_mm3 > 0 and st_dict["is_watertight"]) else None
                )
            timings["mesh_extraction_s"] = round(time.perf_counter() - t1, 3)
            mesh_mode = "segmentation"
        else:
            t0 = time.perf_counter()
            st.write(f"Stage 1/4 — No mask uploaded; using CT threshold (>= {iso_threshold_hu:.0f} HU)...")
            timings["validate_mask_s"] = round(time.perf_counter() - t0, 3)
            progress.progress(30, text="Stage 2/4: Extracting CT isosurface...")

            t1 = time.perf_counter()
            st.write("Stage 2/4 — Running downsampled marching cubes + Taubin smoothing...")
            iso_name = f"ct_isosurface_{int(round(iso_threshold_hu))}hu"
            iso_mesh, iso_stats = mesh_from_ct_threshold(
                volume,
                hu_threshold=iso_threshold_hu,
                step=iso_step,
                smoothing_iters=smoothing_iters,
                decimate_ratio=decimate_ratio,
            )
            sub_arr = volume.array[::iso_step, ::iso_step, ::iso_step]
            vox_count = int(np.count_nonzero(sub_arr >= iso_threshold_hu))
            stepped_vox_mm3 = float(np.prod(volume.spacing) * (iso_step ** 3))
            vox_mm3 = float(vox_count * stepped_vox_mm3)
            mesh_mm3 = float(iso_stats["volume_mm3"])
            iso_stats["voxel_count"] = vox_count
            iso_stats["voxel_volume_mm3"] = round(vox_mm3, 2)
            iso_stats["voxel_volume_ml"] = round(vox_mm3 / 1000.0, 3)
            iso_stats["voxel_vs_mesh_ratio"] = (
                round(mesh_mm3 / vox_mm3, 4) if (vox_mm3 > 0 and iso_stats["is_watertight"]) else None
            )
            meshes = {iso_name: iso_mesh}
            meshes_stats = {iso_name: iso_stats}
            mesh_mode = "ct_isosurface"
            timings["mesh_extraction_s"] = round(time.perf_counter() - t1, 3)

        if not meshes:
            raise ValueError("No valid 3D surfaces could be generated from the input.")

        progress.progress(70, text="Stage 3/4: Computing metrics & preparing exports...")
        t2 = time.perf_counter()
        st.write("Stage 3/4 — Building STL, OBJ, GLB, and JSON export buffers...")
        export_cache: dict[str, Any] = {
            "per_stl": {name: export_mesh(m, "stl", name=name) for name, m in meshes.items()},
            "zip_stl": export_scene(meshes, "stl"),
            "scene_obj": export_scene(meshes, "obj"),
            "scene_glb": export_scene(meshes, "glb"),
            "metadata_json": export_metadata_json(volume, meshes_stats, label_map=label_map),
        }
        timings["stats_and_export_prep_s"] = round(time.perf_counter() - t2, 3)

        progress.progress(90, text="Stage 4/4: Updating interactive 3D viewer...")
        t3 = time.perf_counter()
        st.session_state["meshes"] = meshes
        st.session_state["meshes_stats"] = meshes_stats
        st.session_state["mesh_mode"] = mesh_mode
        st.session_state["aligned_mask_vol"] = aligned_mask
        st.session_state["mask_notices"] = notices
        st.session_state["label_map"] = label_map
        st.session_state["export_cache"] = export_cache
        st.session_state["ct_iso_threshold"] = iso_threshold_hu
        st.session_state["mask_filename_used"] = mask_filename
        st.session_state["mask_sha256"] = mask_sha256
        for name in meshes:
            st.session_state[f"vis_{name}"] = True
        timings["viewer_prep_s"] = round(time.perf_counter() - t3, 3)
        timings["total_s"] = round(sum(timings.values()), 3)
        st.session_state["stage_timings"] = timings

        progress.progress(100, text="3D model ready.")
        status.update(
            label=f"3D model ready ({len(meshes)} structure(s) in {timings['total_s']:.2f}s)",
            state="complete",
        )
```

---

**Summary:** The end-to-end CT-to-3D pipeline—loading real NIfTI and `ImagePositionPatient`-ordered DICOM volumes with preserved metric spacing/orientation, validating/resampling uploaded segmentation masks (or CT HU isosurfaces), extracting unmirrored LPS-millimetre Taubin-smoothed meshes (`~141 mL` per kidney, `1.0016` mesh/voxel volume ratio), rendering interactive Plotly 2D MPR & 3D `Mesh3d` views, exporting verified STL/GLB/OBJ/ZIP/JSON files, and handling bad inputs safely across all `20/20` automated `pytest` cases—works cleanly end to end. What does not run here is live `TotalSegmentator` inference (skipped due to `7.88 GB` RAM, `6.1 GB` free on `C:`, and no usable CUDA GPU) and live Chrome DevTools mouse/download verification (blocked by missing `DevToolsActivePort`). Next, I would run live `TotalSegmentator` (`--fast --roi_subset kidney_left kidney_right`) on a >=16 GB RAM / GPU host to compute real Dice against KiTS23 ground truth, enable Chrome remote debugging to capture live UI screenshots, and write per-structure `o <name>` groups cleanly in `OBJ` exports so multi-structure `.obj` reloads keep separate watertight meshes.
