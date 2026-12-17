# SurgiTwin Phase 4 Physics Models (Lumped, Uncalibrated)

> **Disclaimer:** Every model, formula constant, compliance, volume, and warning threshold in `Assets/Scripts/Simulation/Fluid/` is a **simulated, UNCALIBRATED placeholder** for research prototyping only. None of these models are calibrated against bench phantoms or clinical patients, and they must not be used for surgical planning or safety decisions.

---

## 1. Lumped Hydraulic / Irrigation Model (`IrrigationModel.cs`)

### 1.1 Units & Conversions
- Pressure: $\text{cmH}_2\text{O}$ (pump control), $\text{mmHg}$ (output), $\text{Pa}$ (internal SI):
  - $1\ \text{cmH}_2\text{O} = 0.7356\ \text{mmHg}$
  - $1\ \text{cmH}_2\text{O} = 98.0665\ \text{Pa}$
  - $1\ \text{mmHg} = 98.0665 / 0.7356 \approx 133.315\ \text{Pa}$
- Flow: $\text{m}^3/\text{s}$ (internal SI) and $\text{mL}/\text{min}$ (output):
  - $1\ \text{m}^3/\text{s} = 6 \times 10^7\ \text{mL}/\text{min}$
- Default fluid properties (`FluidSettings`):
  - Dynamic viscosity $\mu = 0.00069\ \text{Pa}\cdot\text{s}$ ($0.69\ \text{mPa}\cdot\text{s}$, warm saline/water placeholder)
  - Density $\rho = 1000\ \text{kg}/\text{m}^3$

### 1.2 Hydraulic Resistances
- **Circular pipe** ($r_i = 0$):
  $$R_{\text{pipe}} = \frac{8 \mu L}{\pi r^4}$$
- **Concentric annulus** ($0 < r_i < r_o$):
  $$R_{\text{annulus}} = \frac{8 \mu L}{\pi \left[ (r_o^4 - r_i^4) - \frac{(r_o^2 - r_i^2)^2}{\ln(r_o / r_i)} \right]}$$
- **Inflow resistance ($R_{\text{in}}$):**
  Working channel (`workingChannelRadiusM = 0.6 mm`, `workingChannelLengthM = 0.65 m`) with concentric inner rod equal to:
  - Laser fibre radius (`fibreDiameterUm / 2`) when `fibreInChannel == true`
  - Basket sheath radius (`sheathDiameter / 2`) when `IsBasketActive == true`
  - $0$ (circular pipe) when working channel is empty
- **Outflow resistance ($R_{\text{out}}$):**
  Annulus around scope outer radius (`scopeOuterRadiusM = 1.4 mm`):
  - **Access Sheath placed:** $r_o = \text{sheathInnerDiameterM} / 2$ ($1.8\ \text{mm}$), length `sheathedOutflowLengthM = 0.20 m`.
  - **No Access Sheath:** reads ureter radius from `PatientModelLoader.Lumen.tubeRad[0]` (fallback `defaultUreterRadiusM = 2.0 mm`), capped at `scopeOuterRadiusM + unsheathedMaxGapM` ($1.62\ \text{mm}$) to approximate soft-tissue ureteral wall coaptation along `ureterLengthM = 0.25 m`.
  - **DJ Stent placed:** adds a parallel low-resistance outflow branch ($R_{\text{stent}} = 1.5 \times 10^8\ \text{Pa}\cdot\text{s}/\text{m}^3$):
    $$\frac{1}{R_{\text{out,eff}}} = \frac{1}{R_{\text{out}}} + \frac{1}{R_{\text{stent}}}$$

### 1.3 Network Flow & First-Order Compliance ODE
- Steady state:
  $$Q_{\text{ss}} = \frac{\max(0, P_{\text{pump}} - P_{\text{atm}})}{R_{\text{in}} + R_{\text{out,eff}}}, \qquad P_{\text{ir,ss}} = P_{\text{atm}} + Q_{\text{ss}} R_{\text{out,eff}}$$
