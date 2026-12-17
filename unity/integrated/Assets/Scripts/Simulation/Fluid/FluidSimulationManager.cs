using System;
using System.Collections.Generic;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Anatomy;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Simulation.Tissue;
using UnityEngine;

namespace SurgiTwin.Simulation.Fluid
{
    /// <summary>
    /// Orchestrates lumped IrrigationModel, ThermalModel, and VisibilityModel on the Scope in FixedUpdate.
    /// Emits rate-limited local-only warning events (with hysteresis) and tracks session fluid metrics.
    /// All values are simulated, UNCALIBRATED placeholders.
    /// </summary>
    [RequireComponent(typeof(ScopeController))]
    public class FluidSimulationManager : MonoBehaviour
    {
        public static FluidSimulationManager Current { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Current = null; }

        [Header("Configuration (UNCALIBRATED placeholders)")]
        public bool simulationEnabled = true;
        public FluidSettings settings = new FluidSettings();

        [Header("References (auto-resolved)")]
        public ScopeController scope;
        public LaserMachine laser;
        public BasketController basket;
        public InstrumentKit instrumentKit;
        public TissueSystem tissueSystem;

        public IrrigationModel Irrigation { get; private set; } = new IrrigationModel();
        public ThermalModel Thermal { get; private set; } = new ThermalModel();
        public VisibilityModel Visibility { get; private set; } = new VisibilityModel();

        // Live readouts
        public float IntrarenalPressureMmHg => Irrigation.IntrarenalPressureMmHg;
        public float InflowMlMin => Irrigation.InflowMlMin;
        public float OutflowMlMin => Irrigation.OutflowMlMin;
        public float CurrentFlowMlMin => simulationEnabled ? Irrigation.OutflowMlMin : 0f;
        public Transform FlowTipTransform => scope != null ? scope.tip : null;
        public float FluidTemperatureRiseK => (float)Thermal.FluidTemperatureRiseK;
        public float OpticalVisibility => Visibility.Visibility;

        // Warnings & session summary metrics (Phase 4.4 / 4.5)
        public bool IsPressureWarningActive { get; private set; }
        public bool IsTemperatureWarningActive { get; private set; }
        public float MaxIntrarenalPressureMmHg { get; private set; }
        public float TimeAbovePressureThresholdS { get; private set; }
        public float MaxFluidTemperatureRiseK { get; private set; }
        public float MinVisibility { get; private set; } = 1f;
        public float MeanFlowMlMin => totalSimTimeS > 1e-5 ? (float)(integratedFlowMlMinS / totalSimTimeS) : 0f;

        public event Action<bool, float> PressureWarningChanged;
        public event Action<bool, float> TemperatureWarningChanged;
        public event Action<string, string, Vector3, Dictionary<string, object>> LocalTelemetryEmitted;

        private FragmentManager hookedFragments;
        private double totalSimTimeS;
        private double integratedFlowMlMinS;
        private float nextPressureWarnTime;
        private float nextTempWarnTime;
        private float cachedUreterRadiusM = -1f;
        private ILumenBounds cachedLumenSource;
        private readonly Dictionary<string, object> warnParamBuf = new Dictionary<string, object>(4);

        private void Awake()
        {
            Current = this;
            ResolveDependencies();
            ResetSimulation();
        }

        private void OnEnable()
        {
            Current = this;
            HookFragments();
        }

        private void OnDisable()
        {
            if (ReferenceEquals(Current, this)) Current = null;
            UnhookFragments();
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(Current, this)) Current = null;
        }

        public void ResolveDependencies()
        {
            if (scope == null) scope = GetComponent<ScopeController>();
            if (laser == null) laser = GetComponent<LaserMachine>();
            if (basket == null) basket = GetComponent<BasketController>();
            if (instrumentKit == null) instrumentKit = GetComponent<InstrumentKit>();
            if (tissueSystem == null) tissueSystem = GetComponent<TissueSystem>();
        }

        public void ResetSimulation()
        {
            Irrigation.Reset(settings);
            Thermal.Reset();
            Visibility.Reset();
            IsPressureWarningActive = false;
            IsTemperatureWarningActive = false;
            MaxIntrarenalPressureMmHg = IntrarenalPressureMmHg;
            TimeAbovePressureThresholdS = 0f;
            MaxFluidTemperatureRiseK = 0f;
            MinVisibility = 1f;
            totalSimTimeS = 0.0;
            integratedFlowMlMinS = 0.0;
            nextPressureWarnTime = 0f;
            nextTempWarnTime = 0f;
            cachedUreterRadiusM = -1f;
            cachedLumenSource = null;
        }

