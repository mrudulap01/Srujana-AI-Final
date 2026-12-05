# SurgiTwin – 3D Medical Reconstruction

Streamlit web application that turns real 3D CT scans (**DICOM series** or **NIfTI** `.nii` / `.nii.gz`) into interactive, metric (millimetre-scale) 3D anatomical models with multi-planar CT inspection and CAD/mesh export.

> **Research prototype – not for clinical use.**

---

## 1. Folder Structure

```text
SurgiTwin Part 1/
├── app.py                   # Thin Streamlit UI entrypoint
├── run.bat                  # One-click Windows launcher (.venv + streamlit run app.py)
├── requirements.txt         # Base Python stack
├── requirements-ai.txt      # Optional TotalSegmentator + PyTorch (not installed by default)
├── requirements-backend.txt # FastAPI + SQLAlchemy + httpx + fpdf2 backend API dependencies
├── backend/                 # FastAPI + SQLAlchemy + SQLite REST API & PDF report generator
│   ├── main.py              # Endpoints, static GLB/PDF serving, startup seeding
│   ├── database.py          # SQLAlchemy engine (SQLite default, PostgreSQL drop-in)
│   ├── models.py            # ORM models (Patient, Study, ModelPackage, Session, Event, Report)
│   ├── schemas.py           # Pydantic v2 validation schemas
│   ├── pdf_report.py        # fpdf2 clinical-style PDF report generator
│   └── seed.py              # Idempotent KiTS23 case_00064 demo seed
├── README.md
├── AGENT_RULES.md           # Non-negotiable engineering constraints
├── DATASET_REPORT.md        # Investigation of candidate kidney CT datasets
├── .streamlit/
│   └── config.toml          # Dark navy/blue theme + 2000 MB upload limit
├── core/                    # Pure Python imaging & meshing library (no Streamlit imports)
│   ├── __init__.py
│   ├── io_loader.py         # NIfTI + DICOM series loading & spatial checks
│   ├── volume.py            # Volume dataclass, HU windowing, direction-aware MPR slicing
│   ├── meshing.py           # Marching cubes, Taubin smoothing, quadric decimation
│   ├── export.py            # STL, OBJ, GLB (named colored nodes), ZIP, metadata JSON
│   ├── segmentation.py      # Mask validation/alignment & optional TotalSegmentator
│   ├── viewer.py            # Plotly 3D Mesh3d & 2D MPR slice builders
│   ├── package_builder.py   # Centered glTF (patient_model/, metres, +Y up) exporter
│   └── stone_insertion.py   # Synthetic ~8 mm test stone insertion (simulation only) & HU threshold check
├── tests/
│   ├── smoke_load.py        # Real-data NIfTI & DICOM loading smoke test
│   ├── smoke_mesh.py        # Real-data meshing & export smoke test
│   ├── test_app_v1.py       # Streamlit AppTest checks for CT Viewer & Metadata
│   ├── test_app_v2.py       # AppTest checks for 3D Model, mask overlay & STL export
│   ├── test_totalsegmentator.py # Feature-flag & mocked subprocess CLI tests
│   └── test_verification.py # 8-test geometric, spacing, DICOM & orientation verification suite
└── data/
    ├── sample/              # KiTS23 case_00064 NIfTI + paired TCIA C4KC-KiTS DICOM series
    └── outputs/             # Exported STL / OBJ / GLB / JSON verification artifacts
```

---

## 2. Installation (Windows PowerShell)

```powershell
python -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install -r requirements.txt
```

---

## 3. Where to Get Data (Single-Case KiTS23 + Paired DICOM)

A verified sample case (`case_00064`, NIfTI imaging + segmentation mask + paired 53-slice DICOM series) is already in `data/sample/`. To re-download a single KiTS23 case without fetching the full 42 GB dataset:

```powershell
New-Item -ItemType Directory -Force -Path "data/sample/kits23_case_00064" | Out-Null
Invoke-WebRequest -Uri "https://huggingface.co/datasets/neheller/KiTS-Challenge-Imaging/resolve/main/images/case_00064.nii.gz" -OutFile "data/sample/kits23_case_00064/imaging.nii.gz"
Invoke-WebRequest -Uri "https://huggingface.co/datasets/neheller/KiTS-Challenge-Imaging/resolve/main/segmentations/case_00064.nii.gz" -OutFile "data/sample/kits23_case_00064/segmentation.nii.gz"
```

Paired original DICOM series (`C4KC-KiTS` `KiTS-00064` arterial CT, 53 slices):

```powershell
New-Item -ItemType Directory -Force -Path "data/sample/c4kc_kits_00064_dicom" | Out-Null
Invoke-WebRequest -Uri "https://services.cancerimagingarchive.net/nbia-api/services/v1/getImage?SeriesInstanceUID=1.3.6.1.4.1.14519.5.2.1.6919.4624.590821776810782267020376827335" -OutFile "data/sample/c4kc_kits_00064_dicom.zip"
Expand-Archive -Path "data/sample/c4kc_kits_00064_dicom.zip" -DestinationPath "data/sample/c4kc_kits_00064_dicom" -Force
Remove-Item "data/sample/c4kc_kits_00064_dicom.zip"
```

