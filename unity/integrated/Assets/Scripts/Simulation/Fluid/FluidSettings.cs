using System;
using UnityEngine;

namespace SurgiTwin.Simulation.Fluid
{
    /// <summary>
    /// Lumped hydraulic, thermal, and optical visibility parameters for RIRS fluid simulation.
    /// EVERY value below is an UNCALIBRATED placeholder for research prototyping only.
    /// </summary>
    [Serializable]
    public class FluidSettings
    {
        [Header("Fluid Properties (UNCALIBRATED placeholders)")]
        [Tooltip("Saline/water dynamic viscosity at ~37 C in Pa*s (~0.69 mPa*s, UNCALIBRATED placeholder).")]
        public float viscosityPaS = 0.00069f;
        [Tooltip("Irrigant density in kg/m^3 (1000 kg/m^3, UNCALIBRATED placeholder).")]
        public float densityKgM3 = 1000f;
        [Tooltip("Specific heat capacity in J/(kg*K) so rho*c ~ 4.18e6 J/(m^3*K) (UNCALIBRATED placeholder).")]
        public float specificHeatJPerKgK = 4180f;

        [Header("Hydraulic Geometry (UNCALIBRATED placeholders)")]
        [Tooltip("Scope working channel inner radius in metres (~0.6 mm, UNCALIBRATED placeholder).")]
        public float workingChannelRadiusM = 0.0006f;
        [Tooltip("Scope working channel length in metres (~0.65 m, UNCALIBRATED placeholder).")]
        public float workingChannelLengthM = 0.65f;
        [Tooltip("Outer radius of the ureteroscope shaft in metres (~1.4 mm / 2.8 mm OD, UNCALIBRATED placeholder).")]
        public float scopeOuterRadiusM = 0.0014f;
        [Tooltip("Fallback native ureter radius in metres when no LumenField is loaded (UNCALIBRATED placeholder).")]
        public float defaultUreterRadiusM = 0.0020f;
        [Tooltip("Maximum effective radial gap around unsheathed scope due to soft-wall ureteral coaptation (UNCALIBRATED placeholder).")]
        public float unsheathedMaxGapM = 0.00022f;
        [Tooltip("Minimum annular clearance gap in metres preventing singular resistance (UNCALIBRATED placeholder).")]
        public float minClearanceGapM = 0.00012f;
        [Tooltip("Effective ureter outflow path length in metres (UNCALIBRATED placeholder).")]
        public float ureterLengthM = 0.25f;
        [Tooltip("Effective outflow length when an access sheath props open the ureter (UNCALIBRATED placeholder).")]
        public float sheathedOutflowLengthM = 0.20f;
        [Tooltip("Parallel low hydraulic resistance in Pa*s/m^3 added by a placed DJ stent (UNCALIBRATED placeholder).")]
        public float stentParallelResistancePaSPerM3 = 1.5e8f;

        [Header("Compliance & Local Mixing Volume (UNCALIBRATED placeholders)")]
        [Tooltip("Atmospheric gauge reference pressure in cmH2O (0 = gauge relative to room air, UNCALIBRATED placeholder).")]
        public float atmosphericPressureCmH2O = 0f;
        [Tooltip("First-order collecting system compliance C in m^3/Pa (UNCALIBRATED placeholder).")]
        public float complianceM3PerPa = 5e-10f;
        [Tooltip("Local calyx/pelvis fluid mixing volume V in m^3 (~5 mL = 5e-6 m^3, UNCALIBRATED placeholder).")]
        public float localVolumeM3 = 5e-6f;

        [Header("Thermal Model (UNCALIBRATED placeholders)")]
        [Tooltip("Fraction of average laser power absorbed into local fluid (UNCALIBRATED placeholder).")]
        public float laserAbsorbedFraction = 0.70f;
        [Tooltip("Minimum flow floor in m^3/s used only to clamp division near zero flow (UNCALIBRATED placeholder).")]
        public float minThermalFlowM3s = 5e-8f;

        [Header("Visibility Model (UNCALIBRATED placeholders)")]
        [Tooltip("Exponential Beer-Lambert-like dust attenuation constant k (UNCALIBRATED placeholder).")]
        public float visibilityAttenuationK = 500f;
        [Tooltip("Exponential optical attenuation constant k_bleed for blood obscurant (UNCALIBRATED placeholder).")]
        public float bleedVisibilityAttenuationK = 2500f;

        [Header("Ureter Distension (UNCALIBRATED placeholders)")]
        [Tooltip("Radial distension compliance per Pa of intrarenal pressure above baseline (1/Pa, UNCALIBRATED placeholder).")]
        public float ureterDistensionCompliancePerPa = 6e-5f;
        [Tooltip("Maximum fractional radial distension clamped to +20% (0.20, UNCALIBRATED placeholder).")]
        public float ureterMaxDistensionFraction = 0.20f;

        [Header("Warnings & Hysteresis (UNCALIBRATED placeholders)")]
        [Tooltip("Simulated intrarenal pressure warning threshold in mmHg (UNCALIBRATED placeholder).")]
        public float pressureWarningThresholdMmHg = 30f;
        [Tooltip("Pressure hysteresis band in mmHg before clearing warning (UNCALIBRATED placeholder).")]
        public float pressureWarningHysteresisMmHg = 3f;
        [Tooltip("Simulated fluid temperature rise warning threshold in K (UNCALIBRATED placeholder).")]
        public float temperatureRiseWarningThresholdK = 6f;
        [Tooltip("Temperature rise hysteresis band in K before clearing warning (UNCALIBRATED placeholder).")]
        public float temperatureWarningHysteresisK = 0.6f;
        [Tooltip("Minimum seconds between repeated warning event emissions (UNCALIBRATED placeholder).")]
        public float warningMinIntervalS = 2f;

        public float VolumetricHeatCapacityJPerM3K => densityKgM3 * specificHeatJPerKgK;
    }
}
