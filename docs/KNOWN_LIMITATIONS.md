# SurgiTwin — System Requirements & Known Limitations

> **Mandatory Clinical Disclaimer:** SurgiTwin is an unvalidated **research & engineering prototype**. It is **NOT** approved or intended for clinical diagnosis, preoperative surgical planning, intraoperative guidance, laser parameter selection, or formal trainee competency grading.

---

## 1. System Hardware & Software Requirements

| Component | Minimum / Tested Baseline | Notes |
|---|---|---|
| **Operating System** | Windows 10 / 11 (64-bit) | Launchers (`START_ALL.bat`, `SEED_DEMO.bat`) and Win64 player build target Windows 64-bit. |
| **Unity Engine (Editor)** | Unity **6000.3.28f1** (`Unity 6` URP) | Required to edit scenes, run EditMode/PlayMode NUnit tests, or rebuild the standalone player. Standalone `Build\SurgiTwin\SurgiTwin.exe` runs without Unity Editor installed. |
| **Python Environments** | Python 3.10+ (`team_m1\.venv`, `kits_pipeline\.venv`) | Required dependencies include FastAPI, Uvicorn, SQLAlchemy, `PyJWT`, `reportlab` (PDF generation), Streamlit, SimpleITK/Nibabel/Trimesh/scikit-image (`kits_pipeline`). |
| **Display Resolution** | 1280x720 minimum; **1920x1080** recommended | Scene layout and IMGUI/uGUI overlap checks are verified at both `1920x1080` and `1280x720`. |
| **Hardware (CPU/GPU/RAM)** | x64 CPU, DirectX 11/12 GPU, 8+ GB RAM | Headless batchmode smoke/PlayMode tests require a live graphics device (`-nographics` cannot render `EndoscopeCameraRig` `RenderTexture`). |

---

## 2. Physics, Modeling & Anatomical Limitations (Module 4 & Upstream Pipeline)

1. **Uncalibrated Placeholder Parameters (`ValidationStatus.json = "uncalibrated"`)**
   - Every ablation rate (`ablationMm3PerJoule`), fracture threshold (`splitEnergyJ`, hardness curve), laser pulse profile limits (`Ho:YAG`, `Thulium`), accessory geometry, and hydraulic/thermal constant is a placeholder pending bench phantom validation (`docs/VALIDATION_PLAN.md`).
2. **Rigid Kinematic Scope & Non-Deformable Tissue (No SOFA)**
   - The flexible ureteroscope slides kinematically along piecewise spline `CenterlinePath` tracks (`trunk` + `branches[]`) with rigid `Physics.CheckSphere` collisions against layer `Anatomy` + `Stone`. Soft-tissue deformation, mucosal bleeding, perforation mechanics, peristalsis, and respiratory kidney motion are **not** simulated.
3. **Generic Collecting-System Placeholder Geometry**
   - Bundled/CT-generated studies (`STUDY-SYN-001`, `STUDY-K064`) use generic collecting-system centerlines and lumen wall tubes (`generic_supplement`), not patient-specific segmented ureter/pelvis/calyx surfaces. Stones in `STUDY-K064` are artificially inserted (`synthetic_inserted`).
4. **Access Sheath Collision Omission**
   - `AccessSheathController` assumes a distensible ureter and does **not** perform mechanical collision/dilation force computation against the ureteral wall (`LumenField`).
5. **Voxel Stone Model vs Smooth Visual Mesh**
   - Stone damage, Voronoi splitting, and convex colliders operate on discrete voxel grids (~28 voxels across longest axis by default), capped at `FragmentManager.maxFragments = 150` (excess tiny fragments convert to dust to preserve mass balance within `0.01%`).
   - With `StoneBody.smoothDisplay = true`, the rendered surface is a display-only Naive Surface Nets smooth mesh while physics collisions remain voxel-convex.
   - Local tissue entrapment / gravity settling is simplified (`effectiveGravity = 4.9 m/s^2` along `-Z`, high fluid damping `40`).
6. **Lumped Hydraulic, Thermal & Visibility Models**
   - `IrrigationModel`, `ThermalModel`, and `VisibilityModel` (`docs/PHYSICS_MODELS.md`) are zero-dimensional/single-compartment ODEs:
     - Concentric rigid laminar Poiseuille resistances with a ureteral coaptation cap (`unsheathedMaxGapM`) when no access sheath is active.
     - Single 5 mL well-mixed thermal cavity volume ignoring localized micro-boiling near the fibre tip or tissue conduction.
     - Exponential fluid turbidity attenuation from `DustCreated` minus outflow clearance (endoscope camera `Visibility` scalar exposed cleanly without altering real optical refraction/scattering).
7. **Backend Event Schema & Local-Only Telemetry**
   - Member 1's backend (`team_m1/backend/app/metrics.py`) accepts only 12 `EVENT_TYPES`. Accessory events (`guidewire_*`, `sheath_*`, `stent_placement`, `irrigation_change`) and fluid warnings (`pressure_warning`, `temperature_warning`) are stored locally only (`SessionRecorder` JSON / local JSON-lines / `fluid_metrics_<sessionId>.json`) and are **not** scored in backend PDF reports.
8. **Stress Timing Measurement Scope**
   - Phase 6 stress timings (`0.728 ms` avg, `0.998 ms` p95 across 150 frames with 120 active fragments) were measured in Unity batchmode (script + PhysX CPU cost) and must **not** be generalized as full GPU 60 FPS rendering performance.
9. **Validation Gate Scope**
   - Phase 7 synthetic parameter recovery tests (`<= 5.80%` error) verify internal mathematical consistency of the solver/fitter on synthetic noisy runs generated by the simulator itself; they do **not** establish bench or clinical validity.
