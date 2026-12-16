using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Anatomy;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Simulation.Navigation;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace SurgiTwin.Tests.PlayMode
{
    public class Stage1FeaturesTests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();
        private readonly List<Mesh> cleanupMeshes = new List<Mesh>();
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
            virtualKb = InputSystem.AddDevice<Keyboard>("Stage1TestKb");
            virtualKb.MakeCurrent();
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
            if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);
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
            for (int i = cleanupMeshes.Count - 1; i >= 0; i--)
            {
                if (cleanupMeshes[i] != null) Object.DestroyImmediate(cleanupMeshes[i]);
            }
            cleanupMeshes.Clear();
            LumenGuard.Current = null;
            if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);
        }

        private GameObject BuildStraightScopeRig(out ScopeController scope, out PathNetwork net)
        {
            var pathGo = new GameObject("Stage1_TrunkPath");
            spawned.Add(pathGo);
            var trunk = pathGo.AddComponent<CenterlinePath>();
            trunk.samplesPerSegment = 8;
            trunk.SetLocalPoints(new List<Vector3>
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(0f, 0f, 0.08f),
                new Vector3(0f, 0f, 0.16f)
            });

            var netGo = new GameObject("Stage1_PathNetwork");
            spawned.Add(netGo);
            net = netGo.AddComponent<PathNetwork>();
            net.trunk = trunk;
            net.junctionIndex = 2;

            var scopeGo = new GameObject("Stage1_Scope");
            scopeGo.SetActive(false);
            spawned.Add(scopeGo);
            scope = scopeGo.AddComponent<ScopeController>();
            scope.network = net;
            scope.path = trunk;
            scope.collisionEnabled = false;
            scope.showDebugHud = false;
            scope.startDepth = 0.06f;
            scope.Setup();
            scopeGo.SetActive(true);
            return scopeGo;
        }

        [UnityTest]
        public IEnumerator FlowCarry_ZeroFlowNoPush_PositiveFlowPushesTowardOpening()
        {
            var fmGo = new GameObject("Stage1_FragMgr");
            spawned.Add(fmGo);
            var fm = fmGo.AddComponent<FragmentManager>();
            fm.showHud = false;
            fm.fragmentsFollowFlow = true;
            fm.settings.effectiveGravity = 0f; // isolate irrigation flow effect

            GameObject scopeGo = BuildStraightScopeRig(out ScopeController scope, out _);
            var kit = scopeGo.AddComponent<InstrumentKit>();
            kit.EnsureAccessories();
            kit.irrigation.inputEnabled = false;
            kit.irrigation.SetPump(false);

            var fluid = scopeGo.AddComponent<FluidSimulationManager>();
            fluid.scope = scope;
            fluid.instrumentKit = kit;
            fluid.ResolveDependencies();
            fluid.ResetSimulation();

            // Create a loose fragment ahead of ureter opening along +Z trunk
            var prim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh sphereMesh = Object.Instantiate(prim.GetComponent<MeshFilter>().sharedMesh);
            cleanupMeshes.Add(sphereMesh);
            Object.DestroyImmediate(prim);

            Vector3[] verts = sphereMesh.vertices;
            for (int i = 0; i < verts.Length; i++) verts[i] *= 0.002f;
            sphereMesh.vertices = verts;
            sphereMesh.RecalculateBounds();

            var fragGo = new GameObject("Stage1_TestFrag");
            fragGo.layer = Mathf.Max(0, LayerMask.NameToLayer("Fragment"));
            fragGo.transform.position = new Vector3(0f, 0f, 0.10f);
            spawned.Add(fragGo);
            fragGo.AddComponent<MeshFilter>().sharedMesh = sphereMesh;
            fragGo.AddComponent<MeshRenderer>();
            var col = fragGo.AddComponent<MeshCollider>();
            col.convex = true;
            col.sharedMesh = sphereMesh;
            var rb = fragGo.AddComponent<Rigidbody>();
            rb.useGravity = false;
            rb.linearDamping = 40f;
            var body = fragGo.AddComponent<StoneBody>();
            body.isFragment = true;
            yield return null;
            body.isFragment = true; // ensure fragment flag after Start()

            // Wait with pump OFF so Q == 0
            for (int i = 0; i < 10; i++) yield return new WaitForFixedUpdate();
            Vector3 startPos = fragGo.transform.position;
            for (int i = 0; i < 25; i++) yield return new WaitForFixedUpdate();
            float driftZeroFlow = Mathf.Abs(fragGo.transform.position.z - startPos.z);
            Assert.Less(driftZeroFlow, 1e-4f, $"Expected zero drift when Q=0, got {driftZeroFlow} m.");

            // Turn pump ON -> Q > 0 pushes fragment backward (-Z, toward ureter opening at z=0)
            kit.irrigation.SetPressureCmH2O(180f);
            kit.irrigation.SetPump(true);
            for (int i = 0; i < 65; i++) yield return new WaitForFixedUpdate();

            Assert.Greater(fluid.CurrentFlowMlMin, 0.5f, "Irrigation flow Q should be > 0 when pump is ON.");
            float zAfterFlow = fragGo.transform.position.z;
            Assert.Less(zAfterFlow, startPos.z - 0.0002f,
                $"Positive flow Q should drift fragment toward ureter opening (z=0): before={startPos.z:F5}, after={zAfterFlow:F5}");
        }

        [UnityTest]
        public IEnumerator ChannelDeflection_Fibre550ReducesMaxBendBelowEmptyChannel()
        {
            GameObject scopeGo = BuildStraightScopeRig(out ScopeController scope, out _);
            scope.limitDeflectionByChannel = true;
            scope.maxArticulation = 180f;
            scope.articulationSpeed = 720f;

            var laser = scopeGo.AddComponent<LaserMachine>();
            laser.scope = scope;
            laser.inputEnabled = false;
            laser.showPanel = false;
            laser.fibreInChannel = false;

            var basket = scopeGo.AddComponent<BasketController>();
            basket.scope = scope;
            basket.laser = laser;
            basket.inputEnabled = false;
            basket.showPanel = false;
            yield return null;

            float emptyMax = scope.EffectiveMaxArticulation;
            Assert.AreEqual(180f, emptyMax, 0.01f);

            laser.fibreInChannel = true;
            laser.settings.fibreDiameterUm = 273f;
            float max273 = scope.EffectiveMaxArticulation;
            Assert.AreEqual(170f, max273, 0.01f);

            laser.settings.fibreDiameterUm = 550f;
            float max550 = scope.EffectiveMaxArticulation;
            Assert.AreEqual(150f, max550, 0.01f);
            Assert.Less(max550, emptyMax);

            // Drive UpArrow for 0.5 s and assert actual tip bend is clamped at 150 deg (not 180 deg)
            float tEnd = Time.realtimeSinceStartup + 0.5f;
            while (Time.realtimeSinceStartup < tEnd)
            {
                InputSystem.QueueStateEvent(virtualKb, new KeyboardState(Key.UpArrow));
                yield return null;
            }
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
            yield return null;

            Assert.LessOrEqual(scope.Articulation, max550 + 0.05f,
                $"Scope bend {scope.Articulation:F1} deg exceeded 550 um limit {max550:F1} deg.");
            Assert.Greater(scope.Articulation, 140f, "Scope should have reached near the clamped 150 deg limit.");
        }

        [UnityTest]
        public IEnumerator SheathAndStent_PlaceImmediateLogicalStateWhileVisualAnimates()
        {
            GameObject scopeGo = BuildStraightScopeRig(out ScopeController scope, out _);
            var sheath = scopeGo.AddComponent<AccessSheathController>();
            sheath.scope = scope;
            sheath.inputEnabled = false;
            sheath.animate = true;
            sheath.settings.sheathSlideDurationS = 1.5f;

            var stent = scopeGo.AddComponent<DJStentController>();
            stent.scope = scope;
            stent.inputEnabled = false;
            stent.animate = true;
            stent.settings.stentGrowDurationS = 2.0f;
            yield return null;

            int sheathEvents = 0;
            sheath.AccessoryPlaced += _ => sheathEvents++;
            Assert.IsTrue(sheath.Place());
            Assert.AreEqual(1, sheathEvents, "Sheath AccessoryPlaced event must fire immediately.");

            // Next frame: logical state is already true while slide animation is still in progress
            yield return null;
            Assert.IsTrue(sheath.IsPlaced, "Sheath logical IsPlaced must be true on the next frame.");
            Assert.Less(sheath.VisualProgress, 0.9f,
                $"Sheath visual should still be animating (< 0.9) on next frame, got {sheath.VisualProgress:F3}");

            Assert.IsTrue(stent.Place());
            yield return null;
            Assert.IsTrue(stent.IsPlaced, "DJ stent logical IsPlaced must be true on the next frame.");
            Assert.Less(stent.VisualProgress, 0.9f,
                $"Stent visual should still be animating (< 0.9) on next frame, got {stent.VisualProgress:F3}");
        }
    }
}
