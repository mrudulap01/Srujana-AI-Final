# SurgiTwin Combined Workspace — Setup & Run Guide (Windows PowerShell)

Each Python project is kept in its own folder with its own virtual environment (`.venv`) to avoid dependency and package-name collisions (`backend/`, `core/`, `tests/`, `tools/`).

---

## 1. `team_m1` (Team Baseline: CT Pipeline + FastAPI Backend)

- **Python requirement:** Python 3.10+ (uses `X | None` type union syntax).
- **Create venv & install dependencies:**
  ```powershell
  cd "D:\Srujana AI final\team_m1"
  python -m venv .venv
  .\.venv\Scripts\Activate.ps1
  pip install -r requirements.txt
  ```
- **Run tests:**
  ```powershell
  python scripts\run_pure_tests.py
  pytest
  ```
- **Run FastAPI backend (`uvicorn`):**
  ```powershell
  $env:DATABASE_URL = "sqlite:///./surgitwin.db"
  $env:STORAGE_ROOT = "./data/studies"
  $env:API_KEYS = "svc-key:service,doc-key:doctor"
  uvicorn backend.app.main:app --reload
  ```
  - API docs: `http://127.0.0.1:8000/docs`
  - For JWT login auth instead of static API keys, set `$env:REQUIRE_AUTH = "1"`, `$env:ADMIN_USERNAME = "admin"`, `$env:ADMIN_PASSWORD = "<password>"` and log in via `POST /api/auth/login`.
  - Leave `API_KEYS` and `REQUIRE_AUTH` unset only for local DEV MODE (`dev` / `admin` bypass).

---

## 2. `kits_pipeline` (KiTS23 CT-to-3D Pipeline + SQLite Fallback Backend)

- **Python requirement:** Python 3.10+.
- **Create venv & install dependencies:**
  ```powershell
  cd "D:\Srujana AI final\kits_pipeline"
  python -m venv .venv
  .\.venv\Scripts\Activate.ps1
  pip install -r requirements.txt
  pip install -r requirements-backend.txt
  ```
  *(Optional AI segmentation: `pip install -r requirements-ai.txt` for PyTorch + TotalSegmentator; see `kits_pipeline\README.md`.)*
- **Run Streamlit CT-to-3D UI:**
  ```powershell
  cd "D:\Srujana AI final\kits_pipeline"
  .\.venv\Scripts\Activate.ps1
  streamlit run app.py
  ```
  - UI URL: `http://localhost:8501`
  - Note: KiTS23 sample CT files are not stored in `data\sample\` in this combined repo; upload a `.nii`/`.nii.gz` or DICOM series in the UI, or see `data\sample\README.md` to re-download `case_00064`.
- **Run Fallback FastAPI + SQLite Backend (`uvicorn`):**
  ```powershell
  cd "D:\Srujana AI final\kits_pipeline"
  .\.venv\Scripts\Activate.ps1
  .\.venv\Scripts\uvicorn.exe backend.main:app --host 127.0.0.1 --port 8000
  ```
- **Run tests:**
  ```powershell
  .\.venv\Scripts\pytest.exe -v
  ```

---

## 3. `team_auto` (Automatic CT -> 3D Model Glue Runner)

`team_auto` imports sibling code from `team_m1` (`surgitwin_ct`) and `team_m2` (`surgitwin_recon`) and optionally invokes an external `TotalSegmentator` environment (`SURGITWIN_TOTALSEG`). Because `team_auto\surgitwin_auto\auto.py` looks for sibling `m1`/`m2` folders by default while this combined workspace names them `team_m1`/`team_m2`, set `PYTHONPATH` before running `team_auto` (without editing copied files):

```powershell
$env:PYTHONPATH = "D:\Srujana AI final\team_m1;D:\Srujana AI final\team_m2"
```

- **Create venv & install combined dependencies (from `team_m1` + `team_m2`):**
  ```powershell
  cd "D:\Srujana AI final\team_auto"
  python -m venv .venv
  .\.venv\Scripts\Activate.ps1
  pip install -r "D:\Srujana AI final\team_m1\requirements.txt"
  pip install nibabel numpy scipy scikit-image vtk pyvista trimesh jsonschema pytest fast-simplification
  ```
- **Optional: Separate TotalSegmentator environment (Python 3.11 or 3.12 recommended for PyTorch wheels):**
  ```powershell
  python -m venv "D:\ts_env"
  & "D:\ts_env\Scripts\Activate.ps1"
  # Install PyTorch (CUDA or CPU) from https://pytorch.org, then:
  pip install TotalSegmentator
  deactivate
  setx SURGITWIN_TOTALSEG "D:\ts_env\Scripts\TotalSegmentator.exe"
  ```
- **Run synthetic end-to-end test (no TotalSegmentator or real CT required):**
  ```powershell
  cd "D:\Srujana AI final\team_auto"
  .\.venv\Scripts\Activate.ps1
  python make_dicom_from_nifti.py ..\team_m2\test_data\synthetic_case_001\ct_volume.nii.gz D:\sample_dicom
  python run_auto.py D:\sample_dicom --patient-id ST-TEST --study-id STUDY-1 --out D:\studies --method folder:..\team_m2\test_data\synthetic_case_001\gt --synthetic
  ```
- **Run on a real CT DICOM folder:**
  ```powershell
  python run_auto.py D:\my_ct_dicom --patient-id ST-P001 --study-id STUDY-001 --out D:\studies
  ```
