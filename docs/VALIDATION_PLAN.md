# SurgiTwin Module 4 Calibration & Validation Plan

> **Current Status:** `uncalibrated` (`Assets/Scripts/Simulation/Validation/ValidationStatus.json`).  
> **Disclaimer:** Zero bench phantom or clinical validation measurements have been performed yet. Every physical parameter in `FragmentationSettings`, `LaserSettings`, `AccessorySettings`, and `FluidSettings` remains a **simulated, uncalibrated placeholder**. Only an authorized human reviewer may update `ValidationStatus.json` after completing and signing off on all protocols below.

---

## 1. Objectives & Scope (SRS Sections 6.6 & 13.4)
- Calibrate and validate Member 4's stone ablation (`ablationMm3PerJoule`) and fracture (`splitEnergyJ`) sub-models against reproducible bench phantom data.
- Verify physical accuracy of simulated instrument dimensions, laser optical output, and hydraulic/thermal behaviour before removing any `"simulated, uncalibrated"` labels.
- Record structured qualitative and usability review from board-certified urologists.

---

## 2. Bench Phantom Ablation & Fragmentation Experiments
### 2.1 Stone Phantoms
- Standardized cylindrical/spherical BegoStone / gypsum-plaster phantoms spanning representative hardness tiers:
  - Soft (`uric_synthetic`, target ~450 HU equivalent)
  - Medium (`cod_synthetic` / BegoStone 5:2 water-to-powder, ~850–1000 HU equivalent)
  - Hard (`com_synthetic` / BegoStone 15:3, ~1300+ HU equivalent)
- Pre-experiment characterization per phantom:
  - Dry mass $m_0$ (`initial_mass_mg`) via analytical balance ($\pm 0.1\ \text{mg}$)
  - Pre-soak saturated density $\rho$ (`density_kg_m3`) via Archimedes displacement / caliper volume (`initial_volume_mm3`)

### 2.2 Experimental Setup & Protocol
- Submerged phantom holder in normal saline bath ($37^\circ\text{C}$ nominal) with fixed continuous irrigation flow.
- Clinical Ho:YAG and TFL fibres (`200 um`, `273 um`, `365 um`) freshly cleaved before each series, mounted orthogonally at contact ($\le 0.5\ \text{mm}$) against the phantom surface.
- Laser parameter matrix (`pulse_energy_j` $\times$ `frequency_hz` $\times$ `pulse_duration_us`) delivered to a measured total `energy_delivered_j`.
- High-speed camera or synchronized observer timer records `time_to_first_fragmentation_s` (first clean separation into $\ge 2$ macroscopic fragments).
- Post-lasering collection, oven drying to constant weight, sieve separation ($\ge 1\ \text{mm}$ vs `< 1 mm` dust/ablated fraction), and gravimetric `mass_loss_mg`.

### 2.3 Repeatability Runs
- Minimum `repeat_id = R1..R5` independent phantoms per (`stone_type` $\times$ `laser_profile` $\times$ laser setting) cell.
- Report mean, standard deviation, and coefficient of variation (`CV%`) per cell prior to fitting.

---

## 3. Hardware Bench Checks
### 3.1 Laser Power-Meter Verification
- Measure true distal fibre-tip output (`W` and `mJ/pulse`) with a calibrated thermopile optical power meter before and after each phantom run.
- Log transmission loss vs console display and abort/re-cleave whenever distal transmission drops $> 15\%$ [PLACEHOLDER threshold].

### 3.2 Instrument & Accessory Dimension Checks
- Verify physical vs `AccessorySettings` / `ScopeShaftMesh` / `BasketController` nominal dimensions using calibrated digital micrometers / optical comparator:
  - Flexible ureteroscope shaft OD (`2.8 mm` nominal placeholder) & working channel ID (`1.2 mm`)
  - Laser fibre OD (`200 / 273 / 365 um`) & basket sheath OD (`0.63 mm`)
  - Ureteral access sheath ID/OD (`3.6 mm` ID placeholder) & nitinol basket cage max opening diameter (`11 mm`) & max extractable stone gauge

---

## 4. CSV Data Schema (`ExperimentCsvLoader.cs`)
Required header columns (case-insensitive; `#` comment lines permitted):

