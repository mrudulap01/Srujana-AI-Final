# SurgiTwin Simulator Keyboard & Mouse Controls

> **Auto-generated:** Created by `SurgiTwin.EditorTools.SurgiTwinControlsDocGenerator.GenerateControlsDoc` via reflection from real `Key` / `Key[]` component fields in `SurgiTwin.Simulation` and `Assembly-CSharp`, ensuring bindings cannot drift from code. Validated against `InputKeyConflictTests`.

## 1. Component Key Bindings (Reflected from Code)

| Key | Mode / Context | Component & Field | Action | Sharing Status |
|---|---|---|---|---|
| `H` | Accessories | `AccessSheathController.toggleKey` | Place or remove ureteral access sheath (enlarges max extractable size & outflow annulus) | Unique |
| `J` | Accessories | `DJStentController.toggleKey` | Place or remove Double-J ureteral stent along main trunk | Unique |
| `K` | Accessories | `GuidewireController.toggleKey` | Toggle Guidewire control mode (places guidewire on first activation) | Unique (moved from `G` to `K` in Phase 3 to avoid `EndoscopeCameraRig` conflict) |
| `F` | Basket Mode (!fibreInChannel) | `BasketController.closeKey` | Hold to close basket wires & grip fragments inside cage | Intentionally shared with `LaserMachine.fireKey` (single working channel) |
| `E` | Basket Mode (!fibreInChannel) | `BasketController.extendKey` | Extend retrieval basket sheath & cage | Intentionally shared with `LaserMachine.extendKey` (single working channel) |
| `R` | Basket Mode (!fibreInChannel) | `BasketController.openKey` | Hold to open wire basket cage | Unique |
| `Q` | Basket Mode (!fibreInChannel) | `BasketController.retractKey` | Retract retrieval basket into working channel | Intentionally shared with `LaserMachine.retractKey` (single working channel) |
| `G` | Camera & Display | `EndoscopeCameraRig.toggleEffectsKey` | Toggle simulated endoscope vignette & irrigation tint overlay | Unique |
| `B` | Channel Swap | `BasketController.swapKey` | Swap working channel instrument between laser fibre and retrieval basket | Unique |
| `LeftBracket` | Irrigation | `IrrigationSystem.pressureDownKey` | Decrease irrigation pump pressure by 1 step (-10 cmH2O) | Unique |
| `RightBracket` | Irrigation | `IrrigationSystem.pressureUpKey` | Increase irrigation pump pressure by 1 step (+10 cmH2O) | Unique |
| `I` | Irrigation | `IrrigationSystem.toggleKey` | Toggle irrigation fluid pump ON / OFF | Unique |
| `L` | Laser Mode | `LaserMachine.readyKey` | Toggle laser armed state (`READY` / `STANDBY`) | Unique |
| `E` | Laser Mode (fibreInChannel) | `LaserMachine.extendKey` | Extend laser fibre out of working channel | Intentionally shared with `BasketController.extendKey` (single working channel) |
| `F` | Laser Mode (fibreInChannel) | `LaserMachine.fireKey` | Hold to deliver laser pulses while `READY` | Intentionally shared with `BasketController.closeKey` (single working channel) |
| `Q` | Laser Mode (fibreInChannel) | `LaserMachine.retractKey` | Retract laser fibre into working channel | Intentionally shared with `BasketController.retractKey` (single working channel) |
| `LeftShift` | Modifier (All Modes) | `ScopeController.fineKey` | Fine control multiplier (0.2x scope, 0.25x laser/basket/guidewire) | Modifier |
| `Digit1` | Path Selection | `ScopeController.branchKeys[0]` | Enter Upper calyx branch (when tip is near pelvis junction) | Unique |
| `Digit2` | Path Selection | `ScopeController.branchKeys[1]` | Enter Middle calyx branch (when tip is near pelvis junction) | Unique |
| `Digit3` | Path Selection | `ScopeController.branchKeys[2]` | Enter Lower calyx branch (when tip is near pelvis junction) | Unique |
| `Digit0` | Path Selection | `ScopeController.trunkKey` | Switch active path to main ureteric trunk (when tip is near pelvis junction) | Unique |
| `F9` | Recording / Replay | `SessionRecorder.saveKey` | Save local simulated JSON session archive to `persistentDataPath` | Unique |
| `W` | Scope / Guidewire | `ScopeController.advanceKey` | Advance ureteroscope (or advance guidewire when Guidewire Mode `K` is active) | Shared with Guidewire Mode while `GuidewireController.IsModeActive` |
| `S` | Scope / Guidewire | `ScopeController.retractKey` | Withdraw ureteroscope (or withdraw guidewire; pulling basket to depth <= 1 cm retrieves held fragments) | Shared with Guidewire Mode while `GuidewireController.IsModeActive` |
| `DownArrow` | Scope Navigation | `ScopeController.bendDownKey` | Deflect distal tip downward (-) | Unique |
| `UpArrow` | Scope Navigation | `ScopeController.bendUpKey` | Deflect distal tip upward (+) | Unique |
| `A` | Scope Navigation | `ScopeController.rollLeftKey` | Roll scope shaft counter-clockwise (-) | Unique |
| `D` | Scope Navigation | `ScopeController.rollRightKey` | Roll scope shaft clockwise (+) | Unique |
| `Space` | Scope Navigation | `ScopeController.stopKey` | Emergency stop advancing/withdrawal speed to 0 | Unique |
| `C` | Scope Navigation | `ScopeController.straightenKey` | Straighten bending section smoothly toward 0 deg | Unique |

## 2. Direct Input System Bindings (Non-Field)

| Input | Mode / Context | Component | Action |
|---|---|---|---|
| `Tab` | Camera & Display | `EndoscopeCameraRig` | Swap main 3D viewport and circular distal endoscope PIP view |
| `Left Mouse` | Laser Mode (not over UI) | `LaserMachine` | Hold to fire laser pulses while `IsReady && fibreInChannel` |
| `Left Mouse Drag` / `Scroll` | External View | `OrbitCameraController` | Orbit / zoom external kidney & ureter 3D camera |

## 3. Intentionally Shared Keys (Mutually Exclusive Modes)

- **`E` / `Q` / `F`** are shared between **Laser Mode** (`LaserMachine`, when `fibreInChannel == true`) and **Basket Mode** (`BasketController`, when `IsBasketActive == true`) because the flexible ureteroscope has a single working channel (`B` swaps active tool).
- **`W` / `S`** are shared between **Scope Navigation** (default) and **Guidewire Mode** (only while `GuidewireController.IsModeActive == true`, toggled by `K`). While `IsModeActive` is enabled, `ScopeController.inputEnabled` is temporarily suppressed so advancing the wire does not push the scope.
- **`LaserTestDriver.fireKey` (`Key.T`)** is a standalone debug-driver component excluded from conflict scanning during automated production checks (`showDebugHud` test helper only).
