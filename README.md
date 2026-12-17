# SurgiTwin — Ureteroscopy (RIRS) Simulation & CT-to-3D Platform

> **Disclaimer:** Research prototype — **NOT for clinical diagnosis, treatment, or surgical planning.** All bundled sample scans (`KiTS23 case_00064`), synthetic models (`ST-TEST-SYN`), collecting-system centerlines, physics constants, and metrics are uncalibrated research prototypes.

---

## 1. Folder Structure

| Path | Purpose |
|---|---|
| `team_m1/` | FastAPI + SQLAlchemy backend (`backend/app/`), SQLite DB (`surgitwin.db`), study storage (`data/studies/`), PDF reports, and tests. |
| `kits_pipeline/` | Main **SurgiTwin Web Platform** (`web_app.py`, `web_ui/index.html`) on port `8501` + CT-to-3D reconstruction & Contract-3 packaging (`core/`), Word/Excel exporters (`core/report_export.py`), KiTS23 sample (`data/sample/kits23_case_00064/`), and legacy Streamlit fallback (`app.py`). |
| `team_m2/` & `team_auto/` | 3D centerline / lumen geometry library (`surgitwin_recon/`) and automated CT-to-package CLI (`run_auto.py`). |
| `model_packages/` | Contract-3 sample GLB + metadata packages (`m2_synthetic`, `kits23_real`, `kits23_real_nav_v2`, `m2_real_ai_one_case`). |
| `kits23-main/` | KiTS23 dataset & downloader (`dataset/case_XXXXX/`, `kits23/download.py`). |
| `unity/integrated/` | Integrated **Unity 6 (`6000.3.28f1` URP)** simulator (`MainMenu`, `PatientSelection`, `SurgicalEnvironment`, `Sandbox`). |
| `Build/SurgiTwin/` | Built Windows 64-bit standalone player (`SurgiTwin.exe`). |
| `docs/` | Organized documentation: `contracts/`, `guides/` (incl. `SETUP.md`), `reports/`, `logs/`, and `CONTROLS.md`. |
| `START_ALL.bat` | One-click launcher starting Backend (`:8000`) and Main Web UI (`:8501`). |
| `START_BACKEND.bat` | Starts `team_m1` FastAPI backend on `http://127.0.0.1:8000`. |
| `START_CONSOLE.bat` | Starts Main Web UI on `http://localhost:8501` (pass `--streamlit` for legacy Streamlit on `:8502`). |
| `SEED_DEMO.bat` | Seeds demo patient studies into the running backend via API. |

---

## 2. How to Run (Single Command)

From `D:\Srujana-AI-Final`:

```bat
START_ALL.bat
```

Then open **Main SurgiTwin Web UI** at `http://localhost:8501`:
1. Register a patient (**Name, Age, Sex, Disease**) on **Dashboard**, or run `SEED_DEMO.bat` once the backend is ready.
2. In **CT Scans**, click **Load sample case (KiTS23)** or upload `imaging.nii.gz` + `segmentation.nii.gz` (from any downloaded case in `kits23-main\dataset\case_XXXXX\`) to view Axial / Coronal / Sagittal MPR slices and generate 3D surfaces.
3. Inspect structures in **3D Models**, then open **Publish to Unity** -> **Build package and publish to Unity**.
4. Click **Launch Unity Simulator** (or open [SurgiTwin.exe](Build/SurgiTwin/SurgiTwin.exe)), run the simulation, press `F9` if you want a local trajectory JSON archive, and click **End session and generate report**.
5. View metrics and download **PDF**, **Word (`.docx` + JSON log)**, or **Excel (`.xlsx` F9 log)** in the **Reports** tab.

*(Setup & dependency details: [docs/guides/SETUP.md](docs/guides/SETUP.md); full control keys: [docs/CONTROLS.md](docs/CONTROLS.md).)*

---

## 3. Simulator Controls (Unity)

| Keys | Action |
|---|---|
| `W` / `S` | Advance / withdraw scope (or guidewire in Guidewire Mode) |
| `A` / `D` | Roll scope shaft |
| `Up` / `Down` | Deflect scope tip |
| `C` | Straighten scope tip |
| `Left Shift` | Fine-control multiplier |
| `Space` | Stop motion |
| `0` / `1` / `2` / `3` | Select trunk / Upper / Middle / Lower calyx path |
| `L` | Toggle laser READY / STANDBY |
| `E` / `Q` | Extend / retract active instrument (fibre or basket) |
| `F` or Left Click | Fire laser / close & grip basket |
| `B` | Swap laser fibre <-> retrieval basket |
| `R` | Open basket cage / release held fragment |
| `K` / `H` / `J` | Toggle Guidewire Mode / Access Sheath / DJ Stent |
| `I` / `[` / `]` | Irrigation pump on-off / decrease-increase pressure |
| `P` / `Tab` / `G` | Controls drawer / Swap endoscope PiP / Toggle visual effects |
| `F9` | Save local JSON session trajectory archive |