- First-order compliance dynamics (integrated analytically over `FixedUpdate` step $\Delta t$):
  $$C \frac{d P_{\text{ir}}}{dt} = Q_{\text{in}} - Q_{\text{out}} = \frac{P_{\text{pump}} - P_{\text{ir}}}{R_{\text{in}}} - \frac{P_{\text{ir}} - P_{\text{atm}}}{R_{\text{out,eff}}}$$
  $$P_{\text{ir}}(t + \Delta t) = P_{\text{ir,ss}} + \left(P_{\text{ir}}(t) - P_{\text{ir,ss}}\right) e^{-\Delta t / \tau}, \qquad \tau = \frac{C}{R_{\text{in}}^{-1} + R_{\text{out,eff}}^{-1}}$$

### 1.4 Assumptions & Limitations
- Rigid concentric laminar Poiseuille resistances; ignores entrance effects, peristalsis, pulsatile gravity-bag swings, mucosal leakage, and kidney pelvic viscoelastic hysteresis.
- Coaptation cap `unsheathedMaxGapM` is an uncalibrated placeholder representing soft ureteral collapse around the scope when no sheath props it open.

---

## 2. Lumped Thermal Model (`ThermalModel.cs`)

- Volumetric heat capacity: $\rho c = 1000 \times 4180 = 4.18 \times 10^6\ \text{J}/(\text{m}^3\cdot\text{K})$.
- Absorbed laser power: $P_{\text{abs}} = P_{\text{laser,avg}} \cdot f_{\text{abs}}$ (`laserAbsorbedFraction = 0.70`).
- Steady-state local temperature rise above baseline irrigant:
  $$\Delta T_{\text{ss}} = \frac{P_{\text{abs}}}{\rho c \, \max(Q_{\text{out}}, Q_{\text{min}})}$$
- First-order well-mixed cavity ODE over local fluid volume $V = 5 \times 10^{-6}\ \text{m}^3$ ($5\ \text{mL}$), time constant $\tau_T = V / \max(Q_{\text{out}}, Q_{\text{min}})$:
  $$\Delta T(t + \Delta t) = \Delta T_{\text{ss}} + \left(\Delta T(t) - \Delta T_{\text{ss}}\right) e^{-\Delta t / \tau_T}$$

### Limitations
- Single lumped well-mixed volume $V$; ignores localized hot-spots immediately adjacent to the laser fibre tip, conductive cooling through stone/parenchyma, and metabolic perfusion.

---

## 3. Lumped Dust Visibility Model (`VisibilityModel.cs`)

- Dust generation impulses arrive from `FragmentManager.DustCreated(volumeM3)`.
- Lumped concentration $C$ (dust volume fraction inside mixing volume $V$):
  $$\frac{dC}{dt} = \frac{\dot{V}_{\text{dust}}}{V} - \frac{Q_{\text{out}}}{V} C$$
- Optical visibility scalar in $(0, 1]$:
  $$\text{Visibility} = \exp(-k C)$$

### Limitations
- Uniform mixing over $V$; ignores directional irrigation jet clearing directly in front of the lens and gravitational settling of dust particles.

---

## 4. Warnings & Local Session Metrics (`FluidSimulationManager.cs`)

- **Local-only warning events** (`pressure_warning`, `temperature_warning`): rate-limited (`warningMinIntervalS = 2 s`) with hysteresis (`pressureWarningThresholdMmHg = 30 mmHg`, `hysteresis = 3 mmHg`; `temperatureRiseWarningThresholdK = 6 K`, `hysteresis = 0.6 K`). Never sent to `team_m1` backend.
- **Local session results (`fluid_metrics_<sessionId>.json`):**
  - `max_intrarenal_pressure_mmhg`
  - `time_above_pressure_threshold_s`
  - `max_fluid_temperature_rise_k`
  - `min_visibility`
  - `mean_flow_ml_min`
