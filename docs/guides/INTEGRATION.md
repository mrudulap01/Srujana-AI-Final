# SurgiTwin Combined Workspace — Integration Architecture & Contracts

This document describes the combined SurgiTwin workspace structure, module responsibilities, model-loading modes, backend architecture, API contracts, coordinate conventions, and mandatory honesty disclaimers.

---

## 1. Workspace Folder Overview

| Folder | Role & Origin |
|---|---|
| `team_m1\` | **Member 1 baseline:** CT preprocessing (`surgitwin_ct`: DICOM → HU → RAS+ NIfTI + `ct_metadata.json`), FastAPI + SQLAlchemy backend (`backend/app/`), auth, audit log, metrics, PDF reports, and tests. |
| `team_m2\` | **Member 2 reconstruction:** AI segmentation & 3D reconstruction (`surgitwin_recon`: HU stone threshold baseline, VTK marching cubes, Trimesh optimisation, GLB export, `metadata.json` schema `schemas/model_package_metadata.schema.json`, Dice/IoU/surface metrics, and `patient_model_TEST`). |
| `team_auto\` | **Merged automatic glue:** One-command DICOM/NIfTI → TotalSegmentator → stones → GLB package runner (`run_auto.py`, `inject_stone.py`, `compare_truth.py`, `make_dicom_from_nifti.py`). |
| `kits_pipeline\` | **KiTS23 CT-to-3D Streamlit app & SQLite fallback backend:** Interactive Streamlit UI (`app.py`), pure-Python `core/` imaging/meshing/GLB package builder, and standalone SQLite/FastAPI fallback (`backend/`). |
| `model_packages\kits23_real\` | **Real-CT patient model package:** Derived from `KiTS23 case_00064` (`kidney_left.glb`, `kidney_right.glb`, `tumor.glb`, `cyst.glb`, `stone_001.glb` [synthetic], `metadata.json`). |
| `model_packages\m2_synthetic\` | **Synthetic test model package:** Copied from `team_m2/patient_model_TEST` (`kidney_left.glb`, `kidney_right.glb`, `stone_001..003.glb`, `metadata.json`, `README_TEST.txt`). Schema-valid v1.0 package. *(Note: `centerlines.json` was not present in the source folders.)* |
| `unity\member3\` | **Member 3 Unity project (`6000.3.28f1`):** Patient selection, camera orbit/pan/zoom, runtime GLB/package loader (`ModelLoader.cs`, `PatientModelPackageLoader.cs`, `glTFast 6.21.0`), structure selection & visibility toggles, synthetic banner. |
| `unity\member4\` | **Member 4 Unity project (`6000.3.28f1`, `member-4-/simulation` branch):** Endoscope simulation sandbox (`ScopeController.cs`, `ScopeKinematics.cs`, `ScopeShaftMesh.cs`, `InstrumentState.cs`, `CenterlinePath.cs`, `PathNetwork.cs`, procedural `TestAnatomyBuilder.cs`). |
| `docs\` | Consolidated Member 1 & Member 2 contract docs, `README_AUTOMATIC.md`, `INTEGRATION.md` (this file), and `SCHEMA_GAPS.md`. |
| `data\sample\` | Intentionally empty of CT binaries (contains `README.md` pointing to KiTS23 `case_00064` download sources and original local copy). |

---

## 2. Unity Model Loading Modes

| Mode | Package Loaded | Purpose & Capabilities |
|---|---|---|
| **Real-CT Anatomy Viewer Mode** | `model_packages\kits23_real\` | Loads real KiTS23 patient kidney/tumor/cyst meshes (plus synthetic test stone) for 3D inspection, visibility toggling, and structure selection. **No scope navigation** (no urinary lumen / ureter / pelvis / calyces meshes or centerlines). Also note `kits23_real\metadata.json` does not yet conform to `team_m2`'s schema (see `docs\SCHEMA_GAPS.md`). |
| **Scope Simulation Mode** | `model_packages\m2_synthetic\` *(target simulation package)* | Intended for ureteroscope navigation simulation when paired with lumen/centerline data (`centerlines.json`). **Current workspace gap:** `m2_synthetic` (`patient_model_TEST`) contains kidneys and 3 stones only (no `centerlines.json`; `ureter`, `renal_pelvis`, `calyx` are listed in `not_available`), and `unity\member4` currently builds procedural test anatomy and centerlines via `TestAnatomyBuilder.cs` rather than reading `centerlines.json` or loading GLBs (`com.unity.cloud.gltfast` is not yet in `unity\member4\Packages\manifest.json`). |

---

## 3. Backend Architecture (Baseline vs Fallback)

- **Team Baseline Backend (`team_m1\backend\app\`):**
  - FastAPI + SQLAlchemy (SQLite by default via `DATABASE_URL`, PostgreSQL-ready via `docker-compose.yml` and `psycopg`).
  - Supports pseudonymised patients, studies, DICOM zip uploads, async CT + 3D model processing jobs, Contract 3 model package validation/serving, Contract 4 session event ingestion (single or batch <= 1000), descriptive metrics, PDF reports (`reportlab`), audit logging, and role-based auth.
  - Run from `team_m1\`: `uvicorn backend.app.main:app --reload`
- **Fallback Backend (`kits_pipeline\backend\`):**
  - Lightweight standalone FastAPI + SQLite backend (`backend/main.py`) with `KiTS-00064` demo seeding and `fpdf2` PDF reports. Used only as a local fallback if `team_m1` is unavailable.
  - Run from `kits_pipeline\`: `uvicorn backend.main:app --host 127.0.0.1 --port 8000`

### Authentication Requirement (`team_m1`)

`team_m1` endpoints enforce role-based access control (`admin`, `doctor`, `service`):
- **Doctor / Service API Key mode:** Set `API_KEYS="svc-key:service,doc-key:doctor"` and pass header `X-API-Key: <key>`.
- **JWT User Login mode:** Set `REQUIRE_AUTH=1` (and bootstrap `ADMIN_USERNAME` / `ADMIN_PASSWORD`), log in at `POST /api/auth/login` to obtain an 8-hour Bearer JWT (`Authorization: Bearer <token>`), and create `doctor` or `service` accounts via `POST /api/auth/users`.
- **Dev bypass:** Only when both `API_KEYS` and `REQUIRE_AUTH` are unset (`DEV_MODE`), requests run as `dev` (`admin`). Never rely on `DEV_MODE` outside isolated local testing.

---

## 4. Simulation Event JSON Format (Contract 4: Member 4 → Member 1)

Submitted to `POST /api/sessions/{session_id}/events` (single event object or batch list up to 1000 events). Defined in `team_m1/backend/app/schemas.py` (`EventIn`) and `metrics.py`:

```json
{
  "session_id": "sess_001",
  "event_type": "collision",
  "timestamp": "2026-12-05T10:30:00Z",
  "instrument_id": "ureteroscope_01",
  "position": [0.055, 0.005, -0.030],
  "event_parameters": {
    "target_id": "calyx_lower",
    "contact_force_n": 0.12
  }
}
```

| Field | Type / Rules |
|---|---|
| `session_id` | `string \| null` (optional inside body when posted to `/api/sessions/{id}/events`) |
| `event_type` | Required `string`; must be one of: `instrument_insertion`, `instrument_withdrawal`, `instrument_rotation`, `tip_articulation`, `collision`, `laser_activation`, `laser_deactivation`, `fragment_generation`, `basket_opening`, `basket_closing`, `fragment_capture`, `fragment_retrieval` |
| `timestamp` | Required ISO-8601 `datetime` (normalized to UTC on ingest) |
| `instrument_id` | `string \| null` (max 64 chars) |
| `position` | `[x, y, z]` array of 3 finite floats in **Unity world metres**, or `null` |
| `event_parameters` | JSON object (`dict[str, Any]`, defaults to `{}`). Proposed keys include `configured_energy_j`, `frequency_hz`, `pulse_duration_ms`, `fibre_diameter_um`, `target_stone_id` (`laser_activation`); `pulse_count`, `delivered_energy_j` (`laser_deactivation`); `fragment_id`, `volume_mm3` (`fragment_generation`, `fragment_retrieval`). |

---

## 5. Coordinate Conventions

Three coordinate conventions appear across the workspace docs and must not be confused:

1. **Patient / NIfTI RAS+ (`team_m1` & `team_m2`, Contract 1 & 2):**
   - Right-handed, **mm**: `+X` = patient Right, `+Y` = Anterior, `+Z` = Superior.
   - `team_m2` GLB export writes right-handed glTF in **metres**: `(-x_R, z_S, y_A) * 0.001` (`+X` = patient Left, `+Y` = Superior/up, `+Z` = Anterior).
   - After **Unity `glTFast >= 4.0`** import (which inverts `X` for left-handed Unity): `(x_R, z_S, y_A) * 0.001` in **Unity metres** (`+X` = patient Right, `+Y` = Superior/up, `+Z` = Anterior). **Do not use glTFast < 4.0** (older versions invert `Z` instead, rotating the model 180° around Y).
2. **DICOM / SimpleITK LPS (`kits_pipeline`):**
   - Right-handed, **mm**: `+X` = patient Left, `+Y` = Posterior, `+Z` = Superior.
   - `kits_pipeline` (`core/package_builder.py`) exports `kits23_real` GLBs in right-handed glTF **metres** centered on the combined kidney centroid:
     `x_gltf = (Lx - cx)/1000`, `y_gltf = (Sz - cz)/1000`, `z_gltf = -(Py - cy)/1000` (`+X` = Left, `+Y` = Superior, `+Z` = Anterior).
   - After `glTFast >= 4.0` import (which inverts `X`), Unity receives `+X` = patient Right, `+Y` = Superior, `+Z` = Anterior (consistent with `team_m2`, except `kits23_real` is centroid-centered while `team_m2` uses NIfTI origin).
3. **Instantiation Rule in Unity:**
   - Instantiate all GLB structures of a package under one parent `GameObject` with identity local transform (`position = 0, rotation = 0, scale = 1`).
   - 1 Unity unit = 1 metre (`0.1` units ≈ `100 mm` kidney); set endoscope camera near-clip plane to `<= 0.0005 m`.

---

## 6. Mandatory Honesty Labels in the Application

The UI, reports, and documentation must clearly display the following non-clinical honesty notices wherever applicable:

1. **Dataset provenance:** *Public de-identified dataset for demonstration only* (e.g., KiTS23 `case_00064`; synthetic test packages are not patient scans).
2. **Stone provenance:** *Stone is SYNTHETIC* (`SYNTHETIC – inserted for simulation testing, not a patient finding` in `kits23_real`, or synthetic/threshold-derived in `m2_synthetic` — not a clinical patient stone diagnosis).
3. **Lumen / collecting system provenance:** *Lumen is generic supplementary anatomy* (`generic_supplement`, or procedural `TestAnatomyBuilder` geometry in `unity\member4`) — not patient-specific segmented ureter/pelvis/calyx geometry.
4. **Simulation & metrics status:** *Simulation is a prototype, not validated* — research prototype only; simulation physics, laser/fragmentation parameters, and descriptive session metrics are uncalibrated and must not be presented as clinical accuracy or surgical competence.