---

## 4. How to Run

**Option A — Batch script:**
```powershell
.\run.bat
```

**Option B — PowerShell:**
```powershell
.\.venv\Scripts\Activate.ps1
streamlit run app.py
```

Open `http://localhost:8501` in your browser.

---

## 5. How to Use Each Feature

1. **Upload / Load Sample:** In the sidebar (**1. CT Scan**), click **Load sample case (KiTS23)** for an instant demo, or upload a `.nii`/`.nii.gz` volume or a DICOM `.zip`/multi-`.dcm` series.
2. **Segmentation or CT Threshold:** In **2. Segmentation**, upload a `.nii`/`.nii.gz` mask (auto-staged when using the sample case), enable TotalSegmentator if installed, or leave blank to extract a **CT isosurface** (adjustable HU threshold slider, labeled clearly as *not a segmentation*).
3. **Mesh Options & Generate:** Adjust **Smoothing iterations (Taubin)** and **Mesh decimation ratio**, then click **Generate 3D Model**.
4. **Inspect (3D Model / CT Viewer / Metadata):**
   - **3D Model:** Rotate/zoom/pan in physical millimetres (`aspectmode="data"`), toggle structure visibility checkboxes, adjust mesh opacity without recomputing, click **Reset camera**, view the **Axial CT Reference** thumbnail beside the 3D scene, inspect **Structure Measurements** (`mL`, `mm²`, vertices, faces, bounding box), and expand **Verification** for input SHA-256 hashes and mesh-vs-voxel volume ratios.
   - **CT Viewer:** Browse Axial, Coronal, and Sagittal slices with physical aspect ratios, Window/Level presets (*Abdomen*, *Soft Tissue*, *Bone*, *Lung*, *Custom*), and optional segmentation mask overlay.
   - **Metadata:** View physical volume summary, anonymized DICOM/NIfTI tags, and pipeline stage timings.
5. **Download:** Export per-structure `.stl`, combined `_stls.zip`, multi-node colored `.glb`, combined `.obj`, and `_metadata.json`.

---

## 6. Label Maps

- **KiTS23 preset (`KITS23_LABELS`):** `{1: "kidney", 2: "tumor", 3: "cyst"}` (3D viewer & GLB colors: kidney = blue `#3B82F6`, tumor = red `#EF4444`, cyst = green `#22C55E`; stone = yellow `#FACC15` if present in a user-supplied mask).
- **TotalSegmentator preset (`TOTALSEGMENTATOR_LABELS`):** Derived strictly from label IDs actually present in the model output.
- Empty/absent labels are skipped automatically.

---

## 7. How DICOM Is Handled

- Uses `SimpleITK.ImageSeriesReader` with `GetGDCMSeriesFileNames` so slices are sorted by **`ImagePositionPatient`** projected onto the slice normal (`ImageOrientationPatient`), never by filename.
- If multiple DICOM series are present in a folder or `.zip`, all series are cataloged and the series with the most slices is selected and reported.
- Applies **`RescaleSlope` and `RescaleIntercept`** into `float32` Hounsfield Units (HU).
- Checks and **warns without silent resampling** on non-uniform slice spacing, duplicate slice positions, or gantry tilt/shear; rejects single-slice or uncalibrated inputs lacking spatial tags.
- Extracts anonymized `PatientID` (`ANON-<sha256>`), `Modality`, `StudyDescription`, `SeriesDescription`, `Manufacturer`, `KVP`, `SliceThickness`, `PixelSpacing`, slice count, rows, and columns.

---

## 8. Enabling Optional TotalSegmentator

`TotalSegmentator` and `torch` are isolated in `requirements-ai.txt`:

```powershell
pip install -r requirements-ai.txt
```

- **Requirements & Weights:** Python `>= 3.10`, `torch >= 2.0.0`, `nnunetv2 >= 2.3.1`; `--fast` (3 mm, Task `297`) downloads `135.4 MB`; full 1.5 mm `total` downloads `~1.17 GB`.
- **License:** Open tasks (`total`, `total_mr`, `body`, `kidney_cysts`, etc.) are **Apache-2.0**; specialized subtasks require a separate academic/commercial license.
- **CPU Mode:** Automatically uses `--fast --roi_subset kidney_left kidney_right` on CPU (~1–3 min on a 4-core CPU; >=16 GB RAM recommended).
- **Offline pre-download:** Run `totalseg_download_weights -t total` on an online machine and copy `~/.totalsegmentator`.
- **Scope note:** TotalSegmentator segments kidneys, cysts, and organs — it **does not segment kidney stones**.

**Documented Future Option (Not Implemented): MONAI `renalStructures_UNEST_segmentation`**
- 3D UNEST hierarchical transformer (`Project-MONAI/model-zoo`) for contrast-enhanced arterial/venous CT (`96×96×96` patches) outputting `0=Background, 1=Renal Cortex, 2=Medulla, 3=Pelvicalyceal System`; trained on 16 GB GPU; requires `monai` + `torch` + checkpoint download. Not implemented in Part 1.

---

## 9. Running Tests

