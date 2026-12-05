# End-to-End Scope Navigation Test in `SurgicalEnvironment`

This guide walks through placing Member 4's `ScopeController` onto package `centerlines.json` anatomy inside `SurgicalEnvironment.unity`, navigating to a stone, viewing the endoscope feed, and recording Contract 4 session events into a PDF report.

---

## 1. One-Time Scene Wiring (Unity Editor)

1. Open `D:\Srujana AI final\unity\integrated` in Unity Editor (`6000.3.28f1`).
2. Open **`Assets/Scenes/SurgicalEnvironment.unity`**.
3. From the top menu bar, click **`SurgiTwin -> Add Scope Anatomy To Surgical Scene`**.
   - This idempotently adds `PackageScopeAnatomy` (wired to `PatientModelPackageLoader`, `SimulationSessionRecorder`, `EndoscopeCameraRig`, and `Assets/Materials/Anatomy_Wall.mat`), ensures `EndoscopeCameraRig`, and creates `GenericPlaceholderBanner` (`"GENERIC PLACEHOLDER lumen - not from the CT"`) plus the bottom `ScopeControlsHint` strip.
4. Click **`SurgiTwin -> Polish UI`** (if not run since your last layout update).
5. Press **`Ctrl+S`** to save `SurgicalEnvironment.unity`.
6. Open **`Assets/Scenes/MainMenu.unity`**, verify **`SurgiTwin -> Register Scenes`** has been run once (so `MainMenu`, `PatientSelection`, `SurgicalEnvironment`, `Sandbox` are all registered).

---

## 2. Start Backend & Choose a Navigable Package (`m2_synthetic` or `kits23_real_nav_v2`)

1. Start Member 1's backend on `http://127.0.0.1:8000` (with `$env:API_KEYS="svc-key:service,doc-key:doctor"`).
2. Either:
   - **Option A (Published via Console or `STUDY-SYN-001`):** Publish `model_packages\kits23_real_nav_v2` (under a fresh Study ID via SurgiTwin Console) or seed `m2_synthetic` into the backend, then press **Play** in `MainMenu`, click **Start**, pick that study in **PatientSelection**, and click **Load model and open surgical view**.
   - **Option B (Offline StreamingAssets quick test):** Select `PatientModelPackageLoader` in `SurgicalEnvironment`, ensure `m2_synthetic` (or `kits23_real_nav_v2`) is copied under `Assets/StreamingAssets/TestModels/<folder>`, set `Package Folder` to that folder and `Load On Start = true`, then press **Play** in `SurgicalEnvironment`.
   - *(Note: If you load a package WITHOUT `centerlines.json`, such as `kits23_real`, `PackageScopeAnatomy` does nothing and `EndoscopeCameraRig` displays `"Endoscope: no scope in scene"` cleanly.)*

---

## 3. Navigation, Stone Finding, & Session Report Verification

1. **Check Console sanity logs immediately after load:**
   - Verify one line each for:
     - Number of paths (`4`: `1` trunk + `3` calyx branches)
     - Minimum lumen radius (e.g. `1.63 mm` for `m2_synthetic`, `1.61–1.62 mm` for `kits23_real_nav_v2`)
     - Scope diameter (`2.80 mm`) vs minimum radius (`[WARN: clearance < 0.3 mm]`, `~0.21–0.23 mm` radial clearance)
     - Whether `pelvis_hub` lies inside the target kidney renderer bounds (`True`)
     - Number of stones with colliders on layer `Stone`
     - Right-kidney hub Unity position (`+0.0454 m` on `m2_synthetic`; `-0.1251 m` raw / `+0.0626 m` centered relative to `model_centroid_m` on `kits23_real_nav_v2`)
   - Verify the cyan banner **`"GENERIC PLACEHOLDER lumen - not from the CT"`** appears cleanly below the disclaimer banner without overlapping any button.
2. **Navigate the ureter (`W` / `S`):**
   - Hold **`W`** to advance the scope from the distal ureter entry (farthest from the kidney) upward into the `7 mm` hollow renal pelvis hub sphere.
   - Check the bottom-right **`320x320` circular endoscope view** illuminating the double-sided pink lumen walls ahead (`W`/`S` also emits `instrument_insertion` / `instrument_withdrawal` events in `SessionHud`!).
