using System;
using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using SurgiTwin.Simulation.Fluid;
using UnityEngine;

namespace SurgiTwin.Tests.EditMode
{
    public class FluidAndThermalTests
    {
        [Test]
        public void IrrigationModel_PressureRisesWithPumpPressure()
        {
            var s = new FluidSettings();
            var mLow = new IrrigationModel();
            var mHigh = new IrrigationModel();
            mLow.Reset(s);
            mHigh.Reset(s);

            for (int i = 0; i < 400; i++)
            {
                mLow.Step(0.02f, s, 60f, true, 0.00018, 0.0020, false, 0.0018, false);
                mHigh.Step(0.02f, s, 140f, true, 0.00018, 0.0020, false, 0.0018, false);
            }

            Assert.Greater(mHigh.IntrarenalPressureMmHg, mLow.IntrarenalPressureMmHg);
            Assert.Greater(mHigh.OutflowMlMin, mLow.OutflowMlMin);
        }

        [Test]
        public void IrrigationModel_PressureHigherWithoutSheathThanWithSheath()
        {
            var s = new FluidSettings();
            var noSheath = new IrrigationModel();
            var withSheath = new IrrigationModel();
            noSheath.Reset(s);
            withSheath.Reset(s);

            for (int i = 0; i < 400; i++)
            {
                noSheath.Step(0.02f, s, 100f, true, 0.00018, 0.0020, false, 0.0018, false);
                withSheath.Step(0.02f, s, 100f, true, 0.00018, 0.0020, true, 0.0018, false);
            }

            Assert.Greater(noSheath.IntrarenalPressureMmHg, withSheath.IntrarenalPressureMmHg,
                $"Expected higher pressure without sheath ({noSheath.IntrarenalPressureMmHg:F2}) than with ({withSheath.IntrarenalPressureMmHg:F2})");
        }

        [Test]
        public void IrrigationModel_FlowWithFibreLowerThanEmptyChannel()
        {
            var s = new FluidSettings();
            var emptyCh = new IrrigationModel();
            var withFibre = new IrrigationModel();
            emptyCh.Reset(s);
            withFibre.Reset(s);

            for (int i = 0; i < 400; i++)
            {
                emptyCh.Step(0.02f, s, 100f, true, 0.0, 0.0020, true, 0.0018, false);
                withFibre.Step(0.02f, s, 100f, true, 0.0001825, 0.0020, true, 0.0018, false);
            }

            Assert.Less(withFibre.OutflowMlMin, emptyCh.OutflowMlMin);
        }

        [Test]
        public void IrrigationModel_SteadyStateMatchesClosedFormWithinOnePercent()
        {
            var s = new FluidSettings();
            var model = new IrrigationModel();
            model.Reset(s);

            const float pumpCmH2O = 120f;
            const double rodR = 0.00018;
            const double ureterR = 0.0020;

            IrrigationModel.ComputeResistances(s, rodR, ureterR, false, 0.0018, false, out double rIn, out double rOut);
            double pPumpPa = pumpCmH2O * IrrigationModel.PaPerCmH2O;
            double pAtmPa = s.atmosphericPressureCmH2O * IrrigationModel.PaPerCmH2O;
            IrrigationModel.ComputeSteadyState(pPumpPa, pAtmPa, rIn, rOut, out double qSS, out double pSS);

            for (int i = 0; i < 3000; i++)
            {
                model.Step(0.02f, s, pumpCmH2O, true, rodR, ureterR, false, 0.0018, false);
            }

            double pErr = Math.Abs(model.IntrarenalPressurePa - pSS) / Math.Max(pSS, 1e-6);
            double qErr = Math.Abs(model.OutflowM3s - qSS) / Math.Max(qSS, 1e-12);
            Assert.Less(pErr, 0.01, $"Pressure steady-state error {pErr:P3} >= 1%");
            Assert.Less(qErr, 0.01, $"Flow steady-state error {qErr:P3} >= 1%");
        }

