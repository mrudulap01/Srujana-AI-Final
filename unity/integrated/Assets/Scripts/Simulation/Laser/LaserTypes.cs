using System;
using UnityEngine;

namespace SurgiTwin.Simulation.Laser
{
    /// <summary>The settings currently dialled in on the machine.</summary>
    [Serializable]
    public class LaserSettings
    {
        public float energyJ;
        public float frequencyHz;
        public float pulseDurationUs;
        public float fibreDiameterUm;
        public float AveragePowerW { get { return energyJ * frequencyHz; } }
    }

    /// <summary>
    /// All pulses delivered in one frame (they share the same target).
    /// The stone damage model (Step 8) subscribes to LaserMachine.PulsesDelivered and receives these.
    /// </summary>
    public struct LaserPulseBatch
    {
        public float time;
        public int count;
        public float energyPerPulseJ;
        public float frequencyHz;
        public float pulseDurationUs;
        public float fibreDiameterUm;
        public Vector3 fibreTip;
        public Vector3 direction;
        public Collider target;         // null = nothing in front of the fibre
        public float distance;          // gap between fibre tip and target (metres)
        public bool inRange;
        public bool onStone;
        public bool onTissue;
        public float TotalEnergyJ { get { return count * energyPerPulseJ; } }
    }

    /// <summary>One press-and-release of the laser (FR-042).</summary>
    [Serializable]
    public class LaserActivationRecord
    {
        public int index;
        public float startTime, endTime;
        public int pulseCount;
        public string profileName;
        public float energyPerPulseJ, frequencyHz, pulseDurationUs, fibreDiameterUm;
        public float totalEnergyJ, energyOnStoneJ, energyOnTissueJ;
        public Vector3 fibrePosStart, fibrePosEnd;
        public string firstTarget;
        public float Duration { get { return endTime - startTime; } }
    }

    public static class LaserMath
    {
        /// <summary>Highest allowed frequency at this energy, respecting the machine's average-power limit.</summary>
        public static float MaxFrequencyHz(LaserProfile p, float energyJ)
        {
            if (p == null) return 0f;
            float byPower = p.maxAveragePowerW / Mathf.Max(energyJ, 1e-4f);
            return Mathf.Min(p.maxFrequencyHz, byPower);
        }

        public static float NearestFibre(LaserProfile p, float um)
        {
            if (p == null || p.fibreDiametersUm == null || p.fibreDiametersUm.Length == 0) return um;
            float best = p.fibreDiametersUm[0];
            for (int i = 1; i < p.fibreDiametersUm.Length; i++)
                if (Mathf.Abs(p.fibreDiametersUm[i] - um) < Mathf.Abs(best - um)) best = p.fibreDiametersUm[i];
            return best;
        }
    }
}