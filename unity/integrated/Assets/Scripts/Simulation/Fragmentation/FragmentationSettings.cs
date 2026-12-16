using System;
using UnityEngine;

namespace SurgiTwin.Simulation.Fragmentation
{
    /// <summary>All tunable numbers of the damage model. EVERY value here is an UNCALIBRATED placeholder (FR-050).</summary>
    [Serializable]
    public class FragmentationSettings
    {
        [Header("Voxel model")]
        [Range(12, 48)] public int voxelsAcrossLongestAxis = 28;

        [Header("Ablation (placeholder)")]
        [Tooltip("Stone volume removed per joule absorbed, for a stone of reference hardness.")]
        public float ablationMm3PerJoule = 0.5f;
        public float referenceHu = 1000f;
        public float minHardness = 0.4f;
        public float maxHardness = 2.0f;

        [Header("Laser reach (placeholder)")]
        public float contactRangeM = 0.0005f;     // full effect up to here
        public float effectiveRangeM = 0.002f;    // no effect beyond here

        [Header("Fracture (placeholder)")]
        public float splitEnergyJ = 15f;
        public float splitReferenceVolumeMm3 = 50f;
        public float minSplitVolumeMm3 = 4f;
        public float largeStoneVolumeMm3 = 30f;   // above this a split makes 3 pieces

        [Header("Fragments")]
        public int minFragmentVoxels = 3;         // smaller pieces become dust
        public float minFragmentVolumeMm3 = 0.4f;     // anything smaller becomes dust (about a 0.9 mm sphere)
        public float densityKgM3 = 2000f;
        public float separationSpeed = 0.003f;    // m/s push apart at the moment of a split
        public float linearDamping = 40f;         // crude stand-in for irrigation fluid
        public float angularDamping = 40f;
        public int randomSeed = 12345;            // fixed seed = repeatable simulations
        public float refreshInterval = 0.22f;     // mesh/collider rebuild throttle (s)

        [Header("Fragment physics (UNCALIBRATED placeholders)")]
        [Tooltip("Sinking direction in the anatomy frame. In Member 2's frame +Y is superior and +Z anterior, so a supine patient gives (0,0,-1) = posterior.")]
        public Vector3 gravityDirection = new Vector3(0f, 0f, -1f);
        [Tooltip("Gravity reduced by buoyancy in irrigation fluid (m/s^2). About half of 9.81 for a stone of ~2000 kg/m3 in water.")]
        public float effectiveGravity = 4.9f;
        [Tooltip("A fragment further than this from where it was created is frozen as 'left the anatomy'.")]
        public float escapeDistanceM = 0.25f;

        [Header("Irrigation flow carry (UNCALIBRATED placeholders)")]
        [Tooltip("Radius around scope tip pushed forward by irrigation jet (m, UNCALIBRATED placeholder).")]
        public float flowJetRadiusM = 0.006f;
        [Tooltip("Jet push acceleration at reference flow/size (m/s^2, UNCALIBRATED placeholder).")]
        public float flowJetAccelAtRefMps2 = 0.35f;
        [Tooltip("Weak lumen outflow drift toward ureter opening at reference flow/size (m/s^2, UNCALIBRATED placeholder).")]
        public float flowDriftAccelAtRefMps2 = 0.16f;
        [Tooltip("Reference irrigation flow rate Q in mL/min (UNCALIBRATED placeholder).")]
        public float flowReferenceMlMin = 15f;
        [Tooltip("Reference fragment extent in m for 1/size scaling (UNCALIBRATED placeholder).")]
        public float flowReferenceSizeM = 0.002f;
        [Tooltip("Maximum flow-induced acceleration magnitude in m/s^2 (UNCALIBRATED placeholder).")]
        public float flowMaxAccelMps2 = 1.5f;

        public float Hardness(float meanHu)
        {
            if (meanHu <= 0f) return 1f;
            return Mathf.Clamp(meanHu / Mathf.Max(1f, referenceHu), minHardness, maxHardness);
        }

        public float Efficiency(float distanceM)
        {
            if (distanceM <= contactRangeM) return 1f;
            if (distanceM >= effectiveRangeM) return 0f;
            return 1f - (distanceM - contactRangeM) / (effectiveRangeM - contactRangeM);
        }

        public float SplitThresholdJ(float volumeMm3, float hardness)
        {
            float v = Mathf.Max(volumeMm3, 0.1f) / Mathf.Max(0.1f, splitReferenceVolumeMm3);
            return splitEnergyJ * hardness * Mathf.Pow(v, 1f / 3f);
        }

        public int PartsFor(float volumeMm3)
        {
            return volumeMm3 > largeStoneVolumeMm3 ? 3 : 2;
        }
    }
}