        private void HookFragments()
        {
            FragmentManager fm = FragmentManager.Existing ?? FindFirstObjectByType<FragmentManager>();
            if (fm != null && fm != hookedFragments)
            {
                UnhookFragments();
                hookedFragments = fm;
                hookedFragments.DustCreated += OnDustCreated;
            }
        }

        private void UnhookFragments()
        {
            if (hookedFragments != null)
            {
                hookedFragments.DustCreated -= OnDustCreated;
                hookedFragments = null;
            }
        }

        private void OnDustCreated(float volumeM3)
        {
            Visibility.AddDustM3(volumeM3);
        }

        private void FixedUpdate()
        {
            if (!simulationEnabled) return;
            if (hookedFragments == null) HookFragments();
            StepModel(Time.fixedDeltaTime, Time.time);
        }

        public void StepModel(float dt, float currentTimeS)
        {
            if (dt <= 0f) return;

            bool pumpOn = instrumentKit != null && instrumentKit.irrigation != null && instrumentKit.irrigation.IsPumpOn;
            float pumpPressure = instrumentKit != null && instrumentKit.irrigation != null
                ? instrumentKit.irrigation.PumpPressureCmH2O
                : 0f;

            double rodRadius = ResolveInnerChannelRodRadiusM();
            double ureterRadius = ResolveUreterRadiusM();

            bool sheathPlaced = instrumentKit != null && instrumentKit.accessSheath != null && instrumentKit.accessSheath.IsPlaced;
            double sheathInnerRadius = instrumentKit != null ? instrumentKit.settings.sheathInnerDiameterM * 0.5 : 0.0018;
            bool stentPlaced = instrumentKit != null && instrumentKit.djStent != null && instrumentKit.djStent.IsPlaced;
            bool distensible = tissueSystem != null && tissueSystem.distensibleUreter;

            Irrigation.Step(dt, settings, pumpPressure, pumpOn, rodRadius, ureterRadius, sheathPlaced, sheathInnerRadius, stentPlaced, distensible);

            double avgLaserPowerW = (laser != null && laser.IsFiring) ? laser.settings.AveragePowerW : 0.0;
            Thermal.Step(dt, settings, avgLaserPowerW, Irrigation.OutflowM3s);
            Visibility.Step(dt, settings, Irrigation.OutflowM3s);

            RecordSessionStatsAndWarnings(dt, currentTimeS);
        }

        public Vector3 ResolveOutflowDirection(Vector3 worldPoint)
        {
            if (LumenGuard.Current is ISphereLumenBounds sphereLumen)
            {
                Vector3 d = sphereLumen.GetOutflowDirection(worldPoint);
                if (d.sqrMagnitude > 1e-6f) return d;
            }
            if (scope != null && scope.path != null && scope.path.IsValid)
            {
                float approxDepth = Mathf.Max(0f, scope.Depth - 0.002f);
                scope.path.Sample(approxDepth, out _, out Quaternion rot);
                return -(rot * Vector3.forward);
            }
            return Vector3.zero;
        }

        public Dictionary<string, object> BuildSessionResultsDictionary()
        {
            return new Dictionary<string, object>
            {
                ["max_intrarenal_pressure_mmhg"] = Math.Round(MaxIntrarenalPressureMmHg, 3),
                ["time_above_pressure_threshold_s"] = Math.Round(TimeAbovePressureThresholdS, 3),
                ["max_fluid_temperature_rise_k"] = Math.Round(MaxFluidTemperatureRiseK, 3),
                ["min_visibility"] = Math.Round(MinVisibility, 4),
                ["mean_flow_ml_min"] = Math.Round(MeanFlowMlMin, 3)
            };
        }

        private double ResolveInnerChannelRodRadiusM()
        {
            if (basket != null && basket.IsBasketActive)
            {
                return basket.sheathDiameter * 0.5;
            }
            if (laser != null && laser.fibreInChannel)
            {
                return laser.settings.fibreDiameterUm * 1e-6 * 0.5;
            }
            return 0.0;
        }

