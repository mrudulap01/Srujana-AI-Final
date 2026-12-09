# SurgiTwin Operator User Manual (End-to-End Guide)

> **Research Prototype Notice:** All simulated anatomy, centerlines, stone ablation/fragmentation physics, fluid pressures/temperatures, and session reports are **simulated, uncalibrated** research outputs. Do not use for clinical decisions.

---

## 1. System Flow Overview (How to Use SurgiTwin)

SurgiTwin connects two Python local services (**Backend API** on port `8000` and **SurgiTwin Web Console** on port `8501`) to the **Unity 6 RIRS Simulator**:

```text
[1. Start Services]  -->  [2. Load / Seed Patient Study]  -->  [3. Open Unity Simulator]
  (START_ALL.bat)           (SEED_DEMO.bat OR Web Console         (Unity Editor Play OR
                             CT/KiTS23 -> 3D Package Publish)      Build\SurgiTwin\SurgiTwin.exe)
                                                                          |
                                                                          v
[5. View Metrics & PDF Report]  <--  [4. Perform Simulated RIRS & End Session]
  (Auto-opened REPORT-*.pdf or        (Navigate, Guidewire/Sheath, Laser Dust/Fragment,
   Console Session Lookup)             Basket Capture & Extract, Stent, F9 Local Replay Save)
```

---

## 2. Step-by-Step Usage Workflow

### Step 1 — Launch the Backend & Web Console
1. Open Windows Explorer or a terminal in `D:\Srujana-AI-Final`.
2. Run **`START_ALL.bat`**. Two terminal windows will open:
   - **Backend (`http://127.0.0.1:8000`)** — FastAPI server with authentication (`REQUIRE_AUTH=1`, keys `svc-key` / `doc-key`) and SQLite storage.
   - **Console (`http://localhost:8501`)** — Streamlit web UI (`kits_pipeline/app.py`).
3. Wait until the backend window displays `Uvicorn running on http://127.0.0.1:8000`.

### Step 2 — Provide a Patient / Study Package
Choose **either** pre-built demo studies (Option A) or your own KiTS23/CT segmentation (Option B):

- **Option A — Quick Demo Seed:**
  Run **`SEED_DEMO.bat`** once. It uploads three bundled studies (`STUDY-SYN-001` synthetic phantom, `STUDY-K064` KiTS23 sample, `STUDY-TS-EXAMPLE` TotalSegmentator case) through the backend API.
- **Option B — Custom CT / KiTS23 Upload (Web Console `http://localhost:8501`):**
  1. Click **Load sample case (KiTS23)** or upload your `.nii` / `.nii.gz` CT volume (for KiTS23 datasets, upload the imaging / segmentation volume per the console UI prompt; unzip `.zip` archives first if compressed).
  2. Adjust smoothing/decimation sliders if needed and click **Generate 3D Model**.
  3. Open the **Simulator Link** tab, confirm **Backend Base URL** = `http://127.0.0.1:8000`, and click **Build package and publish** (the console assigns a Study ID and Model ID).

### Step 3 — Launch the Unity Simulator
You can run **either** the standalone Windows executable or the Unity Editor:
- **Standalone Player:** Run `D:\Srujana-AI-Final\Build\SurgiTwin\SurgiTwin.exe`.
- **Unity Editor:** Open `D:\Srujana-AI-Final\unity\integrated` in **Unity `6000.3.28f1`**, open `Assets/Scenes/MainMenu.unity`, and press **Play**.

Inside Unity:
1. On **MainMenu**, click **Start**.
2. On **PatientSelection**, click **Refresh** and verify the status badge shows `BACKEND: ONLINE` (offline fallback mock study `ST-TEST-SYN` works even without the backend).
3. Select a study (e.g., `STUDY-SYN-001` or `STUDY-K064` or your newly published KiTS study) and click **Load model and open surgical view**.

### Step 4 — Perform the Simulated RIRS Procedure
Recommended clinical-like workflow order:
1. **Inspection & Irrigation (`I`, `[` / `]`):** Press **`I`** to turn irrigation ON; adjust pump pressure (`[` down, `]` up). Watch the simulated intrarenal pressure and temperature status in the control panel (`SimulationControlPanel`) and bottom HUD (`SimulationInstrumentHud`).
2. **Optional Safety Guidewire (`K` + `W`/`S`):** Press **`K`** to enter Guidewire Mode, advance with **`W`** toward the renal pelvis hub, then press **`K`** again to return control to the ureteroscope.
3. **Optional Ureteral Access Sheath (`H`):** Press **`H`** to deploy the access sheath, which lowers simulated outflow resistance and increases `BasketController.maxExtractableSizeM` above the unsheathed 3 mm limit.
4. **Navigate Scope (`W`/`S`, `A`/`D`, `Up`/`Down`, `0`–`3`):** Advance up the ureter (`W`), enter Upper/Middle/Lower calyx when at the pelvis hub (`1`/`2`/`3`, or `0` for trunk), steer with tip deflection (`Up`/`Down`), shaft roll (`A`/`D`), and straighten (`C`). Hold **`Left Shift`** for fine micro-positioning; press **`Tab`** to swap between external 3D camera and circular endoscopic camera view.
5. **Laser Fragmentation (`L`, `E`/`Q`, `F` or Left Mouse):**
   - Adjust pulse energy / frequency / fibre size on the **Laser & Simulation Control Panel** UI if desired.
   - Extend the laser fibre (`E`), arm laser (`L` -> `READY`), aim tip near the stone (`<= 2 mm`), and hold **`F`** (or Left Mouse) to ablate/fragment. Hold **`L`** / toggle back to `STANDBY` before switching tools.
