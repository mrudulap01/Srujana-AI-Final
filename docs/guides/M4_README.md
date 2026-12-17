# Module 4 (`SurgiTwin.Simulation`) Developer API & Events Guide

> **Disclaimer:** Every constant, laser range, fragmentation rate, accessory dimension, and hydraulic/thermal/visibility threshold in `SurgiTwin.Simulation` is an **UNCALIBRATED research placeholder** (`ValidationStatus.json = "uncalibrated"`). All reports and telemetry derived from this module must remain labeled **simulated, uncalibrated**.

---

## 1. Assembly & Layer Contract
- **Assembly Definition:** `Assets/Scripts/Simulation/SurgiTwin.Simulation.asmdef` (`autoReferenced: true`, references `Unity.InputSystem`, precompiled `Newtonsoft.Json.dll`).
- **Member 3 Integration Adapters:** Live outside `SurgiTwin.Simulation` under `Assets/Scripts/Surgical/` (`PackageScopeAnatomy`, `SimulationControlPanel`, `SimulationInstrumentHud`, `SimulationSessionRecorder`, `EndoscopeCameraRig`, `SurgiTwinSmokeDriver`).
- **Physics Layers (`ProjectSettings/TagManager.asset`):**
  - `3`: `Scope`
  - `5`: `UI`
  - `6`: `Anatomy` (blocks scope & laser)
  - `7`: `Stone` (blocks scope & laser)
  - `8`: `Fragment` (does **not** block scope; pushed aside by `FragmentPusher`, ablated by laser, gripped by basket)
- **Coordinate & Unit Conventions:** Units are SI (`metres`, `degrees`, `joules`, `seconds`). Member 2 anatomy coordinate frame is `+X` patient right, `+Y` superior, `+Z` anterior (`Unity (-x, y, z)` conversion applied once when reading raw GLB/centerline coordinates).

---

## 2. Core Components, Public APIs & Events

### 2.1 Anatomy & Lumen Boundaries (`SurgiTwin.Simulation.Anatomy`)
- **`PatientModelLoader` (`implements ILumenBounds`)**:
  - Builds navigable collecting-system lumen walls (`LumenBuilder`, `LumenField`), `PathNetwork` (`trunk` + `branches[]`), and voxelized `StoneBody` stones from Member 2 package assets (`metadata.json`, `centerlines.json`, stone `.glb` meshes via `GlbMeshReader`).
  - `IsInsideLumen(Vector3 worldPoint)` and `LumenGuard.Current`: keep mobile fragments confined inside the lumen mesh.
  - `Clear()`: destroys generated children and tracks/destroys all owned `UnityEngine.Object` meshes/materials.

### 2.2 Ureteroscope Navigation (`SurgiTwin.Simulation.Instruments`)
- **`ScopeController` (`implements IInstrumentStateProvider`)**:
  - Properties: `State` (`InstrumentState`: tip pose, depth, articulation), `Depth`, `Articulation`, `RollDeg`, `ActivePathName`, `ActiveBranch`, `ContactCount`, `LastContact`, `minDepth`, `tip`, `shaft`, `path`, `network`.
  - Methods: `Setup()`
  - Events:
    - `event Action<ScopeContact> WallContact` — emitted once on entering wall/stone contact (points to `c.point`, `c.colliderName`, `c.pathName`, `c.depth`, `c.articulation`).
- **`ScopeShaftMesh`**:
  - Dynamically constructs the straight + bending cylindrical mesh (`visibleLength`, `radius`, `BendRings`) and cleanly disposes runtime mesh + fallback `ownMaterial` in `OnDestroy()`.

### 2.3 Laser & Fragmentation (`SurgiTwin.Simulation.Laser` & `.Fragmentation`)
- **`LaserMachine`**:
  - Methods: `SelectProfile(int)`, `SetEnergy(float)`, `SetFrequency(float)`, `SetPulseDurationUs(float)`, `SetFibreDiameterUm(float)`, `SetReady(bool)`, `SetFibreExtension(float)`, `Setup()`.
  - Properties: `IsReady`, `IsFiring`, `fibreInChannel`, `FibreVisibleLength`, `FibreTipPosition`, `FibreDirection`, `TotalPulses`, `TotalEnergyJ`, `EnergyOnStoneJ`, `ActivationLog`.
  - Events: `ActivationStarted(LaserActivationRecord)`, `ActivationEnded(LaserActivationRecord)`, `PulsesDelivered(LaserPulseBatch)`.
- **`LaserStoneBridge`**: routes `PulsesDelivered` to `StoneBody.FindNearest(...) -> ReceivePulses(...)`.
- **`FragmentManager`** (`Instance` / `Existing` singleton):
  - Fields: `settings` (`FragmentationSettings`), `maxFragments` (`150`), `maxMeshRebuildsPerFrame` (`4`), `showHud`.
  - Properties: `InitialVolumeMm3`, `DustVolumeMm3`, `RetrievedVolumeMm3`, `ResidualVolumeMm3`, `FragmentCount`, `Bodies`.
  - Methods: `TryConsumeRebuildSlot()`, `AddDust(float)`, `AddOverflowAsDust(float volumeM3, int droppedCount)`, `NotifyRetrieved(StoneBody)`.
  - Events: `BodySplit(StoneBody parent, StoneBody[] children)`, `BodyRetrieved(StoneBody)`, `DustCreated(float volumeM3)`, `Changed()`.