| Column | Units / Type | Required | Description |
|---|---|---|---|
| `stone_type` | string | Yes | Phantom material / clinical stone class (`com_synthetic`, `uric_synthetic`, etc.) |
| `mean_hu` | HU | Optional | Measured CT Hounsfield Units (falls back to `stone_type` lookup if omitted) |
| `density_kg_m3` | kg/m³ | Optional | Bulk density used to convert between mg and mm³ (default `2000`) |
| `initial_mass_mg` | mg | One of mass/vol | Dry mass before laser exposure |
| `initial_volume_mm3` | mm³ | One of mass/vol | Geometric volume before laser exposure |
| `laser_profile` | string | Optional | `Ho:YAG` or `Thulium` |
| `pulse_energy_j` | J | Optional | Single pulse energy (`J`, default `0.8`) |
| `frequency_hz` | Hz | Optional | Pulse repetition rate (`Hz`, default `10`) |
| `pulse_duration_us` | µs | Optional | Pulse width (`µs`, default `300`) |
| `energy_delivered_j` | J | Yes | Total optical energy delivered at fibre tip |
| `mass_loss_mg` | mg | One of mass/vol | Gravimetric ablated/lost stone mass |
| `volume_loss_mm3` | mm³ | One of mass/vol | Equivalent ablated stone volume |
| `time_to_first_fragmentation_s` | s | Optional | Elapsed firing seconds until first macroscopic split (`""` or `NA` if unsplit) |
| `repeat_id` | string | Yes (rec.) | Repeat identifier (`R1`, `R2`, ...) |

---

## 5. Automated Fitting & Reporting Pipeline
1. Place measured CSV in bench archive (outside versioned code or in a designated validation dataset directory).
2. Run `Fitter.Fit(records, baseSettings)` via `ProtocolRunner` to fit:
   - `ablationMm3PerJoule` (mm³/J at `referenceHu`)
   - `splitEnergyJ` (J at `splitReferenceVolumeMm3` and `referenceHu`)
3. Export CSV and JSON summary via `ValidationReportWriter` containing fitted parameters, RMSE, and bias.

---

## 6. Acceptance Criteria [PLACEHOLDERS — Require Human Sign-Off]
> All acceptance bounds below are **unvalidated engineering placeholders** pending clinical/engineering team approval:
- Ablation `volume_loss_rmse_mm3`: `[PLACEHOLDER <= 15% of mean observed volume loss]`
- Ablation `volume_loss_bias_mm3`: `[PLACEHOLDER |bias| <= 5% of mean observed volume loss]`
- Fracture `time_to_frag_rmse_s`: `[PLACEHOLDER <= 20% of mean observed time]`
- Repeatability CV across bench runs (`R1..R5`): `[PLACEHOLDER <= 15%]`
- Synthetic parameter recovery self-test (`Phase7ValidationTests`): fitted `ablationMm3PerJoule` and `splitEnergyJ` within `10%` of planted synthetic parameters (automated CI gate).

---

## 7. Urologist Expert Review Form (SRS Sections 6.6 & 13.4)

| Item | Assessment Dimension | Rating (1 = Poor .. 5 = Excellent) | Reviewer Notes |
|---|---|---|---|
| 1 | Anatomy / collecting system orientation & navigation realism | `[ ] 1  [ ] 2  [ ] 3  [ ] 4  [ ] 5` | |
| 2 | Scope deflection kinematics & branch switching fidelity | `[ ] 1  [ ] 2  [ ] 3  [ ] 4  [ ] 5` | |
| 3 | Endoscopic camera optics, lighting & fluid dust visibility cues | `[ ] 1  [ ] 2  [ ] 3  [ ] 4  [ ] 5` | |
| 4 | Stone ablation, fragmentation progression & fragment settling behaviour | `[ ] 1  [ ] 2  [ ] 3  [ ] 4  [ ] 5` | |
| 5 | Basket opening/closing, fragment capture & sheath extraction limits | `[ ] 1  [ ] 2  [ ] 3  [ ] 4  [ ] 5` | |
| 6 | Guidewire, ureteral access sheath & DJ stent workflow realism | `[ ] 1  [ ] 2  [ ] 3  [ ] 4  [ ] 5` | |
| 7 | Irrigation pressure / fluid temperature warning utility & clarity | `[ ] 1  [ ] 2  [ ] 3  [ ] 4  [ ] 5` | |

**Overall Educational Utility / Face Validity Score:** `___ / 5`  
**Reviewer Name & Credentials:** `____________________________`  
**Date & Signature:** `____________________________`  
**Engineering Release Gate Sign-Off (authorizes updating `ValidationStatus.json`):** `____________________________`