6. **Basket Capture & Extraction (`B`, `E`/`Q`, `R`, `F`, `S`):**
   - Press **`B`** to swap working channel from laser fibre to wire basket.
   - Extend basket (`E`), hold **`R`** to open cage around a fragment (`<= maxExtractableSizeM`), hold **`F`** to close and grip the fragment, then hold **`S`** to withdraw the scope back to depth `<= 1 cm` (`0.01 m`) to extract it. Oversized fragments gripped in the cage raise `ScopeController.minDepth` and trigger an oversized-fragment prompt until released (`R`) or further fragmented.
7. **Optional DJ Stent (`J`) & Local Save (`F9`):** After finishing, press **`J`** to place a DJ stent along the trunk path, and press **`F9`** at any time to save a complete local JSON archive (trajectory + all local/telemetry events + fluid summary) compatible with `SessionReplayer`.

### Step 5 — End Session & View Report
1. Click **End session and generate report** on the top-right HUD.
2. Unity uploads any queued backend events, triggers PDF report generation (`REPORT-*.pdf`), and opens/saves the file locally.
3. Alternatively, open `http://localhost:8501` -> **Simulator Link**, enter the Session ID, and download/view metrics.

---

## 3. Complete Keyboard & Mouse Reference

*(Matches auto-generated `docs/CONTROLS.md`)*

| Key / Input | Mode / Context | Action | Notes |
|---|---|---|---|
| `W` | Scope / Guidewire | Advance scope (or advance wire in Guidewire Mode) | Hold `Left Shift` for fine control |
| `S` | Scope / Guidewire | Withdraw scope (or withdraw wire; depth `<= 1 cm` extracts gripped pieces) | Holds retrieval trigger |
| `A` / `D` | Scope Navigation | Roll scope shaft Left (`-`) / Right (`+`) | Rotates tip orientation |
| `Up Arrow` / `Down Arrow` | Scope Navigation | Deflect scope tip Up / Down (bending section `2.5 cm`) | Clamped to `maxArticulation` |
| `C` | Scope Navigation | Smoothly straighten tip bend to `0 deg` | — |
| `Space` | Scope Navigation | Emergency stop scope advance/withdrawal motion | — |
| `Left Shift` | Modifier (All Modes) | Fine speed control (`0.2x` scope, `0.25x` laser/basket/guidewire) | Hold while pressing motion keys |
| `0` / `1` / `2` / `3` | Path Selection | `0`: Main Trunk, `1`: Upper Calyx, `2`: Middle Calyx, `3`: Lower Calyx | Active only inside pelvis junction zone |
| `L` | Laser Mode | Arm / Disarm laser (`READY` / `STANDBY`) | Safety toggle |
| `B` | Channel Swap | Swap single working channel between Laser Fibre and Wire Basket | Disarms active firing automatically |
| `E` | Working Channel (Shared) | Extend laser fibre (Laser Mode) **or** extend basket (Basket Mode) | Depends on current tool (`B`) |
| `Q` | Working Channel (Shared) | Retract laser fibre (Laser Mode) **or** retract basket (Basket Mode) | Depends on current tool (`B`) |
| `F` or `Left Mouse` | Working Channel (Shared) | Hold to fire laser (Laser Mode, `READY`) **or** hold to close & grip basket (Basket Mode) | `Left Mouse` ignores clicks over UI |
| `R` | Basket Mode | Hold to open retrieval basket wire cage | Releases oversized pieces |
| `K` | Accessories | Toggle Guidewire Mode (`W`/`S` moves wire without moving scope) | Avoids `G` (effects toggle) |
| `H` | Accessories | Place / remove Ureteral Access Sheath | Expands basket extraction cap & outflow |
| `J` | Accessories | Place / remove Double-J Stent | Trunk path |
| `I` | Irrigation | Toggle Irrigation Pump ON / OFF | Feeds `FluidSimulationManager` |
| `[` / `]` | Irrigation | Step irrigation pressure Down / Up (`-10` / `+10 cmH2O`) | Bounded to safe placeholder range |
| `Tab` | Camera & Display | Swap Main Viewport and Endoscope PIP View | Circular endoscopic mask + lighting |
| `G` | Camera & Display | Toggle simulated vignette / irrigation tint overlay | Purely visual effect |
| `F9` | Recording | Save local session JSON archive (for `SessionReplayer`) | Written locally (`persistentDataPath`) |
| `Left Mouse Drag` / `Scroll` | External Camera | Orbit & zoom external 3D kidney/ureter view | `OrbitCameraController` |

---

## 4. Troubleshooting Quick Checks
- **Patients list empty / `BACKEND: OFFLINE`:** Ensure `START_ALL.bat` started both windows cleanly and run `SEED_DEMO.bat` once `Uvicorn running` appears. Use offline mock study `ST-TEST-SYN` if testing Unity standalone without Python.
- **Laser won't fire (`BlockReason`):** Ensure `L` (`READY`) is ON, channel is set to Laser (`B`), and `E` has not hit a wall blocker. Aim within `2 mm` of `Stone` or `Fragment`.
- **Basket won't retrieve piece (`> maxExtractableSizeM`):** Oversized fragments (> `3 mm` unsheathed) can be gripped inside the calyx but lock `Scope.minDepth` until either released (`R`) and further lasered, or extracted using an Access Sheath (`H`).
- **Missing `reportlab` / PDF error:** Run `team_m1\.venv\Scripts\python.exe -m pytest` or confirm `START_BACKEND.bat` uses `team_m1\.venv`.
