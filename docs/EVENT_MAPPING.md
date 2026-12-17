# Phase 7: Member 4 Event -> Member 1 Backend Event Mapping

Reference sources:
- Backend allowlist & metric computations: `team_m1/backend/app/metrics.py` (`EVENT_TYPES`, `compute_metrics`)
- Backend report assembly: `team_m1/backend/app/routers/reports.py` (`initial_stone_volume_mm3` read from `ModelPackage.metadata_json`)
- API contract & batch rules: `docs/UNITY_API_CHEATSHEET.md`
- Unity recorder implementation: `unity/integrated/Assets/Scripts/Surgical/SimulationSessionRecorder.cs`

## Accepted `EVENT_TYPES` (12 total in `metrics.py`)

`instrument_insertion`, `instrument_withdrawal`, `instrument_rotation`, `tip_articulation`, `collision`, `laser_activation`, `laser_deactivation`, `fragment_generation`, `basket_opening`, `basket_closing`, `fragment_capture`, `fragment_retrieval`.

Events with any other `event_type` are rejected with HTTP `422` by `team_m1/backend/app/schemas.py`.

## Mapping Table

| M4 Source Component & Event | Backend `event_type` | `instrument_id` | `position` (Unity world m) | `event_parameters` Keys & M4 Source Fields | Notes / Rate-Limiting |
|---|---|---|---|---|---|
| `ScopeController.WallContact(ScopeContact c)` | `collision` | `ureteroscope_01` | `c.point` | `collider_name` (`c.colliderName`), `path` (`c.pathName`), `depth_mm` (`c.depth * 1000`), `articulation_deg` (`c.articulation`) | Edge-triggered once per contact episode by `ScopeController`. |
| `ScopeController.Depth` delta (`>= 2 mm`) | `instrument_insertion` / `instrument_withdrawal` | `ureteroscope_01` | `State.tipPosition` | `depth_mm` (`Depth * 1000`), `delta_mm`, `path` (`ActivePathName`) | Polled in `Update()`, rate-limited to `>= 0.20 s` interval. Used by `metrics.py` for `instrument_path_length_mm`. |
| `ScopeController.Articulation` delta (`>= 2 deg`) | `tip_articulation` | `ureteroscope_01` | `State.tipPosition` | `articulation_deg` (`Articulation`), `path` (`ActivePathName`) | Polled in `Update()`, rate-limited to `<= 2 Hz` (`0.5 s`). |
| `ScopeController` tip rotation delta (`>= 5 deg`) | `instrument_rotation` | `ureteroscope_01` | `State.tipPosition` | `angle_delta_deg` (`Quaternion.Angle`), `path` (`ActivePathName`) | Polled in `Update()`, rate-limited to `<= 2 Hz` (`0.5 s`). |
| `LaserMachine.ActivationStarted(LaserActivationRecord r)` | `laser_activation` | `laser_01` | `r.fibrePosStart` | `configured_energy_j` (`r.energyPerPulseJ`), `frequency_hz` (`r.frequencyHz`), `pulse_duration_ms` (`r.pulseDurationUs / 1000`), `fibre_diameter_um` (`r.fibreDiameterUm`), `target_stone_id` (`r.firstTarget` or `TargetCollider.name`), `profile` (`r.profileName`) | `metrics.py` increments `laser_activation_count` and records start timestamp & fallback `active_cfg`. |
| `LaserMachine.ActivationEnded(LaserActivationRecord r)` | `laser_deactivation` | `laser_01` | `r.fibrePosEnd` | `pulse_count` (`r.pulseCount`), `delivered_energy_j` (`r.totalEnergyJ`), `energy_on_stone_j` (`r.energyOnStoneJ`), `energy_on_tissue_j` (`r.energyOnTissueJ`), `duration_s` (`r.Duration`), `first_target` (`r.firstTarget`) | `metrics.py` adds `laser_active_duration_s`, `laser_pulse_count`, and `laser_delivered_energy_j`. |
| `LaserMachine.PulsesDelivered(LaserPulseBatch b)` | *(aggregated into `laser_deactivation`)* | `—` | `—` | `—` | Not sent per-frame to avoid 60 Hz event flooding; totals come from `LaserActivationRecord` on `ActivationEnded`. |
| `FragmentManager.BodySplit(StoneBody parent, StoneBody[] children)` | `fragment_generation` (one per child) | `laser_01` | `child.transform.position` | `fragment_id` (`child.name`), `volume_mm3` (`child.VolumeMm3`), `parent_id` (`parent.name`), `root_stone_id` (`child.rootStoneId`), `fragment_count` (`1`) | `metrics.py` tracks live fragments by `fragment_id`, removes `parent_id` if it was a split fragment, and computes `fragment_count_generated` & `residual_fragment_volume_mm3`. |
| `FragmentManager.DustCreated(float volumeM3)` | *(none in `EVENT_TYPES`)* | `—` | `—` | `—` | `team_m1` `EVENT_TYPES` has no `dust_generation` type; dust volume is tracked locally in `FragmentManager.DustVolumeMm3` and shown on `SimulationInstrumentHud`. |
| `FragmentManager.BodyRetrieved(StoneBody b)` | *(handled via `BasketController.FragmentRetrieved`)* | `—` | `—` | `—` | Avoids double-counting `fragment_retrieval`. |
| `BasketController.ChannelSwapped(bool active)` | *(none in `EVENT_TYPES`)* | `—` | `—` | `—` | `team_m1` `EVENT_TYPES` has no channel-swap event type; tracked locally on `SimulationInstrumentHud`. |
| `BasketController.BasketOpened()` | `basket_opening` | `basket_01` | `Scope.tip.position` | `openness` (`basket.Openness`), `extension_mm` (`basket.Extension * 1000`) | Edge-triggered once when `Openness >= 0.5`. |
| `BasketController.BasketClosed()` | `basket_closing` | `basket_01` | `Scope.tip.position` | `openness` (`basket.Openness`), `held_count` (`basket.HeldCount`) | Edge-triggered once when `Openness <= 0.3`. |
| `BasketController.FragmentCaptured(StoneBody b)` | `fragment_capture` | `basket_01` | `b.transform.position` | `fragment_id` (`b.name`), `volume_mm3` (`b.VolumeMm3`), `size_mm` (`b.MaxExtentM * 1000`) | Fired when basket cage closes onto a stone/fragment. |
| `BasketController.FragmentReleased(StoneBody b)` | *(none in `EVENT_TYPES`)* | `—` | `—` | `—` | `team_m1` `EVENT_TYPES` has no `fragment_release` type. |
| `BasketController.FragmentRetrieved(string id, float volMm3)` | `fragment_retrieval` | `basket_01` | `Scope.tip.position` | `fragment_id` (`id`), `volume_mm3` (`volMm3`) | `metrics.py` increments `fragments_retrieved`, adds `retrieved_volume_mm3`, and discards `fragment_id` from live residual fragments. |

