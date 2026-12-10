using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Navigation;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace SurgiTwin.Tests.PlayMode
{
    public class InteractiveUxFixesTests
    {
        private readonly List<Object> cleanup = new List<Object>();
        private readonly List<InputDevice> disabledKeyboards = new List<InputDevice>();
        private Keyboard virtualKb;
        private InputSettings.BackgroundBehavior prevBg;
        private bool prevRunInBg;
#if UNITY_EDITOR
        private InputSettings.EditorInputBehaviorInPlayMode prevEditorInput;
#endif

        [SetUp]
        public void SetUp()
        {
            prevRunInBg = Application.runInBackground;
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
            virtualKb = InputSystem.AddDevice<Keyboard>("UxFixesTestKb");
            virtualKb.MakeCurrent();
            QueueKeys();
            if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);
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
            if (virtualKb != null && virtualKb.added) InputSystem.RemoveDevice(virtualKb);
            InputSystem.settings.backgroundBehavior = prevBg;
#if UNITY_EDITOR
            InputSystem.settings.editorInputBehaviorInPlayMode = prevEditorInput;
#endif
            Application.runInBackground = prevRunInBg;
            for (int i = cleanup.Count - 1; i >= 0; i--)
            {
                if (cleanup[i] != null) Object.DestroyImmediate(cleanup[i]);
            }
            cleanup.Clear();
            if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);
        }

        private void QueueKeys(params Key[] keys)
        {
            if (virtualKb == null || !virtualKb.added) return;
            InputSystem.QueueStateEvent(virtualKb, keys != null && keys.Length > 0 ? new KeyboardState(keys) : new KeyboardState());
        }

        [UnityTest]
        public IEnumerator VoxelGrid_BuildSmoothMesh_WarmCacheRunsFastWithLowFrameImpact()
        {
            GameObject prim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh src = Object.Instantiate(prim.GetComponent<MeshFilter>().sharedMesh);
            Object.DestroyImmediate(prim);
            Vector3[] verts = src.vertices;
            for (int i = 0; i < verts.Length; i++) verts[i] *= 0.010f;
            src.vertices = verts;
            src.RecalculateBounds();
            cleanup.Add(src);

            VoxelGrid grid = VoxelGrid.Voxelize(src, 27, 0f, out HashSet<int> filled);
            Mesh warmup = grid.BuildSmoothMesh(filled, Vector3.zero, "Warm");
            cleanup.Add(warmup);
            yield return null;

            var sw = Stopwatch.StartNew();
            Mesh m = grid.BuildSmoothMesh(filled, Vector3.zero, "Measured");
            sw.Stop();
            cleanup.Add(m);

            Debug.Log($"[UxSmoothBench] voxels={filled.Count} verts={m.vertexCount} rebuildMs={sw.Elapsed.TotalMilliseconds:F3}");
            Assert.Greater(m.vertexCount, 100);
            Assert.Less(sw.Elapsed.TotalMilliseconds, 15.0, "Scratch-array BuildSmoothMesh should complete rapidly.");
        }

        [UnityTest]
        public IEnumerator BasketCapture_MovesStoneOffStoneLayer_AndReleasesWhenWallCapsOpenLimitOrViaReleaseAll()
        {
            var fmGo = new GameObject("UxFragMgr");
            cleanup.Add(fmGo);
            var fm = fmGo.AddComponent<FragmentManager>();
            fm.showHud = false;
            fm.settings = new FragmentationSettings { effectiveGravity = 0f, refreshInterval = 0f };

            var pathGo = new GameObject("UxPath");
            cleanup.Add(pathGo);
            var path = pathGo.AddComponent<CenterlinePath>();
            path.SetLocalPoints(new List<Vector3> { Vector3.zero, new Vector3(0f, 0f, 0.14f) });

            var scopeGo = new GameObject("UxScope");
            scopeGo.SetActive(false);
            cleanup.Add(scopeGo);
            var scope = scopeGo.AddComponent<ScopeController>();
            scope.path = path;
            scope.startDepth = 0.05f;
            scope.showDebugHud = false;
            var basket = scopeGo.AddComponent<BasketController>();
            basket.scope = scope;
            basket.showPanel = false;
            scopeGo.SetActive(true);
            yield return null;

            // Spawn an unsplit stone on Stone layer (layer 7) directly inside cage and capture it
            GameObject prim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh sphereMesh = Object.Instantiate(prim.GetComponent<MeshFilter>().sharedMesh);
            Object.DestroyImmediate(prim);
            Vector3[] verts = sphereMesh.vertices;
            for (int i = 0; i < verts.Length; i++) verts[i] *= 0.0036f;
            sphereMesh.vertices = verts;
            sphereMesh.RecalculateBounds();
            cleanup.Add(sphereMesh);

            var stoneGo = new GameObject("UxTestStone");
            cleanup.Add(stoneGo);
            int stoneLayer = LayerMask.NameToLayer("Stone");
            stoneGo.layer = stoneLayer >= 0 ? stoneLayer : 0;
            stoneGo.transform.position = scope.tip.TransformPoint(basket.channelOffset) + scope.tip.forward * (basket.cageLength * 0.5f);
            stoneGo.AddComponent<MeshFilter>().sharedMesh = sphereMesh;
            stoneGo.AddComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            stoneGo.AddComponent<MeshCollider>().convex = true;
            var body = stoneGo.AddComponent<StoneBody>();
            body.smoothDisplay = false;
            yield return null;

            basket.SwapChannel();
            Assert.IsTrue(basket.IsBasketActive);

            float tEnd = Time.realtimeSinceStartup + 2.0f;
            while (basket.Openness < 0.7f && Time.realtimeSinceStartup < tEnd)
            {
                QueueKeys(Key.R);
                yield return null;
            }
            QueueKeys();
            yield return null;

            tEnd = Time.realtimeSinceStartup + 2.0f;
            while (basket.HeldCount == 0 && Time.realtimeSinceStartup < tEnd)
            {
                QueueKeys(Key.F);
                yield return null;
            }
            QueueKeys();
            yield return null;
            Assert.AreEqual(1, basket.HeldCount, "Stone should be gripped.");

            int fragLayer = LayerMask.NameToLayer("Fragment");
            if (fragLayer >= 0) Assert.AreEqual(fragLayer, body.gameObject.layer);

            float dBefore = scope.Depth;
            tEnd = Time.realtimeSinceStartup + 0.6f;
            while (scope.Depth <= dBefore + 0.002f && Time.realtimeSinceStartup < tEnd)
            {
                QueueKeys(Key.W);
                yield return null;
            }
            QueueKeys();
            Assert.Greater(scope.Depth, dBefore + 0.002f, "Scope should not freeze while carrying held stone.");

            basket.ReleaseAllHeld();
            yield return null;
            Assert.AreEqual(0, basket.HeldCount);
            Assert.IsFalse(basket.HasOversizedHeld);
        }
    }
}
