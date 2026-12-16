using System;
using UnityEngine;

namespace SurgiTwin.Simulation.Accessories
{
    /// <summary>
    /// Placeholder dimensions and ranges for urological RIRS accessories.
    /// EVERY value is an UNCALIBRATED placeholder and must not be used clinically.
    /// </summary>
    [Serializable]
    public class AccessorySettings
    {
        [Header("Guidewire (UNCALIBRATED placeholder)")]
        [Tooltip("Guidewire diameter in metres (~0.9 mm / 0.035 in, UNCALIBRATED placeholder).")]
        public float guidewireDiameterM = 0.0009f;
        [Tooltip("Guidewire advance/withdraw speed in m/s (UNCALIBRATED placeholder).")]
        public float guidewireAdvanceSpeed = 0.06f;
        [Tooltip("Whether the guidewire can advance past the hub into the active calyx branch (UNCALIBRATED placeholder).")]
        public bool guidewireCanEnterCalyx = true;

        [Header("Ureteral Access Sheath (UNCALIBRATED placeholder)")]
        [Tooltip("Sheath outer diameter in metres (~4.2 mm, UNCALIBRATED placeholder).")]
        public float sheathOuterDiameterM = 0.0042f;
        [Tooltip("Sheath inner diameter in metres (~3.6 mm, must exceed scope diameter, UNCALIBRATED placeholder).")]
        public float sheathInnerDiameterM = 0.0036f;
        [Tooltip("Scope outer diameter reference for sheath clearance check (~2.8 mm, UNCALIBRATED placeholder).")]
        public float scopeOuterDiameterM = 0.0028f;
        [Tooltip("Wall clearance margin subtracted from inner diameter for stone extraction (UNCALIBRATED placeholder).")]
        public float sheathExtractionMarginM = 0.0004f;
        [Tooltip("Distance short of the pelvis hub where the sheath tip stops (UNCALIBRATED placeholder).")]
        public float sheathHubShortfallM = 0.020f;

        [Header("Double-J Stent (UNCALIBRATED placeholder)")]
        [Tooltip("DJ stent shaft outer diameter in metres (~2.0 mm / 6 Fr, UNCALIBRATED placeholder).")]
        public float stentDiameterM = 0.0020f;
        [Tooltip("Proximal curl radius inside the renal pelvis hub in metres (UNCALIBRATED placeholder).")]
        public float stentCurlRadiusM = 0.0055f;
        [Tooltip("Maximum scope depth allowed for stent placement when precondition enabled (UNCALIBRATED placeholder).")]
        public float stentMaxScopeDepthM = 0.010f;

        [Header("Animation (display-only UNCALIBRATED placeholders)")]
        [Tooltip("Duration in seconds for access sheath slide-in/out animation (UNCALIBRATED placeholder).")]
        public float sheathSlideDurationS = 1.5f;
        [Tooltip("Duration in seconds for DJ stent shaft growth along the path (UNCALIBRATED placeholder).")]
        public float stentGrowDurationS = 2.0f;
        [Tooltip("Duration in seconds for DJ stent proximal curl formation (UNCALIBRATED placeholder).")]
        public float stentCurlDurationS = 0.6f;
        [Tooltip("Number of turns in the DJ stent proximal hub curl (UNCALIBRATED placeholder).")]
        public float stentCurlTurns = 1.5f;

        [Header("Irrigation Pump / Bag (UNCALIBRATED placeholder)")]
        [Tooltip("Minimum pump pressure setting in cmH2O (UNCALIBRATED placeholder).")]
        public float minPumpPressureCmH2O = 20f;
        [Tooltip("Maximum pump pressure setting in cmH2O (UNCALIBRATED placeholder).")]
        public float maxPumpPressureCmH2O = 200f;
        [Tooltip("Default pump pressure setting in cmH2O (UNCALIBRATED placeholder).")]
        public float defaultPumpPressureCmH2O = 60f;
        [Tooltip("Step increment in cmH2O for bracket keys (UNCALIBRATED placeholder).")]
        public float pressureStepCmH2O = 20f;
    }
}
