using System;

namespace SurgiTwin.Simulation.Fluid
{
    /// <summary>
    /// Lumped dust-turbidity visibility model:
    ///   dC/dt = production / V - (Qout / V) * C
    ///   Visibility = exp(-k * C) in (0, 1]
    /// Dust input arrives from FragmentManager.DustCreated (m^3).
    /// All outputs are simulated, UNCALIBRATED prototypes.
    /// </summary>
    public sealed class VisibilityModel
    {
        public double DustConcentration { get; private set; }
        public float Visibility { get; private set; } = 1f;

        private double pendingDustM3;

        public void Reset()
        {
            DustConcentration = 0.0;
            Visibility = 1f;
            pendingDustM3 = 0.0;
        }

        public void AddDustM3(float dustVolumeM3)
        {
            if (dustVolumeM3 > 0f)
            {
                pendingDustM3 += dustVolumeM3;
            }
        }

        public void Step(float dt, FluidSettings settings, double outflowM3s)
        {
            if (settings == null || dt <= 0f) return;

            double v = Math.Max(settings.localVolumeM3, 1e-9);
            double prodRate = pendingDustM3 / dt;
            pendingDustM3 = 0.0;

            double q = Math.Max(0.0, outflowM3s);
            if (q <= 1e-12)
            {
                DustConcentration += (prodRate / v) * dt;
            }
            else
            {
                double cSteady = prodRate / q;
                double rate = q / v;
                double decay = Math.Exp(-rate * dt);
                DustConcentration = cSteady + (DustConcentration - cSteady) * decay;
            }

            if (DustConcentration < 0.0) DustConcentration = 0.0;
            Visibility = (float)Math.Exp(-settings.visibilityAttenuationK * DustConcentration);
        }
    }
}
