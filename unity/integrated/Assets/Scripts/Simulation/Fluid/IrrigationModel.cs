using System;
using UnityEngine;

namespace SurgiTwin.Simulation.Fluid
{
    /// <summary>
    /// Lumped Hagen-Poiseuille hydraulic model of RIRS inflow (working channel) and
    /// outflow (scope-ureter or scope-sheath annulus, plus optional parallel DJ stent).
    /// Integrated with first-order compliance dP/dt = (Qin - Qout) / C.
    /// All outputs represent simulated, UNCALIBRATED values.
    /// </summary>
    public sealed class IrrigationModel
    {
        public const float MmHgPerCmH2O = 0.7356f;
        public const float PaPerCmH2O = 98.0665f;
        public const float PaPerMmHg = PaPerCmH2O / MmHgPerCmH2O;
        public const float MlMinPerM3s = 60e6f; // 1 m^3/s = 6e7 mL/min

        public double IntrarenalPressurePa { get; private set; }
        public double InflowM3s { get; private set; }
        public double OutflowM3s { get; private set; }
        public double EffectiveInflowResistance { get; private set; }
        public double EffectiveOutflowResistance { get; private set; }

        public float IntrarenalPressureMmHg => (float)(IntrarenalPressurePa / PaPerMmHg);
        public float InflowMlMin => (float)(InflowM3s * MlMinPerM3s);
        public float OutflowMlMin => (float)(OutflowM3s * MlMinPerM3s);

        public void Reset(FluidSettings settings)
        {
            double patm = settings != null ? settings.atmosphericPressureCmH2O * PaPerCmH2O : 0.0;
            IntrarenalPressurePa = patm;
            InflowM3s = 0.0;
            OutflowM3s = 0.0;
        }

        /// <summary>Hagen-Poiseuille circular pipe resistance: R = 8*mu*L / (pi * r^4).</summary>
        public static double CircularResistance(double muPaS, double lengthM, double radiusM)
        {
            double r = Math.Max(radiusM, 1e-5);
            double r4 = r * r * r * r;
            return (8.0 * muPaS * lengthM) / (Math.PI * r4);
        }

        /// <summary>
        /// Concentric annulus Hagen-Poiseuille resistance:
        /// R = 8*mu*L / (pi * [ (ro^4 - ri^4) - (ro^2 - ri^2)^2 / ln(ro/ri) ]).
        /// Falls back to CircularResistance when ri <= 0.
        /// </summary>
        public static double AnnulusResistance(double muPaS, double lengthM, double roM, double riM)
        {
            if (riM <= 1e-7) return CircularResistance(muPaS, lengthM, roM);
            double ro = Math.Max(roM, 2e-5);
            double ri = Math.Min(riM, ro - 1e-5);
            double ro2 = ro * ro;
            double ri2 = ri * ri;
            double ro4 = ro2 * ro2;
            double ri4 = ri2 * ri2;
            double diff2 = ro2 - ri2;
            double lnRatio = Math.Log(ro / ri);
            double geom = (ro4 - ri4) - (diff2 * diff2) / Math.Max(lnRatio, 1e-9);
            return (8.0 * muPaS * lengthM) / (Math.PI * Math.Max(geom, 1e-24));
        }

