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
        public double ObscurantConcentration { get; private set; }
        public float Visibility { get; private set; } = 1f;
        public float BleedFraction { get; private set; }

        private double pendingDustM3;
        private double pendingObscurantM3;

        public void Reset()
        {
            DustConcentration = 0.0;
            ObscurantConcentration = 0.0;
            Visibility = 1f;
            BleedFraction = 0f;
            pendingDustM3 = 0.0;
            pendingObscurantM3 = 0.0;
        }

        public void AddDustM3(float dustVolumeM3)
        {
            if (dustVolumeM3 > 0f)
            {
                pendingDustM3 += dustVolumeM3;
            }
        }

        /// <summary>Adds simulated optical obscurant (such as bleed volume in mm^3) that clears with outflow Q.</summary>
        public void AddObscurant(float mm3)
        {
            if (mm3 > 0f)
            {
                pendingObscurantM3 += mm3 * 1e-9;
            }
        }

        public void Step(float dt, FluidSettings settings, double outflowM3s)
        {
            if (settings == null || dt <= 0f) return;

            double v = Math.Max(settings.localVolumeM3, 1e-9);
            double dustProdRate = pendingDustM3 / dt;
            double obsProdRate = pendingObscurantM3 / dt;
            pendingDustM3 = 0.0;
            pendingObscurantM3 = 0.0;

            double q = Math.Max(0.0, outflowM3s);
            if (q <= 1e-12)
            {
                DustConcentration += (dustProdRate / v) * dt;
                ObscurantConcentration += (obsProdRate / v) * dt;
            }
            else
            {
                double rate = q / v;
                double decay = Math.Exp(-rate * dt);

                double cDustSteady = dustProdRate / q;
                DustConcentration = cDustSteady + (DustConcentration - cDustSteady) * decay;

                double cObsSteady = obsProdRate / q;
                ObscurantConcentration = cObsSteady + (ObscurantConcentration - cObsSteady) * decay;
            }

            if (DustConcentration < 0.0) DustConcentration = 0.0;
            if (ObscurantConcentration < 0.0) ObscurantConcentration = 0.0;

            double dustAtten = settings.visibilityAttenuationK * DustConcentration;
            double obsAtten = Math.Max(1.0, settings.bleedVisibilityAttenuationK) * ObscurantConcentration;
            double totalAtten = dustAtten + obsAtten;

            Visibility = (float)Math.Exp(-totalAtten);
            BleedFraction = totalAtten > 1e-9 ? (float)Math.Clamp(obsAtten / totalAtten, 0.0, 1.0) : 0f;
        }
    }
}
