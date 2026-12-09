using System;

namespace SurgiTwin.Simulation.Fluid
{
    /// <summary>
    /// Lumped first-order thermal energy balance for local irrigation heating during laser firing:
    ///   Steady-state: dT_ss = Pabs / (rho * c * Q)
    ///   Dynamics: tau = V / Q, first-order approach toward dT_ss.
    /// All outputs represent simulated, UNCALIBRATED temperature rise in Kelvin.
    /// </summary>
    public sealed class ThermalModel
    {
        public double FluidTemperatureRiseK { get; private set; }
        public double SteadyStateTemperatureRiseK { get; private set; }

        public void Reset()
        {
            FluidTemperatureRiseK = 0.0;
            SteadyStateTemperatureRiseK = 0.0;
        }

        public static double ComputeSteadyStateDeltaTK(FluidSettings settings, double averageLaserPowerW, double flowM3s)
        {
            if (settings == null || averageLaserPowerW <= 0.0) return 0.0;
            double pAbs = averageLaserPowerW * settings.laserAbsorbedFraction;
            double rhoC = Math.Max(settings.VolumetricHeatCapacityJPerM3K, 1f);
            double qEff = Math.Max(flowM3s, settings.minThermalFlowM3s);
            return pAbs / (rhoC * qEff);
        }

        public void Step(float dt, FluidSettings settings, double averageLaserPowerW, double outflowM3s)
        {
            if (settings == null || dt <= 0f) return;

            double qEff = Math.Max(outflowM3s, settings.minThermalFlowM3s);
            double targetDeltaT = ComputeSteadyStateDeltaTK(settings, averageLaserPowerW, qEff);
            SteadyStateTemperatureRiseK = targetDeltaT;

            double v = Math.Max(settings.localVolumeM3, 1e-9);
            double tau = v / qEff;
            double decay = Math.Exp(-dt / Math.Max(tau, 1e-9));
            FluidTemperatureRiseK = targetDeltaT + (FluidTemperatureRiseK - targetDeltaT) * decay;
        }
    }
}