3. **Inspect full-screen endoscope (`Tab`) & toggle simulated effects (`G`):**
   - Press **`Tab`** to swap the `1080x1080` circular endoscope view to full screen (press **`Tab`** again to return).
   - Press **`G`** to toggle the circular mask, dark vignette, and blue-green irrigation tint off/on (`"Simulated effect"` label).
4. **Enter calyx branches & find the stone (`1` / `2` / `3`):**
   - When the tip reaches the pelvis hub (depth matches junction depth; if needed press **`0`** or check HUD depth), press **`1`** (Upper), **`2`** (Middle), or **`3`** (Lower) to steer into each calyx.
   - Advance carefully with **`W`** (use **`Left Shift`** for fine movement, **`Arrow Up/Down`** to bend, **`A/D`** to roll, **`C`** to straighten) until you see and gently touch the yellow stone (`stone_001` / `stone_003` in `m2_synthetic` right middle/lower calyx, or `stone_001` in `kits23_real_nav_v2` left middle calyx).
   - Touching a stone or lumen wall fires a `collision` event (logged in Console and counted in **Events** on the top-right `SessionStatusChip`).
5. **End Session & Generate PDF Report:**
   - Click **`End session and generate report`** in the top-right `SessionHudPanel`.
   - Wait for events (`instrument_insertion`, `instrument_withdrawal`, `instrument_rotation`, `tip_articulation`, `collision`) to flush and the PDF report to open/save in `Application.persistentDataPath/reports/`.

---

## 4. Top 5 Failure Symptoms & Fixes

| # | Symptom | Cause | Fix |
| :--- | :--- | :--- | :--- |
| **1** | **"Endoscope: no scope in scene" stays visible after models load** | The loaded package does not contain `centerlines.json` (e.g., `kits23_real` instead of `m2_synthetic` or `kits23_real_nav_v2`), or `SurgiTwin -> Add Scope Anatomy To Surgical Scene` was not saved in `SurgicalEnvironment.unity`. | Verify `centerlines.json` exists next to `metadata.json`, run **`SurgiTwin -> Add Scope Anatomy To Surgical Scene`**, and save with **`Ctrl+S`**. |
| **2** | **Scope immediately stops / reports constant collision near start or pelvis** | Layer `"Anatomy"` or `"Stone"` is missing in `Project Settings -> Tags and Layers`, OR a collider was placed on Layer `0`/solid kidney meshes with matching mask, OR `TestAnatomy` walls had internal crossing triangles. | Confirm Layers `6 = Anatomy` and `7 = Stone` exist in `TagManager.asset`, verify solid `LOADED_kidney_*` objects stay on Layer `Default` (not `Anatomy`), and never attach colliders directly to `kidney_*` on Layer `Anatomy`. |
| **3** | **Calyx keys `1` / `2` / `3` say "Move the tip into the pelvis first"** | The scope tip has not reached the ureteropelvic `pelvis_hub` depth (`Network.JunctionDepth`), or branch switching was pressed while still halfway up the ureter. | Hold **`W`** until the tip enters the open `7 mm` `RenalPelvisHub` sphere near the top of `trunk`, then press **`1`**, **`2`**, or **`3`**. |
| **4** | **Centerlines appear mirrored on the opposite kidney from the GLBs** | Either X-inversion `(-x, y, z)` was applied twice (e.g., `ModelOrientationConfig` rotated/scaled `PatientRoot` or `GlbToUnity` was bypassed/duplicated), or `glTFast < 4.0` is installed. | Verify `com.unity.cloud.gltfast` is `>= 4.0` (`6.21.0`), keep `PatientRoot` and `PackageNavigableScope` at identity `(0,0,0)` / `(1,1,1)`, and verify `GlbToUnity (-x, y, z)` runs once. |
| **5** | **Report shows `0` events or `422 Unprocessable Entity` from backend** | `SimulationSessionRecorder` was in `OFFLINE` mode (`BackendClient` unreachable or no study selected in `SessionContext`), OR an event used an unrecognized `event_type`. | Start Member 1's backend (`127.0.0.1:8000`, `API_KEYS="svc-key:service,doc-key:doctor"`), enter from `PatientSelection` (not directly into `SurgicalEnvironment` with empty `SessionContext`), and check Console for `Hooked ScopeController`. |
