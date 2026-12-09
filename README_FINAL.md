# SurgiTwin — Integrated RIRS Simulation & CT-to-3D Pipeline

> **Disclaimer:** Research prototype — **NOT for clinical diagnosis, treatment, or surgical planning.** All bundled sample scans (`KiTS23 case_00064`), synthetic packages (`ST-TEST-SYN`), collecting-system centerlines, laser/fragmentation physics, and descriptive metrics are strictly unvalidated research prototypes.

---

## 1. Repository & Folder Map

| Path | Role |
|---|---|
| `team_m1/` | FastAPI + SQLAlchemy backend (`backend/app/`) & DICOM-to-RAS+ NIfTI preprocessing (`surgitwin_ct/`). |
| `team_m2/` | 3D reconstruction (`surgitwin_recon/`) generating contract-compliant GLB packages & collecting-system centerlines. |
| `team_auto/` | Automated CT -> 3D package runner glue (`run_auto.py`, `surgitwin_auto/`). |
| `kits_pipeline/` | **SurgiTwin Console** (Streamlit UI `app.py`, pure-Python `core/` meshing & package builder, `core/backend_link.py`). |
| `model_packages/` | Verified Contract-3 GLB + metadata packages (`m2_synthetic`, `kits23_real`, `kits23_real_nav_v2`, `m2_real_ai_one_case`). |
| `unity/integrated/` | Integrated **Unity 6 (`6000.3.28f1` URP)** simulator (`MainMenu`, `PatientSelection`, `SurgicalEnvironment`, `Sandbox`). |
| `docs/` | Interface contracts (`01`–`04`), `UNITY_API_CHEATSHEET.md`, `INTEGRATION_MANIFEST.csv`, `LOADER_DECISION.md`, `EVENT_MAPPING.md`, `GIT_PUSH_CHECKLIST.md`, and `logs/`. |
| `_archive/` | Pre-merge backup and superseded duplicate folders/files (never deleted). |
| `START_BACKEND.bat`, `START_CONSOLE.bat`, `START_ALL.bat`, `SEED_DEMO.bat` | One-click Windows batch launchers using the project `.venv`s. |

---

## 2. 6-Step End-to-End Demo Flow

1. **Start Backend & Console:** Double-click or run `START_ALL.bat` (starts `team_m1` FastAPI on `http://127.0.0.1:8000` with `REQUIRE_AUTH=1`, `API_KEYS=svc-key:service,doc-key:doctor`, and `kits_pipeline` Streamlit on `http://localhost:8501`).
2. **Seed Demo Studies:** Once the backend window reports `Uvicorn running`, run `SEED_DEMO.bat` to register and upload `STUDY-SYN-001` (`ST-TEST-SYN`), `STUDY-K064` (`ST-K064`), and `STUDY-TS-EXAMPLE` (`ST-REAL-001`).
3. **Publish from SurgiTwin Console (optional):** Open `http://localhost:8501`, click **Load sample case (KiTS23)** (or upload a `.nii`/`.nii.gz` or DICOM series), click **Generate 3D Model**, then go to the **Simulator Link** tab and click **Build package and publish**.
4. **Open Unity Patient List:** Open `D:\Srujana-AI-Final\unity\integrated` in Unity `6000.3.28f1` (or run `Build\SurgiTwin\SurgiTwin.exe` if built), press **Play** from `Assets/Scenes/MainMenu.unity`, click **Start**, and press **Refresh** on `PatientSelection` to see `BACKEND: ONLINE`.
5. **Simulate RIRS:** Select `STUDY-SYN-001` or `STUDY-K064` and click **Load model and open surgical view**. Use the endoscope, laser, and basket controls inside the lumen, then click **End session and generate report** on the top-right HUD.
6. **Review PDF Report:** Unity automatically saves and opens `REPORT-*.pdf`, and you can also fetch any session report by Session ID from the **Simulator Link** tab in the SurgiTwin Console (`http://localhost:8501`).

---

## 3. Simulator Controls

| Keys | Action |
|---|---|
| `W` / `S` | Advance / withdraw ureteroscope |
| `A` / `D` | Roll scope shaft |
| `Up` / `Down` Arrows | Bend scope tip |
| `C` | Straighten scope tip |
| `Left Shift` | Fine-control speed multiplier |
| `Space` | Emergency stop scope motion |
| `0` / `1` / `2` / `3` | Switch path (main trunk / Upper / Middle / Lower calyx when tip is in pelvis) |
| `L` | Toggle laser `READY` / `STANDBY` |
| `E` / `Q` | Extend / retract working-channel instrument (laser fibre or basket) |
| `F` (or Left Mouse) | Fire laser (when laser active) / close & grip basket (when basket active) |
| `B` | Swap working channel between laser fibre and retrieval basket |
| `R` | Open retrieval basket cage |
| `Tab` | Swap main viewport / circular endoscope PIP view |
| `G` | Toggle simulated endoscope irrigation/vignette overlay |

---

## 4. Mandatory Honesty Labels & Known Limitations

- **Research Prototype Only:** Not validated for clinical diagnosis, treatment, or surgical planning.
- **Dataset Provenance:** `KiTS23 case_00064` is a public de-identified dataset for demonstration only; `ST-TEST-SYN` is synthetic test data.
- **Generic Placeholder Lumen:** In `STUDY-SYN-001` and `STUDY-K064`, collecting-system centerlines (`centerlines.json`) and lumen walls are **generic placeholders** (`generic_supplement`), not patient-specific segmented ureter/pelvis/calyx geometry.
- **Synthetic Stones:** `stone_001` in `STUDY-K064` is artificially inserted (`synthetic_inserted`); `STUDY-SYN-001` stones are synthetic.
- **Uncalibrated Physics & Metrics:** Laser tissue/stone ablation, Voronoi stone fragmentation, basket capture/extraction limits, and session metrics (`metrics.py`) are uncalibrated simulation prototypes and do not measure clinical surgical competence.