- **`StoneBody`**:
  - Fields/Properties: `smoothDisplay` (`true` by default: display uses Naive Surface Nets smooth mesh from `VoxelGrid.BuildSmoothMesh`, collider keeps blocky convex mesh), `Status` (`InSitu`, `Captured`, `Retrieved`), `MaxExtentM` (rotation-independent bounds extent), `VolumeMm3`, `VoxelCount`.
  - Methods: `ReceivePulses(int pulses, float pulseEnergyJ, Vector3 tipWorld)`, `Capture()`, `Release()`, `MarkRetrieved()`, `InitFragment(...)`.
- **`FragmentPusher`** (`[RequireComponent(typeof(ScopeController))]`):
  - `public bool pushingEnabled = true;` — zero-allocation `Physics.ComputePenetration` pusher displacing loose `Fragment` rigidbodies out of the scope tip, extended laser fibre, and extended basket sheath without blocking `ScopeController`.

### 2.4 Retrieval Basket (`SurgiTwin.Simulation.Basket`)
- **`BasketController`**:
  - Properties/Fields: `IsBasketActive`, `Extension`, `Openness`, `OpenLimit`, `HeldCount`, `InsideCount`, `RetrievedCount`, `RetrievedVolumeMm3`, `maxExtractableSizeM` (`0.003f` default, expanded when access sheath is placed), `forgivingCapture` (`true`), `debugLog` (`false`).
  - Methods: `TrySwap()`, `DebugSpawnTestFragmentInCage()` (ContextMenu helper in Play mode).
  - Events: `ChannelSwapped(bool)`, `BasketOpened()`, `BasketClosed()`, `FragmentCaptured(StoneBody)`, `FragmentReleased(StoneBody)`, `FragmentRetrieved(string id, float volMm3)`.

### 2.5 Additional RIRS Accessories (`SurgiTwin.Simulation.Accessories`)
- **`InstrumentKit`**: auto-wires `GuidewireController`, `AccessSheathController`, `DJStentController`, and `IrrigationSystem` on the scope; forwards unified `AccessoryPlaced(string id)`, `AccessoryRemoved(string id)`, and `LocalTelemetryEmitted(LocalTelemetryEvent)`.
- **`GuidewireController`**: `ToggleMode()`, `SetMode(bool)`, `Place()`, `Remove()`, `SetDepth(float)`. Non-blocking wire along active path.
- **`AccessSheathController`**: `Toggle()`, `Place()`, `Remove()`. Adjusts `BasketController.maxExtractableSizeM` to `sheathInnerDiameterM - sheathExtractionMarginM`. Optional flag `requireGuidewireForSheath = false`.
- **`DJStentController`**: `Toggle()`, `Place()`, `Remove()`. Optional flag `requireScopeWithdrawnForStent = false`.
- **`IrrigationSystem`**: `TogglePump()`, `SetPumpOn(bool)`, `StepPressure(int)`, `SetPressureCmH2O(float)`. Consumed by `FluidSimulationManager`.

### 2.6 Lumped Fluid, Thermal & Visibility Models (`SurgiTwin.Simulation.Fluid`)
- **`FluidSimulationManager`** (`FluidSettings`, `IrrigationModel`, `ThermalModel`, `VisibilityModel`):
  - Exposes: `IntrarenalPressureMmHg`, `SteadyStatePressureMmHg`, `InflowMlMin`, `OutflowMlMin`, `FluidTemperatureRiseK`, `Visibility` (`0..1`), `PressureWarningActive`, `TemperatureWarningActive`, summary peak/integral metrics, and `BuildSessionResultsDictionary()`.
  - Events: `PressureWarningChanged(bool active, float pressureMmHg)`, `TemperatureWarningChanged(bool active, float tempRiseK)`.

### 2.7 Recording, Replay & Calibration (`SurgiTwin.Simulation.Events`, `.Replay`, `.Validation`)
- **`MovementTracker`**: path segmentation & jitter filtering (`minDeltaM = 0.0005 m`).
- **`SessionRecorder`**: `writeLocalOnly = true` (never calls `BackendClient`), records sampled tip trajectory + discrete M4 events + fluid summary to local JSON (`F9` or `Save(path)`).
- **`SessionReplayer`**: read-only JSON trajectory playback using collider-free `GhostScopeReplay` at `0.25x`–`4.0x` with `Play()`, `Pause()`, `Resume()`, `Seek(time)`, `Step(dt)`, and live-session interlock (`IsLiveSessionActive`).
- **`ValidationStatus` / `ExperimentCsvLoader` / `ProtocolRunner` / `Fitter` / `ValidationReportWriter`**: bench calibration CSV ingestion, PlayMode synthetic protocol verification, coarse-to-fine grid search fitting (`ablationMm3PerJoule`, `splitEnergyJ`), and human-controlled `ValidationStatus.json` release gate (`"uncalibrated"`).

---

## 3. Guidelines for Members 1 & 3
1. **Single Backend Poster:** Only `SimulationSessionRecorder` posts to Member 1's backend (`team_m1/backend`), restricted strictly to the 12 `EVENT_TYPES` in `team_m1/backend/app/metrics.py` (`docs/EVENT_MAPPING.md`).
2. **Local-Only Telemetry:** Accessories (`guidewire_placement`, `sheath_placement`, `stent_placement`, `irrigation_change`) and fluid warnings (`pressure_warning`, `temperature_warning`) are written solely to the local JSON-lines / `SessionRecorder` JSON / `fluid_metrics_<sessionId>.json` outputs until Member 1 extends `EVENT_TYPES`.
3. **API Stability:** Keep `ValidationStatus` display badges visible in UI and reports until clinical/bench validation is signed off.
