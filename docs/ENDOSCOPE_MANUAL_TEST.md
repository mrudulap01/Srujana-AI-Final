# Endoscope Camera Manual Test Guide (`Sandbox` & `SurgicalEnvironment`)

This guide covers end-to-end manual verification of Module 5's `EndoscopeCameraRig` (auto-attach, orientation offsets & Gizmos, URP tip spot + point fill light, circular simulated optics/irrigation overlay, and missing-scope handling).

---

## 1. Test in `Sandbox.unity` (Full Endoscope + Scope + Anatomy)

1. Open `D:\Srujana AI final\unity\integrated` in Unity Editor (`6000.3.28f1`).
2. Open **`Assets/Scenes/Sandbox.unity`**.
3. Confirm **`TestAnatomy`** (`TestAnatomyBuilder`) and **`Scope`** (`ScopeController`) exist in the scene:
   - If not yet built in `Sandbox`: create empty objects `TestAnatomy` (add `TestAnatomyBuilder`, click **Inspector ⋮ -> Build Anatomy**) and `Scope` (add `ScopeController`, click **Inspector ⋮ -> Setup Scope**).
4. From the top menu bar, click **`SurgiTwin -> Add Endoscope View To Sandbox`**.
   - This idempotently adds `EndoscopeRig` (`EndoscopeCameraRig`), wires `Main Camera`, sets `320x320` bottom-right preview dimensions, and links `Scope.tip` if present (or leaves it empty for `0.5 s` runtime auto-attach).
5. Press **`Ctrl+S`** to save `Sandbox.unity`.
6. **Scene View Gizmo check (Edit or Play Mode):**
   - Select `EndoscopeRig` or look at the scope `Tip` in the Scene view.
   - Verify three color-coded axis lines are drawn at the Tip: **Red (`+X`)**, **Green (`+Y`)**, **Blue (`+Z` forward along the scope shaft)**, plus a small cyan sphere `0.0005 m` ahead along `+Z`.
7. Click **Play**:
   - **What you should see initially:**
     - Main Game View shows the external `TestAnatomy` view.
     - Bottom-right shows a **circular (`320x320`) endoscope view** illuminated from the inside by a warm-white spot light + subtle point fill light (`Anatomy` & `Stone` layers only — external scene lighting should remain clean).
     - A `"Simulated effect"` label is visible at the bottom of the circle, with a soft dark vignette around the bezel and subtle blue-green irrigation tint (`default = 0.1`, adjustable `0..0.3` in Inspector under `EndoscopeCameraRig -> Irrigation Tint Strength`).
8. **Advance / Withdraw (`W` / `S`) & Steer (`Arrow Up/Down`, `A`/`D` roll, `1/2/3` calyces in pelvis):**
   - Hold **`W`** to advance into the ureter toward the renal pelvis; hold **`S`** to withdraw.
   - **What it should look like:** The circular endoscope preview advances smoothly down the pink double-sided ureter lumen without wall clipping (`nearClip = 0.0005 m`) and illuminates ahead into the pelvis/stone (`range = 0.06 m`, `spotAngle = 100 deg`).
9. **Full-Screen Swap (`Tab`):**
   - Press **`Tab`**.
   - **What it should look like:** Main screen switches to a centered circular `1080x1080` masked endoscope view with soft dark vignette, blue-green tint, black side masks, and `"Simulated effect (G: toggle)"` at bottom-center; the external overview moves into the bottom-right `320x320` window (without endoscope vignette).
   - Press **`Tab`** again to return to external main view + bottom-right endoscope PiP.
10. **Effects Toggle (`G`):**
    - Press **`G`**.
    - **What it should look like:** Both in PiP and full-screen mode, the circular mask, dark vignette, irrigation tint, and `"Simulated effect"` label turn **OFF** cleanly showing the raw rectangular camera feed. Press **`G`** again to re-enable them.

---

## 2. Test in `SurgicalEnvironment.unity` (Absent Scope Graceful Fallback)

1. Open **`Assets/Scenes/SurgicalEnvironment.unity`** and enter **Play** mode (or launch from `MainMenu -> PatientSelection -> Load model`).
2. **What it should look like:**
   - Because `SurgicalEnvironment` has no `ScopeController` yet, `EndoscopeCameraRig` hides the circular preview panel, keeps its lights disabled, and displays a compact cyan status badge **`"Endoscope: no scope in scene"`** in the bottom-right corner with **zero Console errors**.

---

## 3. Three Most Likely Failure Symptoms & Fixes

| Symptom | Root Cause | Fix |
| :--- | :--- | :--- |
| **1. Inside of ureter/pelvis looks invisible or hollow when viewed closely / externally** | Material `_Cull` is set to `2` (`Front` only), or `TestAnatomyBuilder` ran at runtime outside the Editor creating a default URP Lit material with single-sided culling. | Confirm `Assets/Materials/Anatomy_Wall.mat` has **Render Face = Both** (`_Cull: 0`), reassign `Anatomy_Wall` in `TestAnatomyBuilder` (**Inspector ⋮ -> Build Anatomy**), or apply Member 4's runtime one-liner from `docs/M4_REQUEST_double_sided_walls.md`. |
| **2. Endoscope preview shows only black or solid pink even when `W` is pressed** | Either `ScopeController` is unbuilt (`Setup Scope` / `Build Anatomy` not run, or `Tip` has wrong axis), OR `TipSpotLight` / `TipFillLight` culling mask excludes `Anatomy` / `Stone` layers. | Check **Project Settings -> Tags and Layers** has Layers `Anatomy` (6) and `Stone` (7) and `TestAnatomy` children sit on those layers; check Scene Gizmos on `Tip` (blue `+Z` must point along lumen) and adjust `Local Euler Offset` (e.g. `(0, 180, 0)` if reversed) or increase `Spot Light Intensity` slightly in Inspector. |
| **3. Pressing `W`/`S`/`Tab`/`G` does nothing in Play Mode** | Game View window is unfocused, or `ScopeController` is in contact/missing `PathNetwork`, or legacy Input System only is active without `com.unity.inputsystem`. | Click inside the **Game** tab once to focus input; verify `Active Input Handling` is **Input System Package (New)** or **Both**; if blocked on a wall contact, press **`C`** to straighten or **`S`** to pull back slightly. |