        private double ResolveUreterRadiusM()
        {
            ILumenBounds cur = LumenGuard.Current;
            if (cur != cachedLumenSource)
            {
                cachedLumenSource = cur;
                cachedUreterRadiusM = -1f;
                if (cur is PatientModelLoader loader && loader.Lumen != null &&
                    loader.Lumen.tubeRad != null && loader.Lumen.tubeRad.Count > 0 &&
                    loader.Lumen.tubeRad[0] != null && loader.Lumen.tubeRad[0].Length > 0)
                {
                    float[] rad = loader.Lumen.tubeRad[0];
                    double sum = 0.0;
                    for (int i = 0; i < rad.Length; i++) sum += rad[i];
                    cachedUreterRadiusM = (float)(sum / rad.Length);
                }
            }
            return cachedUreterRadiusM > 0f ? cachedUreterRadiusM : settings.defaultUreterRadiusM;
        }

        private void RecordSessionStatsAndWarnings(float dt, float now)
        {
            float pMmHg = IntrarenalPressureMmHg;
            float dTK = FluidTemperatureRiseK;
            float vis = OpticalVisibility;
            float flowMlMin = OutflowMlMin;

            totalSimTimeS += dt;
            integratedFlowMlMinS += flowMlMin * dt;

            if (pMmHg > MaxIntrarenalPressureMmHg) MaxIntrarenalPressureMmHg = pMmHg;
            if (pMmHg > settings.pressureWarningThresholdMmHg) TimeAbovePressureThresholdS += dt;
            if (dTK > MaxFluidTemperatureRiseK) MaxFluidTemperatureRiseK = dTK;
            if (vis < MinVisibility) MinVisibility = vis;

            // Pressure warning with hysteresis & rate limit
            float pHigh = settings.pressureWarningThresholdMmHg;
            float pLow = Mathf.Max(0f, pHigh - settings.pressureWarningHysteresisMmHg);
            if (!IsPressureWarningActive && pMmHg >= pHigh)
            {
                IsPressureWarningActive = true;
                PressureWarningChanged?.Invoke(true, pMmHg);
                EmitLocalWarning("pressure_warning", "fluid_model", pMmHg, ref nextPressureWarnTime, now, "pressure_mmhg");
            }
            else if (IsPressureWarningActive && pMmHg <= pLow)
            {
                IsPressureWarningActive = false;
                PressureWarningChanged?.Invoke(false, pMmHg);
            }
            else if (IsPressureWarningActive && now >= nextPressureWarnTime)
            {
                EmitLocalWarning("pressure_warning", "fluid_model", pMmHg, ref nextPressureWarnTime, now, "pressure_mmhg");
            }

            // Temperature warning with hysteresis & rate limit
            float tHigh = settings.temperatureRiseWarningThresholdK;
            float tLow = Mathf.Max(0f, tHigh - settings.temperatureWarningHysteresisK);
            if (!IsTemperatureWarningActive && dTK >= tHigh)
            {
                IsTemperatureWarningActive = true;
                TemperatureWarningChanged?.Invoke(true, dTK);
                EmitLocalWarning("temperature_warning", "fluid_model", dTK, ref nextTempWarnTime, now, "temp_rise_k");
            }
            else if (IsTemperatureWarningActive && dTK <= tLow)
            {
                IsTemperatureWarningActive = false;
                TemperatureWarningChanged?.Invoke(false, dTK);
            }
            else if (IsTemperatureWarningActive && now >= nextTempWarnTime)
            {
                EmitLocalWarning("temperature_warning", "fluid_model", dTK, ref nextTempWarnTime, now, "temp_rise_k");
            }
        }

        private void EmitLocalWarning(string eventType, string instrumentId, float value, ref float nextAllowedTime, float now, string key)
        {
            if (now < nextAllowedTime) return;
            nextAllowedTime = now + Mathf.Max(0.25f, settings.warningMinIntervalS);
            Vector3 tipPos = scope != null && scope.tip != null ? scope.tip.position : transform.position;
            warnParamBuf.Clear();
            warnParamBuf[key] = Mathf.Round(value * 100f) / 100f;
            warnParamBuf["simulated"] = true;
            LocalTelemetryEmitted?.Invoke(eventType, instrumentId, tipPos, new Dictionary<string, object>(warnParamBuf));
            Debug.LogWarning($"[FluidSim] {eventType} (simulated, uncalibrated): {key}={value:F2}");
        }
    }
}