        public static void ComputeResistances(
            FluidSettings settings,
            double innerRodRadiusM,
            double lumenUreterRadiusM,
            bool sheathPlaced,
            double sheathInnerRadiusM,
            bool stentPlaced,
            out double rIn,
            out double rOut,
            double currentIntrarenalPressurePa = 0.0,
            bool distensibleUreter = false)
        {
            double mu = settings.viscosityPaS;
            double chRo = settings.workingChannelRadiusM;
            double clampedRod = innerRodRadiusM > 0.0
                ? Math.Min(innerRodRadiusM, Math.Max(0.0, chRo - 2e-5))
                : 0.0;
            rIn = AnnulusResistance(mu, settings.workingChannelLengthM, chRo, clampedRod);

            double riScope = settings.scopeOuterRadiusM;
            if (sheathPlaced)
            {
                double roSheath = Math.Max(sheathInnerRadiusM, riScope + settings.minClearanceGapM);
                rOut = AnnulusResistance(mu, settings.sheathedOutflowLengthM, roSheath, riScope);
            }
            else
            {
                // Distensible native ureter around the scope coapts up to unsheathedMaxGapM,
                // and widens with intrarenal pressure delta when distensibleUreter is enabled (model only).
                double baseR = lumenUreterRadiusM > 0.0 ? lumenUreterRadiusM : settings.defaultUreterRadiusM;
                if (distensibleUreter)
                {
                    double p0Pa = settings.atmosphericPressureCmH2O * PaPerCmH2O;
                    double dp = Math.Max(0.0, currentIntrarenalPressurePa - p0Pa);
                    double maxFrac = Math.Max(0.0, settings.ureterMaxDistensionFraction);
                    double factor = 1.0 + Math.Min(maxFrac, Math.Max(0.0, settings.ureterDistensionCompliancePerPa) * dp);
                    baseR *= factor;
                }
                double minRo = riScope + settings.minClearanceGapM;
                double capGap = distensibleUreter
                    ? Math.Max(settings.unsheathedMaxGapM, baseR - riScope)
                    : settings.unsheathedMaxGapM;
                double maxUnsheathedRo = riScope + Math.Max(capGap, settings.minClearanceGapM);
                double roUreter = Math.Min(Math.Max(baseR, minRo), maxUnsheathedRo);
                rOut = AnnulusResistance(mu, settings.ureterLengthM, roUreter, riScope);
            }

            if (stentPlaced && settings.stentParallelResistancePaSPerM3 > 0f)
            {
                double rStent = settings.stentParallelResistancePaSPerM3;
                rOut = 1.0 / (1.0 / rOut + 1.0 / rStent);
            }
        }

        public static void ComputeSteadyState(
            double pPumpPa,
            double pAtmPa,
            double rIn,
            double rOut,
            out double qSteadyM3s,
            out double pSteadyPa)
        {
            double dp = Math.Max(0.0, pPumpPa - pAtmPa);
            qSteadyM3s = dp / Math.Max(rIn + rOut, 1e-6);
            pSteadyPa = pAtmPa + qSteadyM3s * rOut;
        }

        public void Step(
            float dt,
            FluidSettings settings,
            float pumpPressureCmH2O,
            bool pumpOn,
            double innerRodRadiusM,
            double lumenUreterRadiusM,
            bool sheathPlaced,
            double sheathInnerRadiusM,
            bool stentPlaced,
            bool distensibleUreter = false)
        {
            if (settings == null || dt <= 0f) return;

            ComputeResistances(
                settings,
                innerRodRadiusM,
                lumenUreterRadiusM,
                sheathPlaced,
                sheathInnerRadiusM,
                stentPlaced,
                out double rIn,
                out double rOut,
                IntrarenalPressurePa,
                distensibleUreter);

            EffectiveInflowResistance = rIn;
            EffectiveOutflowResistance = rOut;

            double pAtmPa = settings.atmosphericPressureCmH2O * PaPerCmH2O;
            double pPumpPa = pumpOn
                ? Math.Max(pAtmPa, pumpPressureCmH2O * PaPerCmH2O)
                : pAtmPa;

            ComputeSteadyState(pPumpPa, pAtmPa, rIn, rOut, out _, out double pSteadyPa);

            double c = Math.Max(settings.complianceM3PerPa, 1e-13);
            double gTotal = 1.0 / rIn + 1.0 / rOut;
            double tau = c / Math.Max(gTotal, 1e-15);

            // Analytic exact integration of dP/dt = (Qin - Qout) / C over constant-coefficient interval dt
            double decay = Math.Exp(-dt / Math.Max(tau, 1e-9));
            IntrarenalPressurePa = pSteadyPa + (IntrarenalPressurePa - pSteadyPa) * decay;

            InflowM3s = Math.Max(0.0, (pPumpPa - IntrarenalPressurePa) / rIn);
            OutflowM3s = Math.Max(0.0, (IntrarenalPressurePa - pAtmPa) / rOut);
        }
    }
}
