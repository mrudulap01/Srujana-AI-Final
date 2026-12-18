# SurgiTwin — Patient-Specific Ureteroscopy (RIRS) Simulation & CT-to-3D Platform

> **Disclaimer:** Research prototype — **NOT for clinical diagnosis, treatment, or surgical planning.** All bundled sample scans (`KiTS23 case_00064`), synthetic packages (`ST-TEST-SYN`), collecting-system centerlines, tissue/fluid/laser constants, and reported simulation metrics are strictly uncalibrated research prototypes.

SurgiTwin is an end-to-end **Virtual Renal Stone Surgery (RIRS) Platform** combining:
1. **CT-to-3D Web Platform** (`kits_pipeline`, FastAPI + interactive HTML/Three.js UI on `http://localhost:8501`)
2. **Backend Registry, Auth, Telemetry & Reporting API** (`team_m1`, FastAPI + SQLite/PostgreSQL on `http://127.0.0.1:8000`)
3. **Interactive Unity 6 Surgical Simulator** (`unity/integrated`, Unity `6000.3.28f1` URP with kinematic flexible ureteroscope, laser lithotripsy, voxel fragmentation, basket retrieval, accessories, and lumped fluid/thermal/tissue models)

---

## Table of Contents
1. [How the System Works (End-to-End Architecture)](#1-how-the-system-works-end-to-end-architecture)
2. [Key Features](#2-key-features)
3. [Folder Structure](#3-folder-structure)
4. [Setup Guide for a New Laptop](#4-setup-guide-for-a-new-laptop)
5. [Daily Run Commands & Demo Workflow](#5-daily-run-commands--demo-workflow)
6. [Using KiTS23 Cases & Custom CT Scans](#6-using-kits23-cases--custom-ct-scans)
7. [Unity Simulator Controls](#7-unity-simulator-controls)
8. [Verification & Automated Tests](#8-verification--automated-tests)
9. [Known Limitations](#9-known-limitations)

---

## 1. How the System Works (End-to-End Architecture)

```text
  [1. CT + Mask Input]       NIfTI (.nii/.nii.gz) or DICOM (.dcm/.zip)
           │                 loaded in SimpleITK preserving spacing/origin/direction (LPS mm)
           ▼
  [2. Segmentation & 3D]     Uploaded Mask (KiTS23) / TotalSegmentator AI / HU Threshold
           │                 ──► Connected-component cleanup ──► Marching Cubes (level 0.5)
           │                 ──► Taubin Smoothing + Quadric Decimation ──► Three.js Preview
           ▼
  [3. Contract-3 Package]    LPS (mm) ──► RAS+ (mm) ──► glTF 2.0 (.glb, metres, +Y up)
           │                 + Generic collecting-system centerlines.json
           │                 + Optional synthetic stone inserted along chosen calyx
           │                 + Schema-validated metadata.json ──► zipped patient_model.zip
           ▼
  [4. Backend API (:8000)]   Patient & Study registration, Package storage, Auth (API Key / JWT),
           │                 12 telemetry event types ingested in real time from Unity
           ▼
  [5. Unity 6 Simulator]     Loads package via glTFast + Member 4 PatientModelLoader
           │                 Tracks scope, laser pulses, voxel stone splitting, basket extraction,
           │                 irrigation/visibility/thermal/tissue stress & bleeding
           ▼
  [6. Reports & Exports]     Web UI Reports tab: Summary Metrics, Event Timeline,
                             PDF report + Word (.docx + JSON log) + Excel (.xlsx F9 log)
```

---

## 2. Key Features

### A. Unified Web Platform (`kits_pipeline` — Port `8501`)
- **Dashboard & Simplified Patient Intake:** Register patients (**Name, Age, Sex, Disease**) synced to backend pseudonymised IDs (`ST-P001`), view status metrics and live activity feed.
- **Patient Management & Cascade Delete:** Filter/search patients, inspect studies and ready models, or **permanently delete** a patient (cascading across backend DB rows, study files, `kits_pipeline/data/outputs`, Unity `StreamingAssets`, and local `AppData\LocalLow` session logs).
- **CT Scans & MPR Slice Viewer:**
  - One-click **Load sample case (KiTS23 `case_00064`)** or drag-and-drop custom NIfTI / DICOM / KiTS23 `.nii.gz` files.
  - Real-time **Axial, Coronal, and Sagittal MPR viewer** resampled to true physical pixel aspect ratios, with interactive **WL / WW** controls and color-coded mask overlay.
  - Supports **Uploaded/Sample Mask**, **Pretrained TotalSegmentator AI**, and **CT Threshold Isosurface** modes, plus Taubin smoothing, quadric decimation, tumour/cyst exclusion toggles, and **STL / GLB / OBJ / Metadata JSON** downloads.
- **Interactive 3D Anatomy Viewer:** WebGL **Three.js** viewer (with offline 2D canvas fallback and optional MSD/BioDigital reference toggle), structure visibility toggles, click-to-inspect volume/diameter/HU stats.
- **Publish to Unity:** Choose calyx (`Auto`, `Upper`, `Middle`, `Lower`) and optional stone seed, toggle synthetic stone, placeholder centerlines, tumour, and cyst inclusion, publish schema-validated Contract-3 packages directly to `team_m1`, and launch `SurgiTwin.exe`.
- **Reports & Session History:** Scrollable session list + live backend metrics & timeline + three export formats:
  - **PDF**: Official `team_m1` ReportLab clinical-prototype simulation report.
  - **Word (`.docx`)**: Complete report tables + timeline + formatted **Session Log JSON**.
  - **Excel (`.xlsx`)**: Structured **Unity `F9` local session log** workbook (`F9_Log_Summary`, `F9_Events`, `F9_Trajectory` sheets, falling back to backend session logs if no `F9` archive exists).
- **Settings:** Dark Matte Bluey Black / Light theme switcher, backend URL & API key config, render quality, default laser parameters. *(Legacy Streamlit console remains available as an optional fallback via `START_CONSOLE.bat --streamlit` on port `8502`.)*

### B. Backend Service (`team_m1` — Port `8000`)
- FastAPI + SQLAlchemy (`sqlite:///./surgitwin.db` or PostgreSQL via `psycopg`).
- API-Key RBAC (`svc-key:service`, `doc-key:doctor`) and optional JWT user login (`REQUIRE_AUTH=1`).
- Strict schema validation (`extra="forbid"` rejecting raw PHI fields) + audit logging (`audit_log`).
- Endpoints for Patients (incl. cascade `DELETE`), Studies, Model Packages, Simulation Sessions, Event ingestion (`EVENT_TYPES`), and ReportLab PDF generation.

### C. Unity 6 Surgical Simulator (`unity/integrated` — Unity `6000.3.28f1` URP)
- **Realistic Rendering & UI:** Translucent Taubin-smoothed renal shader (`SurgiTwin/URPKidneyTranslucent`), key/fill/rim lighting, ACES tonemapping, slide-out accordion drawer (`P`) with resizable width, Dark/Light mode toggle, draggable & resizable circular endoscope PiP window (`Tab` swaps views), and gradual `0–100%` endoscope tip light.
- **Kinematic Flexible Ureteroscope (`ScopeController`):** Follows multi-branch collecting-system centerlines (`0` Trunk, `1–3` Calyces), distal bending limited dynamically by working-channel tool stiffness, sphere-query lumen collision feedback (`WallContact`), `MovementTracker` telemetry.
- **Laser Lithotripsy & Voxel Fragmentation:** Switchable `Ho:YAG` and `Thulium` profiles with energy/frequency/pulse duration/fibre diameter (`200–550 µm`) controls, `StoneBody` 3D voxel grids (~28 voxels across longest axis), laser ablation to dust, Voronoi stone splitting, smooth display surface nets, `FragmentPusher` displacement, irrigation flow carry, and lumen containment (`LumenGuard`).
- **Retrieval Basket & Surgical Accessories:** Single working channel (`B` swaps laser <-> basket), oversized-piece exit cap (`maxExtractableSizeM`) with `R` drop-out release, plus **Guidewire (`K`)**, **Access Sheath (`H`)**, **DJ Stent (`J`)**, and **Irrigation Pump (`I`, `[`, `]`)** with animated placement.
- **Lumped Physics & Tissue Models *(UNCALIBRATED placeholders)*:** Hagen-Poiseuille irrigation pressure (`Pir`) and flow (`mL/min`), fluid heating (`dT`), dust + blood optical visibility haze + particle streams (`IrrigationParticleEffects`, capped at 300 live particles), and mucosal irritation + bleed decals/particles (`TissueSystem`).
- **Recording & Replay:** `SimulationSessionRecorder` posts backend events cleanly with offline `.jsonl` fallback; `SessionRecorder` (`F9`) saves full trajectory + telemetry JSON to `Application.persistentDataPath` for read-only playback in `SessionReplayer`.

---

## 3. Folder Structure

```text
SurgiTwin/
├── team_m1/                  # FastAPI backend, SQLite DB, PDF reports, CT utils, tests
├── kits_pipeline/            # Main Web Console (web_app.py + web_ui/index.html), CT->3D core/, exports
├── team_m2/                  # Centerline generation & reconstruction package core
├── team_auto/                # Automated CLI DICOM -> Contract-3 package runner
├── model_packages/           # Prebuilt Contract-3 demo GLB packages (m2_synthetic, kits23_real_nav_v2, etc.)
├── kits23-main/              # KiTS23 segmentation masks, dataset metadata, and HuggingFace downloader
├── unity/integrated/         # Unity 6 (6000.3.28f1 URP) simulator project & automated tests
├── Build/SurgiTwin/          # Compiled Windows 64-bit standalone player (SurgiTwin.exe) [git-ignored]
├── docs/
│   ├── contracts/            # Interface contracts (CT input, coordinate system, GLB, centerlines)
│   ├── guides/               # SETUP.md, user manual, API cheatsheet, M4 guide, test checklists
│   ├── logs/                 # Latest smoke_test_result.json, compile/build logs, screenshots
│   ├── reports/              # Event mapping, physics models, loader decision, integration reports
│   ├── schema_proposal/      # JSON Schema v1.1 used at runtime to validate Unity model packages
│   └── CONTROLS.md           # Auto-generated keyboard/mouse bindings table
├── START_ALL.bat             # Single command to launch Backend (:8000) + Main Web Console (:8501)
├── START_BACKEND.bat         # Launch FastAPI Backend only
├── START_CONSOLE.bat         # Launch Main Web UI (:8501) or legacy Streamlit (--streamlit on :8502)
└── SEED_DEMO.bat             # Seed demo patients & 3D packages into backend via API
```

---

## 4. Setup Guide for a New Laptop

Because Python `.venv` folders, SQLite databases, large NIfTI/CT files (`*.nii.gz`), Unity `Library/`, and compiled `Build/` outputs are `.gitignore`d, follow these steps once on a new Windows 10/11 laptop:

### Prerequisites
- **Git**
- **Python 3.10 – 3.12** *(Python 3.11 or 3.12 recommended; verify `python --version`)*
- **Unity Hub** + **Unity Editor `6000.3.28f1`** *(only needed if you want to edit or rebuild `SurgiTwin.exe`)*

### Step 1: Clone the Repository
```powershell
git clone https://github.com/mrudulap01/Srujana-AI-Final.git
cd Srujana-AI-Final
git checkout member4/stage2
```

### Step 2: Set Up `team_m1` Virtual Environment (Backend)
```powershell
cd team_m1
python -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install --upgrade pip
pip install -r requirements.txt
deactivate
cd ..
```

### Step 3: Set Up `kits_pipeline` Virtual Environment (Web Console & 3D Reconstruction)
```powershell
cd kits_pipeline
python -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install --upgrade pip
pip install -r requirements.txt
pip install -r requirements-backend.txt
deactivate
cd ..
```
*(Optional — only if you want TotalSegmentator AI on raw CTs without masks: create a separate Python 3.11/3.12 venv and `pip install -r kits_pipeline\requirements-ai.txt`, or follow [docs/guides/SETUP.md](docs/guides/SETUP.md).)*

### Step 4: Restore the Bundled KiTS23 Sample Case *(Optional, Recommended)*
The **Load sample case (KiTS23)** button looks for `imaging.nii.gz` + `segmentation.nii.gz` inside `kits_pipeline\data\sample\kits23_case_00064\`:
```powershell
mkdir kits_pipeline\data\sample\kits23_case_00064 -Force
Copy-Item "kits23-main\dataset\case_00064\segmentation.nii.gz" "kits_pipeline\data\sample\kits23_case_00064\segmentation.nii.gz"
Invoke-WebRequest -Uri "https://huggingface.co/datasets/neheller/KiTS-Challenge-Imaging/resolve/main/images/case_00064.nii.gz" -OutFile "kits_pipeline\data\sample\kits23_case_00064\imaging.nii.gz"
```

### Step 5: Open / Build the Unity Simulator
1. Open **Unity Hub** -> **Add project from disk** -> select `<repo>\unity\integrated` (Unity `6000.3.28f1`).
2. First open generates `Library/` automatically (takes a few minutes once).
3. To create the standalone Windows executable used by **Launch Unity Simulator** in the Web UI:
   - In the Unity top menu, click **`SurgiTwin -> Build Standalone Win64`** *(outputs to `Build\SurgiTwin\SurgiTwin.exe`)*, **or**
   - Press **Play** directly inside the Unity Editor with `Assets\Scenes\MainMenu.unity` open.

---

## 5. Daily Run Commands & Demo Workflow

From the repository root:

```bat
START_ALL.bat
```

1. **Wait ~5 seconds** for both terminal windows (`SurgiTwin Backend (8000)` and `SurgiTwin Web UI (8501)`) to show `Uvicorn running`.
2. *(First time / optional)* Run `SEED_DEMO.bat` to populate 3 sample patients/models (`ST-TEST-SYN`, `ST-K064`, `ST-REAL-001`).
3. Open **`http://localhost:8501`** in your browser:
   - **Dashboard:** Register a patient (Name, Age, Sex, Disease).
   - **CT Scans:** Click **Load sample case (KiTS23)** (or upload CT + segmentation files), explore Axial / Coronal / Sagittal MPR slices.
   - **3D Models:** Inspect extracted kidney/tumor/cyst/stone meshes in Three.js or export STL/GLB/OBJ/JSON.
   - **Publish to Unity:** Choose stone calyx/seed and inclusions, click **Build package and publish to Unity**, then click **Launch Unity Simulator**.
   - **Unity (`SurgiTwin.exe` or Editor):** Click **Start** -> **Refresh** -> choose study -> **Load model and open surgical view** -> navigate, laser, basket, press `F9` if saving a local trajectory archive -> **End session and generate report**.
   - **Reports (Web UI):** Refresh sessions, inspect telemetry & timeline, and download **PDF**, **Word (`.docx` + JSON log)**, or **Excel (`.xlsx` F9 log)**.

*(Optional legacy UI: run `START_CONSOLE.bat --streamlit` for the old Streamlit console on `http://localhost:8502`.)*

---

## 6. Using KiTS23 Cases & Custom CT Scans

The `kits23-main\dataset\case_XXXXX\` folders ship with **segmentation masks only** (`segmentation.nii.gz` + `instances\`). To test any case:
1. Download its CT scan from KiTS23's Hugging Face storage (example for `case_00000`):
   ```powershell
   Invoke-WebRequest -Uri "https://huggingface.co/datasets/neheller/KiTS-Challenge-Imaging/resolve/main/images/case_00000.nii.gz" -OutFile "kits23-main\dataset\case_00000\imaging.nii.gz"
   ```
2. In the Web UI (**CT Scans**), drag & drop **only**:
   - `imaging.nii.gz` *(CT volume)*
   - `segmentation.nii.gz` *(combined kidney + tumor + cyst label map — do not upload `instances\`)*
3. Click **Upload & process**.

---

## 7. Unity Simulator Controls

| Keys | Category | Action |
|---|---|---|
| `W` / `S` | Scope / Guidewire | Advance / withdraw ureteroscope *(or guidewire in Guidewire Mode; withdrawing basket to depth <= 1 cm retrieves held fragments)* |
| `A` / `D` | Scope Navigation | Roll scope shaft (`-` / `+`) |
| `Up` / `Down` | Scope Navigation | Deflect distal tip (`+` / `-`) |
| `C` / `Space` / `Left Shift` | Scope Navigation | Straighten tip / Emergency stop / Fine control multiplier |
| `0` / `1` / `2` / `3` | Path Selection | Switch path: Main trunk / Upper / Middle / Lower calyx |
| `B` | Working Channel | Swap laser fibre <-> retrieval basket |
| `E` / `Q` | Active Tool | Extend / retract active fibre or basket |
| `L` | Laser | Toggle Laser `READY` / `STANDBY` |
| `F` or `Left Mouse` | Laser / Basket | Hold to fire laser *(if fibre active)* or close & grip basket *(if basket active)* |
| `R` | Basket | Open basket cage / release held or oversized piece at exit |
| `K` / `H` / `J` | Accessories | Toggle Guidewire Mode / Access Sheath / DJ Stent |
| `I` / `[` / `]` | Irrigation | Toggle pump ON/OFF / decrease pressure / increase pressure |
| `P` / `Tab` / `G` | View & UI | Toggle Controls Drawer / Swap Main & Endoscope PiP views / Toggle effects |
| `F9` | Recording | Save full local trajectory + events JSON (`AppData\LocalLow\...\surgitwin_m4_session_*.json`) |

*(See [docs/CONTROLS.md](docs/CONTROLS.md) for the code-reflected binding table.)*

---

## 8. Verification & Automated Tests

Run from the repository root in PowerShell:

```powershell
# Backend API & cascade-delete / metrics tests
.\team_m1\.venv\Scripts\python.exe -m pytest team_m1\tests -q

# CT meshing, packaging, Web UI E2E, Word/Excel exports & verification tests
.\kits_pipeline\.venv\Scripts\python.exe -m pytest kits_pipeline\tests -q
```

Latest verified checks on `member4/stage2`:
- `team_m1\tests`: **63 passed**
- `kits_pipeline\tests`: **46 passed**, 2 skipped, 1 xfailed *(pre-existing optional/legacy cases)*
- Unity PlayMode SmokeTest (`SmokeTestRunner.RunAll`): **`overall_passed: true`**, `SurgicalEnvironment` 9/9 checks & `Sandbox` 4/4 checks (`0` errors, mass conservation `relErr = 0.0000 %`)
- Unity Standalone Win64 Build (`Build\SurgiTwin\SurgiTwin.exe`): **Succeeded**, `0` errors

---

## 9. Known Limitations

- **Research Prototype Only:** No clinical validation; not cleared for medical diagnosis or surgical planning.
- **Placeholder Lumen & Stones:** KiTS23 cases contain kidney/tumor/cyst masks only; urinary collecting systems (`centerlines.json`) and inserted stones (`stone_001`) are generic/synthetic placeholders.
- **Uncalibrated Physics:** Laser ablation, Voronoi fracture thresholds, Hagen-Poiseuille irrigation pressure/flow, fluid thermal rise, optical haze, and tissue bleeding models use uncalibrated placeholder constants (see [docs/reports/PHYSICS_MODELS.md](docs/reports/PHYSICS_MODELS.md) and [docs/reports/KNOWN_LIMITATIONS.md](docs/reports/KNOWN_LIMITATIONS.md)).
