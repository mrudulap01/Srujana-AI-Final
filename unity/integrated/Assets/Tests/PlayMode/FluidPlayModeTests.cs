using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Navigation;
using UnityEngine;
using UnityEngine.TestTools;

namespace SurgiTwin.Tests.PlayMode
{
    public class FluidPlayModeTests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            for (int i = spawned.Count - 1; i >= 0; i--)
            {
                if (spawned[i] != null) Object.DestroyImmediate(spawned[i]);
            }
            spawned.Clear();
        }

        [UnityTest]
        public IEnumerator FluidSimulationManager_WarningsUseHysteresisAndPopulateResultsKeys()
        {
            var pathGo = new GameObject("FluidPath");
            spawned.Add(pathGo);
            var trunk = pathGo.AddComponent<CenterlinePath>();
            trunk.SetLocalPoints(new List<Vector3> { Vector3.zero, new Vector3(0f, 0f, 0.14f) });

            var netGo = new GameObject("FluidNet");
            spawned.Add(netGo);
            var net = netGo.AddComponent<PathNetwork>();
            net.trunk = trunk;

            var scopeGo = new GameObject("FluidScope");
            scopeGo.SetActive(false);
            spawned.Add(scopeGo);
            var scope = scopeGo.AddComponent<ScopeController>();
            scope.network = net;
            scope.path = trunk;
            scope.showDebugHud = false;
            scope.collisionEnabled = false;

            var kit = scopeGo.AddComponent<InstrumentKit>();
            kit.EnsureAccessories();

            var fluid = scopeGo.AddComponent<FluidSimulationManager>();
            fluid.settings = new FluidSettings
            {
                pressureWarningThresholdMmHg = 20f,
                pressureWarningHysteresisMmHg = 3f,
                warningMinIntervalS = 0.5f,
                complianceM3PerPa = 1e-10f // fast settling for test
            };
            scopeGo.SetActive(true);
            yield return null;

            var warnEvents = new List<string>();
            fluid.LocalTelemetryEmitted += (evtType, _, __, ___) => warnEvents.Add(evtType);

            // Turn pump up high to trigger pressure_warning cleanly
            kit.irrigation.SetPump(true);
            kit.irrigation.SetPressureCmH2O(180f);
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("pressure_warning"));

            for (int i = 0; i < 100; i++)
            {
                fluid.StepModel(0.02f, Time.time + i * 0.02f);
            }
            yield return null;

            Assert.IsTrue(fluid.IsPressureWarningActive, "High pressure should trigger IsPressureWarningActive.");
            Assert.Contains("pressure_warning", warnEvents);
            Assert.Greater(fluid.MaxIntrarenalPressureMmHg, 20f);
            Assert.Greater(fluid.TimeAbovePressureThresholdS, 0f);

            // Drop pump OFF -> hysteresis clears warning cleanly below (20 - 3) = 17 mmHg
            kit.irrigation.SetPump(false);
            for (int i = 0; i < 200; i++)
            {
                fluid.StepModel(0.02f, Time.time + 5f + i * 0.02f);
            }
            yield return null;

            Assert.IsFalse(fluid.IsPressureWarningActive, "Pressure warning should clear after hysteresis drop.");

            Dictionary<string, object> summary = fluid.BuildSessionResultsDictionary();
            Assert.IsTrue(summary.ContainsKey("max_intrarenal_pressure_mmhg"));
            Assert.IsTrue(summary.ContainsKey("time_above_pressure_threshold_s"));
            Assert.IsTrue(summary.ContainsKey("max_fluid_temperature_rise_k"));
            Assert.IsTrue(summary.ContainsKey("min_visibility"));
            Assert.IsTrue(summary.ContainsKey("mean_flow_ml_min"));
        }

        [UnityTest]
        public IEnumerator IrrigationParticleEffects_CapsBelow300AndStopsWhenPumpOff()
        {
            var pathGo = new GameObject("FxPath");
            spawned.Add(pathGo);
            var trunk = pathGo.AddComponent<CenterlinePath>();
            trunk.SetLocalPoints(new List<Vector3> { Vector3.zero, new Vector3(0f, 0f, 0.14f) });

            var netGo = new GameObject("FxNet");
            spawned.Add(netGo);
            var net = netGo.AddComponent<PathNetwork>();
            net.trunk = trunk;

            var scopeGo = new GameObject("FxScope");
            scopeGo.SetActive(false);
            spawned.Add(scopeGo);
            var scope = scopeGo.AddComponent<ScopeController>();
            scope.network = net;
            scope.path = trunk;
            scope.showDebugHud = false;
            scope.collisionEnabled = false;

            var kit = scopeGo.AddComponent<InstrumentKit>();
            kit.EnsureAccessories();

            var fluid = scopeGo.AddComponent<FluidSimulationManager>();
            fluid.settings = new FluidSettings { complianceM3PerPa = 1e-10f };
            var fx = scopeGo.AddComponent<IrrigationParticleEffects>();
            scopeGo.SetActive(true);
            yield return null;

            // Pump ON -> emission active, total live particles strictly <= 300
            kit.irrigation.SetPump(true);
            kit.irrigation.SetPressureCmH2O(120f);
            fluid.Visibility.AddDustM3(2e-8f); // produce temporary dust haze

            float endOn = Time.realtimeSinceStartup + 0.55f;
            int maxObserved = 0;
            while (Time.realtimeSinceStartup < endOn)
            {
                fluid.StepModel(0.02f, Time.time);
                if (fx.TotalLiveParticles > maxObserved) maxObserved = fx.TotalLiveParticles;
                Assert.LessOrEqual(fx.TotalLiveParticles, IrrigationParticleEffects.MaxTotalLiveParticles, "Particle count exceeded 300 cap.");
                yield return null;
            }
            Assert.Greater(maxObserved, 0, "Active irrigation pump should emit visible tip/drift particles.");
            Assert.Greater(fx.HazeAlpha, 0.01f, "Dust load should induce non-zero endoscope haze overlay.");
            Assert.IsFalse(fx.StreamParticleSystem.collision.enabled);
            Assert.IsFalse(fx.DriftParticleSystem.collision.enabled);
            Assert.LessOrEqual(fx.StreamParticleSystem.main.startSize.constant, 0.00025f, "Stream droplets should stay small in close endoscope view.");
            Assert.LessOrEqual(fx.DriftParticleSystem.main.startSize.constant, 0.00025f, "Drift specks should stay small in close endoscope view.");
            Assert.LessOrEqual(fx.StreamParticleSystem.GetComponent<ParticleSystemRenderer>().maxParticleSize, 0.05f);
            Assert.LessOrEqual(fx.DriftParticleSystem.GetComponent<ParticleSystemRenderer>().maxParticleSize, 0.05f);

            // Pump OFF -> stops and clears within 1.0 s
            kit.irrigation.SetPump(false);
            float endOff = Time.realtimeSinceStartup + 1.0f;
            while (Time.realtimeSinceStartup < endOff)
            {
                fluid.StepModel(0.02f, Time.time);
                yield return null;
            }
            Assert.AreEqual(0, fx.TotalLiveParticles, "All irrigation particles must stop/clear within 1 s when pump turns off.");
        }
    }
}
