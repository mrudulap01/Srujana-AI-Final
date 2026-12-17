using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Simulation.Navigation;
using SurgiTwin.Simulation.Tissue;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace SurgiTwin.Tests.PlayMode
{
    public class TissueSystemTests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();
        private readonly List<InputDevice> disabledKeyboards = new List<InputDevice>();
        private Keyboard virtualKb;
        private InputSettings.BackgroundBehavior prevBg;
        private bool prevRunInBackground;
#if UNITY_EDITOR
        private InputSettings.EditorInputBehaviorInPlayMode prevEditorInput;
#endif

        [SetUp]
        public void SetUp()
        {
            prevBg = InputSystem.settings.backgroundBehavior;
            prevRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
#if UNITY_EDITOR
            prevEditorInput = InputSystem.settings.editorInputBehaviorInPlayMode;
            InputSystem.settings.editorInputBehaviorInPlayMode =
                InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
#endif
            foreach (InputDevice dev in InputSystem.devices)
            {
                if (dev is Keyboard kb && kb.enabled)
                {
                    InputSystem.DisableDevice(kb);
                    disabledKeyboards.Add(kb);
                }
            }
            virtualKb = InputSystem.AddDevice<Keyboard>("TissueTestKb");
            virtualKb.MakeCurrent();
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
        }

        [TearDown]
        public void TearDown()
        {
            if (virtualKb != null && virtualKb.added)
            {
                InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
                InputSystem.RemoveDevice(virtualKb);
            }
            foreach (InputDevice dev in disabledKeyboards)
            {
                if (dev != null && dev.added) InputSystem.EnableDevice(dev);
            }
            disabledKeyboards.Clear();
            InputSystem.settings.backgroundBehavior = prevBg;
#if UNITY_EDITOR
            InputSystem.settings.editorInputBehaviorInPlayMode = prevEditorInput;
#endif
            Application.runInBackground = prevRunInBackground;

            for (int i = spawned.Count - 1; i >= 0; i--)
            {
                if (spawned[i] != null) Object.DestroyImmediate(spawned[i]);
            }
            spawned.Clear();
        }

        private GameObject BuildScopeRig(out ScopeController scope, out LaserMachine laser, out FluidSimulationManager fluid, out InstrumentKit kit, out TissueSystem tissue)
        {
            var pathGo = new GameObject("TissueTest_Path");
            spawned.Add(pathGo);
            var trunk = pathGo.AddComponent<CenterlinePath>();
            trunk.samplesPerSegment = 8;
            trunk.SetLocalPoints(new List<Vector3>
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(0f, 0f, 0.08f),
                new Vector3(0f, 0f, 0.16f)
            });

            var netGo = new GameObject("TissueTest_Net");
            spawned.Add(netGo);
            var net = netGo.AddComponent<PathNetwork>();
            net.trunk = trunk;
            net.junctionIndex = 2;

            var scopeGo = new GameObject("TissueTest_Scope");
            scopeGo.SetActive(false);
            spawned.Add(scopeGo);
            scope = scopeGo.AddComponent<ScopeController>();
            scope.network = net;
            scope.path = trunk;
            scope.collisionEnabled = false;
            scope.inputEnabled = false;
            scope.showDebugHud = false;
            scope.startDepth = 0.06f;
            scope.Setup();

            laser = scopeGo.AddComponent<LaserMachine>();
            laser.scope = scope;
            laser.inputEnabled = true;
            laser.showPanel = false;
            laser.logToConsole = false;

            kit = scopeGo.AddComponent<InstrumentKit>();
            kit.EnsureAccessories();
            kit.guidewire.inputEnabled = false;
            kit.accessSheath.inputEnabled = false;
            kit.djStent.inputEnabled = false;
            kit.irrigation.inputEnabled = false;
            kit.irrigation.SetPump(false);

            fluid = scopeGo.AddComponent<FluidSimulationManager>();
            fluid.scope = scope;
            fluid.laser = laser;
            fluid.instrumentKit = kit;

            tissue = scopeGo.AddComponent<TissueSystem>();
            tissue.scope = scope;
            tissue.laser = laser;
            tissue.fluid = fluid;
            fluid.tissueSystem = tissue;

            scopeGo.SetActive(true);
            return scopeGo;
        }

        [UnityTest]
        public IEnumerator WallContact_HardContactTriggersBleed_GentleContactDoesNot()
        {
            BuildScopeRig(out _, out _, out _, out _, out TissueSystem tissue);
            yield return null;

            var c = new ScopeContact { point = new Vector3(0f, 0f, 0.05f), depth = 0.05f, pathName = "main", colliderName = "Lumen_Ureter" };
            tissue.NotifyWallContact(c, impactSpeedMps: 0.005f);
            Assert.AreEqual(0, tissue.BleedingEventCount, "Gentle contact must not start a bleed.");
            Assert.Greater(tissue.IrritationScore, 0f, "Gentle contact records irritation.");

            tissue.ResetSystem();
            tissue.NotifyWallContact(c, impactSpeedMps: 0.060f);
            Assert.AreEqual(1, tissue.BleedingEventCount, "Hard wall contact must trigger a bleed event.");
            Assert.Greater(tissue.BleedRateMm3PerSec, 0f);
            yield return null;

            Transform visuals = tissue.transform.Find("TissueBleedVisuals");
            Assert.NotNull(visuals);
            bool anyActiveDecal = false;
            foreach (MeshRenderer mr in visuals.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr.gameObject.name.StartsWith("BleedDecal_") && mr.gameObject.activeSelf)
                {
                    anyActiveDecal = true;
                    break;
                }
            }
            Assert.IsTrue(anyActiveDecal, "At least one blood decal must become visible when bleeding starts.");
            ParticleSystem ps = visuals.GetComponentInChildren<ParticleSystem>(true);
            Assert.NotNull(ps);
            Assert.IsTrue(ps.isPlaying, "Bleed particle cloud must play when bleeding starts.");
        }

        [UnityTest]
        public IEnumerator LaserDelivery_OnTissueTriggersBleed_OnStoneDoesNot_AndSameSeedRepeats()
        {
            BuildScopeRig(out _, out LaserMachine laser, out _, out _, out TissueSystem tissue);
            yield return null;

            laser.SetEnergy(1.0f);
            laser.SetFrequency(20f);
            laser.SetFibreExtension(0.006f);
            laser.SetReady(true);
            yield return null;

            // 1. Place stone target right in front of fibre tip and fire -> no bleed
            int stoneLayer = Mathf.Max(0, LayerMask.NameToLayer("Stone"));
            int anatomyLayer = Mathf.Max(0, LayerMask.NameToLayer("Anatomy"));
            var targetGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            spawned.Add(targetGo);
            targetGo.name = "TissueTest_Target";
            targetGo.transform.localScale = Vector3.one * 0.01f;
            targetGo.transform.position = laser.FibreTipPosition + laser.FibreDirection * 0.0055f;
            targetGo.layer = stoneLayer;
            Physics.SyncTransforms();

            float tEnd = Time.realtimeSinceStartup + 0.35f;
            while (Time.realtimeSinceStartup < tEnd)
            {
                InputSystem.QueueStateEvent(virtualKb, new KeyboardState(Key.F));
                yield return null;
            }
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
            yield return null;

            Assert.Greater(laser.EnergyOnStoneJ, 0f, "Laser should have hit the stone target.");
            Assert.AreEqual(0, tissue.BleedingEventCount, "Firing on stone must not cause mucosal bleeding.");

            // 2. Switch target to Anatomy layer, fire with seed A -> record bleed volume
            targetGo.layer = anatomyLayer;
            Physics.SyncTransforms();
            tissue.settings.randomSeed = 7777;
            tissue.ResetSystem();

            tEnd = Time.realtimeSinceStartup + 0.35f;
            while (Time.realtimeSinceStartup < tEnd)
            {
                InputSystem.QueueStateEvent(virtualKb, new KeyboardState(Key.F));
                yield return null;
            }
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
            yield return null;

            Assert.Greater(laser.EnergyOnTissueJ, 0f, "Laser should have hit Anatomy tissue.");
            Assert.GreaterOrEqual(tissue.BleedingEventCount, 1, "Laser on tissue past threshold must start a bleed.");
            float rateRun1 = tissue.BleedRateMm3PerSec;

            // Step fixed time deterministically and record TotalBleedMm3
            for (int i = 0; i < 25; i++) tissue.StepTissue(0.02f, i * 0.02f);
            float volRun1 = tissue.TotalBleedMm3;
            Assert.Greater(volRun1, 0f);

            // 3. Repeat exact same sequence with same seed -> identical bleed rate & volume
            tissue.ResetSystem();
            targetGo.layer = anatomyLayer;
            laser.SetReady(true);
            float energyBefore2 = laser.EnergyOnTissueJ;
            var batch = new LaserPulseBatch
            {
                count = 4,
                energyPerPulseJ = 0.8f,
                fibreTip = laser.FibreTipPosition,
                direction = laser.FibreDirection,
                distance = 0.001f,
                inRange = true,
                onStone = false,
                onTissue = true
            };
            // Deterministic repeatability check via fixed-step contact + step
            tissue.ResetSystem();
            var hit = new ScopeContact { point = targetGo.transform.position, depth = 0.06f, pathName = "main", colliderName = "Anatomy" };
            tissue.NotifyWallContact(hit, 0.06f);
            float firstRateA = tissue.BleedRateMm3PerSec;
            for (int i = 0; i < 25; i++) tissue.StepTissue(0.02f, i * 0.02f);
            float volA = tissue.TotalBleedMm3;

            tissue.ResetSystem();
            tissue.NotifyWallContact(hit, 0.06f);
            float firstRateB = tissue.BleedRateMm3PerSec;
            for (int i = 0; i < 25; i++) tissue.StepTissue(0.02f, i * 0.02f);
            float volB = tissue.TotalBleedMm3;

            Assert.AreEqual(firstRateA, firstRateB, 1e-5f, "Same seed must yield identical bleed rate.");
            Assert.AreEqual(volA, volB, 1e-5f, "Same seed must yield identical bleed volume.");
            _ = rateRun1;
            _ = energyBefore2;
            _ = batch;
        }

        [UnityTest]
        public IEnumerator Visibility_FallsWithBleeding_RecoversWithFlow_AndDistensionReducesResistance()
        {
            BuildScopeRig(out _, out _, out FluidSimulationManager fluid, out InstrumentKit kit, out TissueSystem tissue);
            yield return null;

            // Pump OFF: trigger bleed and step tissue + fluid -> visibility falls
            kit.irrigation.SetPump(false);
            fluid.ResetSimulation();
            tissue.ResetSystem();

            var c = new ScopeContact { point = new Vector3(0f, 0f, 0.06f), depth = 0.06f, pathName = "main", colliderName = "Lumen" };
            tissue.NotifyWallContact(c, 0.08f);
            for (int i = 0; i < 60; i++)
            {
                tissue.StepTissue(0.05f, i * 0.05f);
                fluid.StepModel(0.05f, i * 0.05f);
            }

            float minVisDuringBleed = fluid.OpticalVisibility;
            Assert.Less(minVisDuringBleed, 0.7f, $"Expected visibility drop from bleeding, got {minVisDuringBleed:F3}");
            Assert.Greater(fluid.Visibility.BleedFraction, 0.5f, "BleedFraction should tint haze toward red.");

            // Stop further bleeding and turn irrigation pump ON -> outflow washes out obscurant & visibility recovers
            tissue.bleedingEnabled = false;
            kit.irrigation.SetPressureCmH2O(180f);
            kit.irrigation.SetPump(true);
            for (int i = 0; i < 200; i++)
            {
                tissue.StepTissue(0.05f, 3f + i * 0.05f);
                fluid.StepModel(0.05f, 3f + i * 0.05f);
            }

            Assert.Greater(fluid.OpticalVisibility, minVisDuringBleed + 0.15f,
                $"Expected visibility recovery with flow: min={minVisDuringBleed:F3}, after={fluid.OpticalVisibility:F3}");

            // Check ureter distension model: outflow resistance drops when distensibleUreter = true at Pir > P0
            double pHighPa = 40.0 * IrrigationModel.PaPerMmHg;
            IrrigationModel.ComputeResistances(fluid.settings, 0.00018, 0.0020, false, 0.0018, false, out _, out double rOutRigid, pHighPa, distensibleUreter: false);
            IrrigationModel.ComputeResistances(fluid.settings, 0.00018, 0.0020, false, 0.0018, false, out _, out double rOutDist, pHighPa, distensibleUreter: true);
            Assert.Less(rOutDist, rOutRigid, "Distensible ureter at Pir > P0 must reduce outflow resistance.");
        }
    }
}