## Initial Stone Volume

`initial_stone_volume_mm3` is **not** passed inside an event; `team_m1/backend/app/routers/reports.py` reads the session's linked `ModelPackage.metadata_json` and sums `measurements.volume_mm3` for all structures with `type == "stone"`.

## Pending Member 1 (Local-Only Events)

Events below are emitted locally by `InstrumentKit` and logged only to the local JSON-lines session file (`SimulationSessionRecorder.HandleLocalOnlyTelemetry`) so they are **never** posted to Member 1's strict 12-type backend endpoint:

| M4 Source Component & Event | Local `event_type` | `instrument_id` | `event_parameters` Keys |
|---|---|---|---|
| `GuidewireController.AccessoryPlaced` | `guidewire_placement` | `guidewire` | `depth_cm` |
| `GuidewireController.AccessoryRemoved` | `guidewire_removal` | `guidewire` | `depth_cm` |
| `AccessSheathController.AccessoryPlaced` | `sheath_placement` | `access_sheath` | `depth_cm`, `inner_diameter_mm` |
| `AccessSheathController.AccessoryRemoved` | `sheath_removal` | `access_sheath` | *(none)* |
| `DJStentController.AccessoryPlaced` | `stent_placement` | `dj_stent` | `diameter_mm` |
| `IrrigationSystem.IrrigationChanged` | `irrigation_change` | `irrigation` | `pump_on`, `pressure_cmh2o` |
| `FluidSimulationManager.PressureWarningChanged` | `pressure_warning` | `fluid_model` | `pressure_mmhg`, `simulated` |
| `FluidSimulationManager.TemperatureWarningChanged` | `temperature_warning` | `fluid_model` | `temp_rise_k`, `simulated` |
| `TissueSystem.BleedStarted` | `bleeding_event` | `tissue_system` | `bleed_rate_mm3_s`, `total_bleed_mm3`, `irritation_score`, `simulated` |
| `TissueSystem` (threshold) | `tissue_stress_warning` | `tissue_system` | `irritation_score`, `simulated` |

Local fluid & tissue session summary metrics are written at session end to `fluid_metrics_<sessionId>.json` (`max_intrarenal_pressure_mmhg`, `time_above_pressure_threshold_s`, `max_fluid_temperature_rise_k`, `min_visibility`, `mean_flow_ml_min`, `bleeding_events`, `total_bleed_mm3`, `max_irritation`).

## Phase 5–8 Archive, Overflow & Validation Additions

- **`SessionRecorder` Local JSON (`F9` / FR-069 & FR-070 Replay):** Records timestamped scope tip trajectory (`MovementTracker` segmented moves), discrete M4 events, and local fluid metrics strictly to local JSON (`writeLocalOnly = true`), readable offline by `SessionReplayer`. Never posts duplicate events to Member 1's backend (`SimulationSessionRecorder` remains the single backend client).
- **`FragmentManager` Overflow Dust (`AddOverflowAsDust`):** When fragments exceed `FragmentManager.maxFragments` (default `150`), excess tiny child pieces are converted into dust (`DustCreated`) to keep local mass accounting exact within `0.01%`.
- **Uncalibrated Tagging (`ValidationStatus.json`):** All exported metrics and PDF/local outputs remain tagged `"uncalibrated"` / `"simulated, uncalibrated"` until human validation sign-off per `docs/VALIDATION_PLAN.md`.
