using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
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
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace SurgiTwin.Tests.PlayMode
{
    public class Phase6StressAndPhysicsTests
    {
        private readonly List<Object> cleanupObjects = new List<Object>();
        private readonly List<InputDevice> disabledKeyboards = new List<InputDevice>();
        private Keyboard virtualKeyboard;
        private InputSettings.BackgroundBehavior prevBg;
        private bool prevRunInBackground;
#if UNITY_EDITOR
        private InputSettings.EditorInputBehaviorInPlayMode prevEditorInput;
#endif

        [SetUp]
        public void SetUp()
        {
            prevRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            prevBg = InputSystem.settings.backgroundBehavior;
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
            virtualKeyboard = InputSystem.AddDevice<Keyboard>("Phase6TestKb");
            virtualKeyboard.MakeCurrent();
            QueueKeys();

            if (FragmentManager.Existing != null)
            {
                Object.DestroyImmediate(FragmentManager.Existing.gameObject);
            }
        }

        [TearDown]
        public void TearDown()
        {
            QueueKeys();
            foreach (InputDevice dev in disabledKeyboards)
            {
                if (dev != null && dev.added) InputSystem.EnableDevice(dev);
            }
            disabledKeyboards.Clear();
            if (virtualKeyboard != null && virtualKeyboard.added) InputSystem.RemoveDevice(virtualKeyboard);

            InputSystem.settings.backgroundBehavior = prevBg;
#if UNITY_EDITOR
            InputSystem.settings.editorInputBehaviorInPlayMode = prevEditorInput;
#endif
            Application.runInBackground = prevRunInBackground;

            for (int i = cleanupObjects.Count - 1; i >= 0; i--)
            {
                if (cleanupObjects[i] != null) Object.DestroyImmediate(cleanupObjects[i]);
            }
            cleanupObjects.Clear();
            if (FragmentManager.Existing != null)
            {
                Object.DestroyImmediate(FragmentManager.Existing.gameObject);
            }
        }

        private void QueueKeys(params Key[] keys)
        {
            if (virtualKeyboard == null || !virtualKeyboard.added) return;
            var state = keys != null && keys.Length > 0 ? new KeyboardState(keys) : new KeyboardState();
            InputSystem.QueueStateEvent(virtualKeyboard, state);
        }

        private CenterlinePath CreateStraightPath(float lengthM = 0.14f)
        {
            var pathGo = new GameObject("Phase6Path");
            cleanupObjects.Add(pathGo);
            var cp = pathGo.AddComponent<CenterlinePath>();
            cp.SetLocalPoints(new List<Vector3>
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(0f, 0f, lengthM)
            });
            return cp;
        }

        private GameObject CreateScopeWithPusher(CenterlinePath path, float startDepthM, out ScopeController scope)
        {
            var go = new GameObject("ScopeRigPhase6");
            go.SetActive(false);
            cleanupObjects.Add(go);
            go.layer = Mathf.Max(0, LayerMask.NameToLayer("Scope"));

            go.AddComponent<MeshFilter>();
            go.AddComponent<MeshRenderer>();
            var shaft = go.AddComponent<ScopeShaftMesh>();

            var tipGo = new GameObject("Tip");
            tipGo.transform.SetParent(go.transform, false);

            scope = go.AddComponent<ScopeController>();
            scope.tip = tipGo.transform;
            scope.shaft = shaft;
            scope.path = path;
            scope.startDepth = startDepthM;
            scope.minDepth = 0f;
            scope.advanceSpeed = 0.12f;
            scope.showDebugHud = false;
            scope.collisionEnabled = true;
            scope.collisionMask = LayerMask.GetMask("Anatomy", "Stone");

            var pusher = go.AddComponent<FragmentPusher>();
            pusher.pushingEnabled = true;

            go.SetActive(true);
            return go;
        }

        private Mesh MakeSphereMesh(float radiusM)
        {
            GameObject prim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh m = Object.Instantiate(prim.GetComponent<MeshFilter>().sharedMesh);
            Object.DestroyImmediate(prim);
            float diam = radiusM * 2f;
            Vector3[] verts = m.vertices;
            for (int i = 0; i < verts.Length; i++) verts[i] *= diam;
            m.vertices = verts;
            m.RecalculateBounds();
            cleanupObjects.Add(m);
            return m;
        }

        private StoneBody SpawnDynamicFragment(VoxelGrid grid, HashSet<int> voxelSubset, Vector3 posWorld, Material mat)
        {
            var fm = FragmentManager.Instance;
            var go = new GameObject("TestFrag_" + fm.NextSerial());
            cleanupObjects.Add(go);
            go.transform.position = posWorld;
            int fragLayer = LayerMask.NameToLayer("Fragment");
            go.layer = fragLayer >= 0 ? fragLayer : 0;

            go.AddComponent<MeshFilter>();
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            go.AddComponent<MeshCollider>().convex = true;

            Rigidbody rb = go.AddComponent<Rigidbody>();
            rb.useGravity = false;
            rb.sleepThreshold = 1e-9f;
            rb.linearDamping = fm.settings.linearDamping;
            rb.angularDamping = fm.settings.angularDamping;
            rb.maxDepenetrationVelocity = 0.02f;

            StoneBody body = go.AddComponent<StoneBody>();
            body.InitFragment(grid, new HashSet<int>(voxelSubset), Vector3.zero, "TestStone", 800f, new System.Random(123));
            return body;
        }

        [UnityTest]
        public IEnumerator FragmentPusher_DisplacesFragmentInPath_ScopeReachesTargetDepth()
        {
            var fmGo = new GameObject("FM_PusherTest");
            cleanupObjects.Add(fmGo);
            var fm = fmGo.AddComponent<FragmentManager>();
            fm.showHud = false;
            fm.settings = new FragmentationSettings { effectiveGravity = 0f };

            Material mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            cleanupObjects.Add(mat);

            CenterlinePath path = CreateStraightPath(0.14f);
            CreateScopeWithPusher(path, 0.020f, out ScopeController scope);

            Mesh sphere = MakeSphereMesh(0.0014f);
            VoxelGrid grid = VoxelGrid.Voxelize(sphere, 12, 0f, out HashSet<int> filled);
            Vector3 initialPos = new Vector3(0.0005f, 0f, 0.055f);
            StoneBody frag = SpawnDynamicFragment(grid, filled, initialPos, mat);

            yield return null;
            yield return new WaitForFixedUpdate();

            float tEnd = Time.realtimeSinceStartup + 2.5f;
            while (scope.Depth < 0.080f && Time.realtimeSinceStartup < tEnd)
            {
                QueueKeys(Key.W);
                yield return new WaitForFixedUpdate();
            }
            QueueKeys();
            yield return new WaitForFixedUpdate();

            float displacement = Vector3.Distance(frag.transform.position, initialPos);
            Debug.Log($"[Phase6Pusher] scopeDepth={scope.Depth:F4} fragDisplacement={displacement:F4}");
            Assert.That(scope.Depth, Is.GreaterThanOrEqualTo(0.075f), "Scope must not be blocked by fragment.");
            Assert.That(displacement, Is.GreaterThanOrEqualTo(0.001f), "Fragment in scope path should be displaced >= 1 mm.");
        }

        [UnityTest]
        public IEnumerator StressTest_120Fragments_CompletesAndLogsTiming_AndOverflowCapsCount()
        {
            var fmGo = new GameObject("FM_StressTest");
            cleanupObjects.Add(fmGo);
            var fm = fmGo.AddComponent<FragmentManager>();
            fm.showHud = false;
            fm.maxFragments = 150;
            fm.settings = new FragmentationSettings { effectiveGravity = 4.9f, linearDamping = 40f };

            Material mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            cleanupObjects.Add(mat);

            CenterlinePath path = CreateStraightPath(0.14f);
            GameObject scopeGo = CreateScopeWithPusher(path, 0.02f, out ScopeController scope);
            var fluid = scopeGo.AddComponent<FluidSimulationManager>();
            fluid.ResolveDependencies();

            Mesh sphere = MakeSphereMesh(0.0011f);
            VoxelGrid grid = VoxelGrid.Voxelize(sphere, 10, 0f, out HashSet<int> filled);

            for (int i = 0; i < 120; i++)
            {
                int ix = i % 5;
                int iy = (i / 5) % 4;
                int iz = i / 20;
                Vector3 p = new Vector3((ix - 2) * 0.004f, (iy - 1.5f) * 0.004f, 0.03f + iz * 0.005f);
                SpawnDynamicFragment(grid, filled, p, mat);
            }

            Assert.AreEqual(120, fm.FragmentCount, "Expected 120 active fragments in stress scene.");

            for (int w = 0; w < 10; w++) yield return null;

            const int sampleFrames = 150;
            var frameTimesMs = new double[sampleFrames];
            var sw = Stopwatch.StartNew();
            long prevTicks = sw.ElapsedTicks;

            for (int f = 0; f < sampleFrames; f++)
            {
                QueueKeys((f % 40) < 20 ? Key.W : Key.S);
                yield return null;
                long now = sw.ElapsedTicks;
                frameTimesMs[f] = (now - prevTicks) * 1000.0 / Stopwatch.Frequency;
                prevTicks = now;
            }
            sw.Stop();
            QueueKeys();

            double sum = 0.0;
            for (int i = 0; i < sampleFrames; i++) sum += frameTimesMs[i];
            double avgMs = sum / sampleFrames;
            Array.Sort(frameTimesMs);
            double p95Ms = frameTimesMs[(int)(sampleFrames * 0.95) - 1];

            Debug.Log($"[Phase6Stress] frames={sampleFrames} fragments=120 avgMs={avgMs:F3} p95Ms={p95Ms:F3} (headless script+physics only)");
            Assert.That(avgMs, Is.LessThan(50.0), "Unexpectedly slow script+physics frame time in 120-fragment test.");

            // Test maxFragments overflow + mass conservation: 3mm stone (> largeStoneVolumeMm3=30) splits into 3 pieces, capped at 2
            foreach (StoneBody b in new List<StoneBody>(fm.Bodies))
            {
                if (b != null) Object.DestroyImmediate(b.gameObject);
            }
            Object.DestroyImmediate(fmGo);
            yield return null;

            var fmCapGo = new GameObject("FM_CapTest");
            cleanupObjects.Add(fmCapGo);
            var fmCap = fmCapGo.AddComponent<FragmentManager>();
            fmCap.showHud = false;
            fmCap.maxFragments = 2;
            fmCap.settings = new FragmentationSettings
            {
                voxelsAcrossLongestAxis = 18,
                referenceHu = 1000f,
                minHardness = 1f,
                maxHardness = 1f,
                ablationMm3PerJoule = 0.05f,
                splitEnergyJ = 0.25f,
                splitReferenceVolumeMm3 = 10f,
                largeStoneVolumeMm3 = 30f,
                minFragmentVoxels = 1,
                minFragmentVolumeMm3 = 0.01f,
                refreshInterval = 0f,
                effectiveGravity = 0f
            };

            Mesh parentSphere = MakeSphereMesh(0.003f);
            var stoneGo = new GameObject("OverflowParentStone");
            cleanupObjects.Add(stoneGo);
            int stoneLayer = LayerMask.NameToLayer("Stone");
            stoneGo.layer = stoneLayer >= 0 ? stoneLayer : 0;
            stoneGo.AddComponent<MeshFilter>().sharedMesh = parentSphere;
            stoneGo.AddComponent<MeshRenderer>().sharedMaterial = mat;
            stoneGo.AddComponent<MeshCollider>().sharedMesh = parentSphere;
            var info = stoneGo.AddComponent<StoneInfo>();
            info.stoneId = "OverflowStone";
            info.meanHu = 1000f;
            info.meshVolumeMm3 = (4f / 3f) * Mathf.PI * 27f;
            var parentStone = stoneGo.AddComponent<StoneBody>();

            yield return null;
            Assert.That(fmCap.InitialVolumeMm3, Is.GreaterThan(0.0));

            parentStone.ReceivePulses(8, 1.0f, stoneGo.transform.position + Vector3.back * 0.003f);
            yield return null;
            yield return null;

            Assert.That(fmCap.FragmentCount, Is.LessThanOrEqualTo(2), "FragmentCount must never exceed maxFragments.");
            Assert.That(fmCap.DustVolumeMm3, Is.GreaterThan(0.0), "Overflow fragments must be converted into dust.");

            double accounted = fmCap.ResidualVolumeMm3 + fmCap.DustVolumeMm3 + fmCap.RetrievedVolumeMm3;
            double relErrPct = Math.Abs(accounted - fmCap.InitialVolumeMm3) / fmCap.InitialVolumeMm3 * 100.0;
            Debug.Log($"[Phase6Overflow] frags={fmCap.FragmentCount} init={fmCap.InitialVolumeMm3:F3} accounted={accounted:F3} dust={fmCap.DustVolumeMm3:F3} relErrPct={relErrPct:F5}");
            Assert.That(relErrPct, Is.LessThanOrEqualTo(0.01), "Mass conservation error exceeded 0.01% on cap overflow.");
        }

        [UnityTest]
        public IEnumerator SessionCleanup_DestroysAllRuntimeMeshesAndMaterialsCreatedBySimulation()
        {
            GameObject warmPrim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.DestroyImmediate(warmPrim);
            yield return Resources.UnloadUnusedAssets();
            GC.Collect();
            yield return null;

            var baselineMeshes = new HashSet<int>();
            foreach (Mesh m in Resources.FindObjectsOfTypeAll<Mesh>()) baselineMeshes.Add(m.GetInstanceID());

            var baselineMaterials = new HashSet<int>();
            foreach (Material mat in Resources.FindObjectsOfTypeAll<Material>()) baselineMaterials.Add(mat.GetInstanceID());

            var sessionRoot = new GameObject("Phase6MemorySession");
            var fmGo = new GameObject("FM_MemTest");
            var fm = fmGo.AddComponent<FragmentManager>();
            fm.showHud = false;
            fm.settings = new FragmentationSettings
            {
                voxelsAcrossLongestAxis = 14,
                splitEnergyJ = 0.25f,
                largeStoneVolumeMm3 = 5f,
                minFragmentVoxels = 1,
                minFragmentVolumeMm3 = 0.01f,
                refreshInterval = 0f,
                effectiveGravity = 0f
            };

            var pathGo = new GameObject("MemTestPath");
            pathGo.transform.SetParent(sessionRoot.transform, false);
            var cp = pathGo.AddComponent<CenterlinePath>();
            cp.SetLocalPoints(new List<Vector3> { Vector3.zero, new Vector3(0f, 0f, 0.14f) });

            var scopeGo = new GameObject("ScopeMemTest");
            scopeGo.SetActive(false);
            scopeGo.transform.SetParent(sessionRoot.transform, false);
            scopeGo.AddComponent<MeshFilter>();
            scopeGo.AddComponent<MeshRenderer>(); // null material -> ScopeShaftMesh creates runtime material
            var shaft = scopeGo.AddComponent<ScopeShaftMesh>();
            var tipGo = new GameObject("Tip");
            tipGo.transform.SetParent(scopeGo.transform, false);

            var scope = scopeGo.AddComponent<ScopeController>();
            scope.tip = tipGo.transform;
            scope.shaft = shaft;
            scope.path = cp;
            scope.startDepth = 0.05f;
            scope.inputEnabled = false;
            scope.showDebugHud = false;
            scope.collisionEnabled = false;

            var laser = scopeGo.AddComponent<LaserMachine>();
            laser.scope = scope;
            laser.inputEnabled = false;
            laser.showPanel = false;

            var basket = scopeGo.AddComponent<BasketController>();
            basket.scope = scope;
            basket.laser = laser;
            basket.inputEnabled = false;
            basket.showPanel = false;

            var kit = scopeGo.AddComponent<InstrumentKit>();
            kit.EnsureAccessories();
            kit.guidewire.inputEnabled = false;
            kit.accessSheath.inputEnabled = false;
            kit.djStent.inputEnabled = false;
            kit.irrigation.inputEnabled = false;

            var fluid = scopeGo.AddComponent<FluidSimulationManager>();
            fluid.ResolveDependencies();
            var pusher = scopeGo.AddComponent<FragmentPusher>();
            pusher.ResolveDependencies();
            scopeGo.SetActive(true);

            GameObject prim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh stoneMesh = Object.Instantiate(prim.GetComponent<MeshFilter>().sharedMesh);
            Object.DestroyImmediate(prim);
            Vector3[] verts = stoneMesh.vertices;
            for (int i = 0; i < verts.Length; i++) verts[i] *= 0.004f;
            stoneMesh.vertices = verts;
            stoneMesh.RecalculateBounds();

            var sharedStoneMat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            var stoneGo = new GameObject("MemTestStone");
            stoneGo.transform.SetParent(sessionRoot.transform, false);
            stoneGo.AddComponent<MeshFilter>().sharedMesh = stoneMesh;
            stoneGo.AddComponent<MeshRenderer>().sharedMaterial = sharedStoneMat;
            stoneGo.AddComponent<MeshCollider>().sharedMesh = stoneMesh;
            var stoneBody = stoneGo.AddComponent<StoneBody>();
            stoneBody.smoothDisplay = true;

            yield return null;
            kit.accessSheath.Place();
            kit.djStent.Place();
            stoneBody.ReceivePulses(8, 1.0f, stoneBody.transform.position + Vector3.back * 0.002f);
            yield return null;
            yield return null;

            // Tear down session cleanly
            Object.Destroy(sessionRoot);
            Object.Destroy(fmGo);
            Object.Destroy(stoneMesh);
            Object.Destroy(sharedStoneMat);

            yield return null;
            yield return null;
            yield return Resources.UnloadUnusedAssets();
            GC.Collect();
            yield return null;

            var leakedMeshes = new List<string>();
            foreach (Mesh m in Resources.FindObjectsOfTypeAll<Mesh>())
            {
                if (!baselineMeshes.Contains(m.GetInstanceID()))
                {
                    leakedMeshes.Add(m.name);
                    Object.DestroyImmediate(m);
                }
            }

            var leakedMaterials = new List<string>();
            foreach (Material mat in Resources.FindObjectsOfTypeAll<Material>())
            {
                if (!baselineMaterials.Contains(mat.GetInstanceID()))
                {
                    leakedMaterials.Add(mat.name);
                    Object.DestroyImmediate(mat);
                }
            }

            Debug.Log($"[Phase6Memory] leakedMeshes={leakedMeshes.Count} [{string.Join(", ", leakedMeshes)}] leakedMaterials={leakedMaterials.Count} [{string.Join(", ", leakedMaterials)}]");
            Assert.AreEqual(0, leakedMeshes.Count, "Runtime Meshes leaked after clearing session: " + string.Join(", ", leakedMeshes));
            Assert.AreEqual(0, leakedMaterials.Count, "Runtime Materials leaked after clearing session: " + string.Join(", ", leakedMaterials));
        }
    }
}