        [Test]
        public void ThermalModel_FallsWhenFlowRisesAndGrowsWithLaserPower()
        {
            var s = new FluidSettings();
            var lowFlow = new ThermalModel();
            var highFlow = new ThermalModel();
            var highPower = new ThermalModel();

            for (int i = 0; i < 600; i++)
            {
                lowFlow.Step(0.05f, s, 20.0, 2e-7);   // ~12 mL/min
                highFlow.Step(0.05f, s, 20.0, 8e-7);  // ~48 mL/min
                highPower.Step(0.05f, s, 40.0, 2e-7); // double power
            }

            Assert.Less(highFlow.FluidTemperatureRiseK, lowFlow.FluidTemperatureRiseK);
            Assert.Greater(highPower.FluidTemperatureRiseK, lowFlow.FluidTemperatureRiseK);
        }

        [Test]
        public void VisibilityModel_FallsWithDustAndRecoversWithFlow()
        {
            var s = new FluidSettings();
            var vis = new VisibilityModel();
            vis.Reset();
            Assert.AreEqual(1f, vis.Visibility, 1e-6f);

            // Produce dust over 1 second
            for (int i = 0; i < 50; i++)
            {
                vis.AddDustM3(2e-9f); // 2 mm3 per step
                vis.Step(0.02f, s, 5e-7);
            }
            float cloudedVis = vis.Visibility;
            Assert.Less(cloudedVis, 0.7f, "Visibility must drop when dust is produced.");

            // Wash out with clean flow (V=5 mL, Q=1e-6 m^3/s -> tau=5 s; 35 s = 7*tau clears >99.9%)
            for (int i = 0; i < 1750; i++)
            {
                vis.Step(0.02f, s, 1e-6);
            }
            Assert.Greater(vis.Visibility, cloudedVis);
            Assert.Greater(vis.Visibility, 0.95f);
        }

        [Test]
        public void FluidModels_DeterministicAndUnder0_2MsPerFrame()
        {
            var s = new FluidSettings();
            var goA = new GameObject("FluidBenchA");
            var goB = new GameObject("FluidBenchB");
            try
            {
                var mgrA = goA.AddComponent<FluidSimulationManager>();
                var mgrB = goB.AddComponent<FluidSimulationManager>();
                mgrA.settings = s;
                mgrB.settings = s;

                mgrA.ResetSimulation();
                mgrB.ResetSimulation();

                for (int i = 0; i < 200; i++)
                {
                    float t = i * 0.02f;
                    mgrA.Irrigation.Step(0.02f, s, 100f, true, 0.00018, 0.0020, false, 0.0018, false);
                    mgrA.Thermal.Step(0.02f, s, 25.0, mgrA.Irrigation.OutflowM3s);
                    mgrA.Visibility.AddDustM3(5e-10f);
                    mgrA.Visibility.Step(0.02f, s, mgrA.Irrigation.OutflowM3s);

                    mgrB.Irrigation.Step(0.02f, s, 100f, true, 0.00018, 0.0020, false, 0.0018, false);
                    mgrB.Thermal.Step(0.02f, s, 25.0, mgrB.Irrigation.OutflowM3s);
                    mgrB.Visibility.AddDustM3(5e-10f);
                    mgrB.Visibility.Step(0.02f, s, mgrB.Irrigation.OutflowM3s);
                }

                Assert.AreEqual(mgrA.IntrarenalPressureMmHg, mgrB.IntrarenalPressureMmHg, 1e-6f);
                Assert.AreEqual(mgrA.FluidTemperatureRiseK, mgrB.FluidTemperatureRiseK, 1e-6f);
                Assert.AreEqual(mgrA.OpticalVisibility, mgrB.OpticalVisibility, 1e-6f);

                // Benchmark 2000 Full StepModel frames
                const int N = 2000;
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < N; i++)
                {
                    mgrA.StepModel(0.02f, i * 0.02f);
                }
                sw.Stop();
                double msPerFrame = sw.Elapsed.TotalMilliseconds / N;
                UnityEngine.Debug.Log($"[FluidBenchmark] Average StepModel cost over {N} frames: {msPerFrame:F6} ms/frame (limit < 0.2 ms)");
                Assert.Less(msPerFrame, 0.2, $"Per-frame fluid model cost {msPerFrame:F4} ms exceeded 0.2 ms.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(goA);
                UnityEngine.Object.DestroyImmediate(goB);
            }
        }
    }
}