```powershell
.\.venv\Scripts\pytest.exe -v
```

Smoke tests on real sample files:
```powershell
.\.venv\Scripts\python.exe tests/smoke_load.py
.\.venv\Scripts\python.exe tests/smoke_mesh.py
```

---

## 10. Coordinate Convention

All reconstructed 3D meshes and exported STL / OBJ / GLB coordinates use the **DICOM / SimpleITK LPS patient coordinate convention in millimetres (`mm`)**:
- **`+X`** = Left
- **`+Y`** = Posterior
- **`+Z`** = Superior

Voxel indices `(ix, iy, iz)` map to physical LPS coordinates via:

$$\mathbf{p}_{\text{LPS}} = \text{origin} + \mathbf{D} \cdot \begin{bmatrix} i_x \cdot s_x \\ i_y \cdot s_y \\ i_z \cdot s_z \end{bmatrix}$$

Face winding accounts for axis permutations and `det(direction)` so triangle normals point outward (`mesh.volume > 0`) and structures are never mirrored.

---

## 11. FastAPI Backend (`backend/`) & Database

Install backend dependencies and start the API server:

```powershell
pip install -r requirements-backend.txt
.\.venv\Scripts\uvicorn.exe backend.main:app --host 127.0.0.1 --port 8000
```

- **Endpoints:**
  - `POST /api/patients`, `GET /api/patients` (seeded with `KiTS-00064` demo patient on startup)
  - `POST /api/studies`
  - `GET /api/models/{id}` + static `.glb` / `metadata.json` downloads under `/static/models/{id}/{filename}`
  - `POST /api/sessions`, `GET /api/sessions/{id}`, `POST /api/sessions/{id}/events`
  - `POST /api/reports` (generates a PDF report with patient info, model info + synthetic-stone disclaimer, and chronological event timeline, served under `/static/outputs/reports/...`)
- **PostgreSQL Drop-In Replacement:** By default `backend/database.py` uses SQLite (`sqlite:///./data/surgitwin.db`). SQLAlchemy 2.0 ORM models and schemas are standard ANSI SQL/JSON, so PostgreSQL is a drop-in replacement by setting `SURGITWIN_DATABASE_URL` (for example `postgresql+psycopg://user:password@localhost:5432/surgitwin`).

---

## 12. Console + Simulator flow

1. **Start Member 1's backend** (see `SETUP.md`):
   ```powershell
   cd "D:\Srujana AI final\team_m1"
   .\.venv\Scripts\Activate.ps1
   $env:DATABASE_URL = "sqlite:///./surgitwin.db"
   $env:STORAGE_ROOT = "./data/studies"
   $env:API_KEYS = "svc-key:service,doc-key:doctor"
   uvicorn backend.app.main:app --reload
   ```
2. **Run the SurgiTwin Console (Streamlit):**
   ```powershell
   cd "D:\Srujana AI final\kits_pipeline"
   .\.venv\Scripts\Activate.ps1
   streamlit run app.py
   ```
   Verify the sidebar Base URL (`http://127.0.0.1:8000`) and API key match the backend (`Backend: ONLINE`).
3. **Load and segment a CT scan:** upload a CT (or click **Load sample case (KiTS23)**), pair a segmentation mask or run TotalSegmentator, and click **Generate 3D Model**.
4. **Publish to the simulator:** open the **Simulator Link** tab, confirm `patient_id` (pseudonym e.g. `ST-K064`), `study_id` (`STUDY-K064`), and mask provenance, then click **Build package and publish**.
5. **Run surgery in Unity and pull the report:** open the Unity simulator, press **Refresh** in the patient list, select the patient/study, run the procedure, then paste the `SESSION-...` ID back into **Simulator Link** to view metrics and download the PDF report.

The optional radiology-report box is hidden by default; set `SURGITWIN_SHOW_RADIOLOGY=1` to show it.

---

## 13. Known Limitations

- **Research prototype only** — not cleared or intended for clinical diagnosis or surgical planning.
- **No kidney stone model** — neither KiTS23 nor TotalSegmentator segments kidney stones.
- **Synthetic test stone (`stone_001.glb` / `core/stone_insertion.py`):** When `Insert SYNTHETIC test stone` is enabled or `python -m core.stone_insertion` is run, `stone_001.glb` (`~8 mm` irregular blob inside `kidney_left`'s renal sinus) is explicitly labeled **`SYNTHETIC – inserted for simulation testing, not a patient finding`** in the UI, `metadata.json`, and documentation. It is **not** a patient finding or clinical stone detection.
- **HU >= 300 threshold candidate check (`find_stone_candidates_hu`):** Reports voxels `>= 300 HU` inside the kidney mask strictly as an attenuation check (on `KiTS23 case_00064`, `0` of `113,698` kidney voxels reach `300 HU`, max `239.0 HU`). It is **not** validated stone detection.
- **Hardware constraints** — `TotalSegmentator` is not preinstalled in `.venv` (`requirements-ai.txt`) and requires >=16 GB RAM or a CUDA GPU for comfortable inference.
- **CT-only mode** — without a mask or AI segmentation, the CT threshold mode produces a HU isosurface, not an anatomical segmentation.
