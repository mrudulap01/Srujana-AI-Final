# SurgiTwin — Integrated RIRS Simulation & CT-to-3D Pipeline

> **Disclaimer:** Research prototype — **NOT for clinical diagnosis, treatment, or surgical planning.** Bundled sample scans (`KiTS23 case_00064`) and synthetic models/centerlines are strictly for research and simulation testing.

SurgiTwin connects CT kidney segmentation, contract-compliant glTF 2.0 3D package generation, collecting-system centerlines, a FastAPI backend, and a Unity URP endoscopic surgical simulator.

---

## Repository Structure

| Directory | Component |
| :--- | :--- |
| `team_m1/` | FastAPI backend (`/api/patients`, `/api/studies`, `/api/models`, `/api/sessions`, `/api/events`, PDF reports) & baseline CT utilities. |
| `kits_pipeline/` | **SurgiTwin Console** (Streamlit web console + `core.package_builder` converting NIfTI/DICOM + masks into GLB packages + generic placeholder centerlines, linked to `team_m1`). |
| `team_m2/` | Reconstruction pipeline (`surgitwin_recon`) generating synthetic/generic collecting-system centerlines & GLB packages. |
| `team_auto/` | Automated CT -> 3D package runner glue connecting `team_m1` and `team_m2`. |
| `unity/integrated/` | Integrated **Unity 6 (`6000.3.28f1` URP)** simulator (`MainMenu`, `PatientSelection`, `SurgicalEnvironment`, `Sandbox`) with `BackendClient`, `PatientModelPackageLoader`, `PackageScopeAnatomy`, `EndoscopeCameraRig`, and `SimulationSessionRecorder`. |
| `unity/member3/`, `unity/member4/` | Module 3 & Module 4 source Unity workspaces retained for reference. |
| `model_packages/` | Verified sample output packages (`m2_synthetic`, `kits23_real`, `kits23_real_nav`, `kits23_real_nav_v2`, etc.). |
| `docs/` | Cross-module interface contracts (`01`–`04`, `UNITY_API_CHEATSHEET.md`, `INTEGRATION.md`, manual test checklists). |

---

## Quickstart (Windows PowerShell)

One-time virtual environment setup is documented in [SETUP.md](SETUP.md).

### Launch Backend + SurgiTwin Console + Unity in One Command

```powershell
Start-Process cmd -WorkingDirectory 'D:\Srujana AI final\team_m1' -ArgumentList '/k', 'set DATABASE_URL=sqlite:///./surgitwin.db&& set STORAGE_ROOT=./data/studies&& set API_KEYS=svc-key:service,doc-key:doctor&& .venv\Scripts\uvicorn.exe backend.app.main:app --reload --host 127.0.0.1 --port 8000'; Start-Process cmd -WorkingDirectory 'D:\Srujana AI final\kits_pipeline' -ArgumentList '/k', '.venv\Scripts\streamlit.exe run app.py'; if (-not (Get-Process Unity -ErrorAction SilentlyContinue)) { Start-Process 'D:\UnityEditors\6000.3.28f1\Editor\Unity.exe' -ArgumentList '-projectPath', '"D:\Srujana AI final\unity\integrated"' }
```

- **Backend API & Docs:** `http://127.0.0.1:8000/docs`
- **SurgiTwin Console:** `http://localhost:8501`
- **Unity Simulator:** Open `unity/integrated` in Unity `6000.3.28f1` and press **Play** from `Assets/Scenes/MainMenu.unity`.

---

## Verification & Testing

- **FastAPI Backend (`team_m1`):**
  ```powershell
  cd team_m1
  .\.venv\Scripts\pytest.exe -v
  ```
- **SurgiTwin Console & Package Builder (`kits_pipeline`):**
  ```powershell
  cd kits_pipeline
  .\.venv\Scripts\pytest.exe -v
  ```
- **Centerlines -> Unity Coordinate & Clearance Check:**
  ```powershell
  .\kits_pipeline\.venv\Scripts\python.exe unity\integrated\Tests\verify_centerlines_unity.py
  ```
- **Unity Manual Test Checklists:** See [docs/ENDOSCOPE_MANUAL_TEST.md](docs/ENDOSCOPE_MANUAL_TEST.md) and [docs/SCOPE_IN_SURGICAL_SCENE_TEST.md](docs/SCOPE_IN_SURGICAL_SCENE_TEST.md).
