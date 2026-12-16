using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using SurgiTwin.Simulation.Basket;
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
    /// <summary>
    /// Phase 1 PlayMode reliability tests (T1-T7) exercising hand-like keyboard input
    /// against BasketController and StoneBody.
    /// </summary>
    public class BasketReliabilityTests
    {
        private readonly List<GameObject> spawnedObjects = new List<GameObject>();
        private readonly List<InputDevice> disabledKeyboards = new List<InputDevice>();
        private Keyboard virtualKeyboard;
        private InputSettings.BackgroundBehavior prevBgBehavior;
        private bool prevRunInBackground;
#if UNITY_EDITOR
        private InputSettings.EditorInputBehaviorInPlayMode prevEditorInput;
#endif

        private ScopeController scope;
        private BasketController basket;
        private LaserMachine laser;

        [SetUp]
        public void SetUp()
        {
            if (FragmentManager.Existing != null)
            {
                UnityEngine.Object.DestroyImmediate(FragmentManager.Existing.gameObject);
            }

            prevRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            prevBgBehavior = InputSystem.settings.backgroundBehavior;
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
            virtualKeyboard = InputSystem.AddDevice<Keyboard>("BasketTestKeyboard");
            virtualKeyboard.MakeCurrent();
            QueueKeys();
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
            if (virtualKeyboard != null && virtualKeyboard.added)
            {
                InputSystem.RemoveDevice(virtualKeyboard);
            }

            InputSystem.settings.backgroundBehavior = prevBgBehavior;
#if UNITY_EDITOR
            InputSystem.settings.editorInputBehaviorInPlayMode = prevEditorInput;
#endif
            Application.runInBackground = prevRunInBackground;

            for (int i = spawnedObjects.Count - 1; i >= 0; i--)
            {
                if (spawnedObjects[i] != null) UnityEngine.Object.DestroyImmediate(spawnedObjects[i]);
            }
            spawnedObjects.Clear();

            if (FragmentManager.Existing != null)
            {
                UnityEngine.Object.DestroyImmediate(FragmentManager.Existing.gameObject);
            }
        }

        private void QueueKeys(params Key[] keys)
        {
            if (virtualKeyboard == null || !virtualKeyboard.added) return;
            var state = keys != null && keys.Length > 0 ? new KeyboardState(keys) : new KeyboardState();
            InputSystem.QueueStateEvent(virtualKeyboard, state);
        }

        private IEnumerator BuildScopeAndActivateBasket()
        {
            var fmGo = new GameObject("TestFragmentManager");
            spawnedObjects.Add(fmGo);
            fmGo.AddComponent<FragmentManager>().showHud = false;

            var pathGo = new GameObject("TestPath");
            spawnedObjects.Add(pathGo);
            var path = pathGo.AddComponent<CenterlinePath>();
            path.SetLocalPoints(new List<Vector3>
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(0f, 0f, 0.15f)
            });

            var netGo = new GameObject("TestPathNetwork");
            spawnedObjects.Add(netGo);
            var net = netGo.AddComponent<PathNetwork>();
            net.trunk = path;

            var scopeGo = new GameObject("TestScope");
            scopeGo.SetActive(false);
            spawnedObjects.Add(scopeGo);
            scopeGo.layer = Mathf.Max(0, LayerMask.NameToLayer("Scope"));
            scope = scopeGo.AddComponent<ScopeController>();
            scope.network = net;
            scope.path = path;
            scope.startDepth = 0.05f;
            scope.minDepth = 0f;
            scope.showDebugHud = false;
            scope.collisionEnabled = false;

            laser = scopeGo.AddComponent<LaserMachine>();
            laser.scope = scope;
            laser.showPanel = false;

            basket = scopeGo.AddComponent<BasketController>();
            basket.scope = scope;
            basket.laser = laser;
            basket.showPanel = false;
            scopeGo.SetActive(true);

            yield return null;
            yield return null;
            Assert.GreaterOrEqual(scope.Depth, 0.045f, "Test scope should start at ~5 cm depth.");

            for (int tries = 0; tries < 5 && !basket.IsBasketActive; tries++)
            {
                QueueKeys(Key.B);
                yield return null;
                QueueKeys();
                yield return null;
            }
            Assert.IsTrue(basket.IsBasketActive, "Expected Key.B to swap basket into working channel.");
        }

        private StoneBody SpawnVoxelStone(Vector3 worldPos, Vector3 scaleM, bool addWallNearby = false, float wallOffsetX = 0f)
        {
            GameObject prim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            prim.transform.localScale = scaleM;
            Mesh rawMesh = prim.GetComponent<MeshFilter>().sharedMesh;
            Mesh scaledMesh = UnityEngine.Object.Instantiate(rawMesh);
            Vector3[] verts = scaledMesh.vertices;
            for (int i = 0; i < verts.Length; i++)
            {
                verts[i] = Vector3.Scale(verts[i], scaleM);
            }
            scaledMesh.vertices = verts;
            scaledMesh.RecalculateBounds();
            UnityEngine.Object.DestroyImmediate(prim);

            var go = new GameObject($"TestPiece_{spawnedObjects.Count}");
            spawnedObjects.Add(go);
            int fragLayer = LayerMask.NameToLayer("Fragment");
            go.layer = fragLayer >= 0 ? fragLayer : Mathf.Max(0, LayerMask.NameToLayer("Stone"));
            go.transform.position = worldPos;

            go.AddComponent<MeshFilter>().sharedMesh = scaledMesh;
            var mat = new Material(Shader.Find("Standard") ?? Shader.Find("Universal Render Pipeline/Lit"));
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            go.AddComponent<MeshCollider>().convex = true;

            var info = go.AddComponent<StoneInfo>();
            info.stoneId = go.name;
            info.meshVolumeMm3 = (4f / 3f) * Mathf.PI * (scaleM.x * 500f) * (scaleM.y * 500f) * (scaleM.z * 500f);

            var sb = go.AddComponent<StoneBody>();

            if (addWallNearby)
            {
                GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                spawnedObjects.Add(wall);
                wall.name = "TestAnatomyWall";
                int anatLayer = LayerMask.NameToLayer("Anatomy");
                wall.layer = anatLayer >= 0 ? anatLayer : 0;
                wall.transform.position = new Vector3(wallOffsetX, worldPos.y, worldPos.z);
                wall.transform.localScale = new Vector3(0.001f, 0.020f, 0.040f);
            }

            return sb;
        }

        private Vector3 CagePoint(float u, float radialX = 0f, float radialY = 0f)
        {
            Vector3 origin = scope.tip.TransformPoint(basket.channelOffset);
            Vector3 dir = scope.tip.forward;
            Vector3 right = scope.tip.right;
            Vector3 up = scope.tip.up;
            return origin + dir * (basket.Extension + u * basket.cageLength) + right * radialX + up * radialY;
        }

        private IEnumerator ExtendAndOpenBasket(float targetExtension, float minOpenness)
        {
            float deadline = Time.realtimeSinceStartup + 4f;
            while (Time.realtimeSinceStartup < deadline &&
                   (basket.Extension < targetExtension - 0.0004f || basket.Openness < minOpenness))
            {
                bool needExt = basket.Extension < targetExtension - 0.0004f;
                bool needOpen = basket.Openness < minOpenness;
                if (needExt && needOpen) QueueKeys(Key.E, Key.R);
                else if (needExt) QueueKeys(Key.E);
                else QueueKeys(Key.R);
                yield return null;
            }
            QueueKeys();
            yield return null;
        }

        private IEnumerator CloseBasketSlowly(float maxSeconds = 4f)
        {
            float deadline = Time.realtimeSinceStartup + maxSeconds;
            while (Time.realtimeSinceStartup < deadline && basket.Openness > 0.02f && basket.HeldCount == 0)
            {
                QueueKeys(Key.F);
                yield return null;
            }
            QueueKeys();
            yield return null;
        }

        [UnityTest]
        public IEnumerator T1_PieceCentredInOpenCage_CloseSlowly_IsGripped()
        {
            yield return BuildScopeAndActivateBasket();
            yield return ExtendAndOpenBasket(0.004f, 0.85f);

            StoneBody piece = SpawnVoxelStone(CagePoint(0.5f), Vector3.one * 0.0020f);
            yield return null; // StoneBody.Start
            yield return null; // BasketController evaluates insidePrev

            yield return CloseBasketSlowly();

            Assert.AreEqual(1, basket.HeldCount, "T1: centred 2 mm piece should be gripped when closing slowly.");
            Assert.AreEqual(FragmentStatus.Captured, piece.Status);
        }

        [UnityTest]
        public IEnumerator T2_PieceRestingAgainstWall_1_5mmOffAxis_IsGripped()
        {
            yield return BuildScopeAndActivateBasket();
            yield return ExtendAndOpenBasket(0.004f, 0.70f);

            // Place piece 1.5 mm off-axis with a lumen wall right outside it (wall face at 2.6 mm from axis)
            Vector3 p = CagePoint(0.5f, 0.0015f, 0f);
            StoneBody piece = SpawnVoxelStone(p, Vector3.one * 0.0020f, addWallNearby: true, wallOffsetX: p.x + 0.0016f);
            yield return null;
            yield return ExtendAndOpenBasket(0.004f, Mathf.Min(0.70f, basket.OpenLimit - 0.02f));
            yield return null;

            yield return CloseBasketSlowly();

            Assert.AreEqual(1, basket.HeldCount, "T2: 2 mm piece resting 1.5 mm off-axis against lumen wall should be gripped.");
            Assert.AreEqual(FragmentStatus.Captured, piece.Status);
        }

        [UnityTest]
        public IEnumerator T3_PieceInFarHalfOfCageWhileClosing_IsGripped()
        {
            yield return BuildScopeAndActivateBasket();
            yield return ExtendAndOpenBasket(0.004f, 0.85f);

            // Place at u = 0.80 (far half of full 12 mm cage = 9.6 mm from sheath exit)
            // Previously failed because CageLengthM shrank below 9.6 mm during closing!
            StoneBody piece = SpawnVoxelStone(CagePoint(0.80f), Vector3.one * 0.0020f);
            yield return null;
            yield return null;

            yield return CloseBasketSlowly();

            Assert.AreEqual(1, basket.HeldCount, "T3: 2 mm piece in far half (u=0.80) should be gripped instead of slipping out during closure.");
            Assert.AreEqual(FragmentStatus.Captured, piece.Status);
        }

        [UnityTest]
        public IEnumerator T4_PieceUnderMinSize_0_8mm_NotCaptured()
        {
            yield return BuildScopeAndActivateBasket();
            yield return ExtendAndOpenBasket(0.004f, 0.85f);

            StoneBody piece = SpawnVoxelStone(CagePoint(0.5f), Vector3.one * 0.0008f);
            yield return null;
            yield return null;

            // Close all the way down
            float deadline = Time.realtimeSinceStartup + 3f;
            while (Time.realtimeSinceStartup < deadline && basket.Openness > 0.01f)
            {
                QueueKeys(Key.F);
                yield return null;
            }
            QueueKeys();
            yield return null;

            Assert.AreEqual(0, basket.HeldCount, "T4: 0.8 mm piece (< 1 mm minCaptureSizeM) must slip through wires.");
            Assert.AreEqual(FragmentStatus.InSitu, piece.Status);
        }

        [UnityTest]
        public IEnumerator T5_OversizePiece_3_5mm_GrippedButNotRetrieved_RaisesMinDepth()
        {
            yield return BuildScopeAndActivateBasket();
            yield return ExtendAndOpenBasket(0.004f, 0.90f);

            StoneBody piece = SpawnVoxelStone(CagePoint(0.5f), Vector3.one * 0.0035f);
            yield return null;
            yield return null;

            yield return CloseBasketSlowly();
            Assert.AreEqual(1, basket.HeldCount, "T5: 3.5 mm piece should be gripped.");

            // Withdraw scope via S key all the way down to extractionDepthM
            float deadline = Time.realtimeSinceStartup + 4f;
            while (Time.realtimeSinceStartup < deadline && scope.Depth > basket.extractionDepthM + 0.001f)
            {
                QueueKeys(Key.S);
                yield return null;
            }
            QueueKeys();
            yield return null;
            yield return null;

            Assert.AreEqual(0, basket.RetrievedCount, "T5: 3.5 mm piece (> 3.0 mm maxExtractableSizeM) must NOT be retrieved.");
            Assert.AreEqual(1, basket.HeldCount, "T5: oversize piece must remain held in the basket.");
            Assert.GreaterOrEqual(scope.minDepth, basket.extractionDepthM, "T5: scope minDepth must be raised to >= extractionDepthM.");
        }

        [UnityTest]
        public IEnumerator T6_RotatedPiece45Degrees_ReportsSameSize()
        {
            yield return BuildScopeAndActivateBasket();

            // Create a rotated anisotropic ellipsoid/brick (3.2 mm x 1.6 mm x 1.6 mm) whose mesh vertices
            // themselves are rotated 45 deg vs local bounds, AND test Transform rotation 45 deg.
            GameObject prim = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Mesh rawMesh = prim.GetComponent<MeshFilter>().sharedMesh;
            Mesh rotMesh = UnityEngine.Object.Instantiate(rawMesh);
            Vector3[] verts = rotMesh.vertices;
            Vector3 dim = new Vector3(0.0032f, 0.0016f, 0.0016f);
            for (int i = 0; i < verts.Length; i++) verts[i] = Vector3.Scale(verts[i], dim);
            rotMesh.vertices = verts;
            rotMesh.RecalculateBounds();
            UnityEngine.Object.DestroyImmediate(prim);

            var go = new GameObject("T6_ElongatedPiece");
            spawnedObjects.Add(go);
            go.transform.position = CagePoint(0.5f);
            go.AddComponent<MeshFilter>().sharedMesh = rotMesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Standard") ?? Shader.Find("Universal Render Pipeline/Lit"));
            go.AddComponent<MeshCollider>().convex = true;
            var sb = go.AddComponent<StoneBody>();
            yield return null;

            float unrotatedSize = sb.MaxExtentM;
            go.transform.rotation = Quaternion.Euler(45f, 45f, 0f);
            yield return null;
            float rotatedTransformSize = sb.MaxExtentM;

            // Also verify rotated mesh vertices (simulating a piece cut at 45 deg in local space)
            Mesh tiltedMesh = UnityEngine.Object.Instantiate(sb.GetComponent<MeshFilter>().sharedMesh);
            Vector3[] tVerts = tiltedMesh.vertices;
            Quaternion q45 = Quaternion.Euler(45f, 0f, 45f);
            for (int i = 0; i < tVerts.Length; i++) tVerts[i] = q45 * tVerts[i];
            tiltedMesh.vertices = tVerts;
            tiltedMesh.RecalculateBounds();
            sb.GetComponent<MeshFilter>().sharedMesh = tiltedMesh;
            yield return null;
            float tiltedVertsSize = sb.MaxExtentM;

            Assert.AreEqual(unrotatedSize, rotatedTransformSize, 1e-4f, "T6: Rotating transform 45 deg must report same MaxExtentM.");
            Assert.AreEqual(unrotatedSize, tiltedVertsSize, 1e-4f, "T6: Rotating mesh vertices 45 deg must report same rotation-independent MaxExtentM.");
        }

        [UnityTest]
        public IEnumerator T7_Retrieve2mmPieceAtExtractionDepth_ExactVolumeAndSingleDestroy()
        {
            yield return BuildScopeAndActivateBasket();
            yield return ExtendAndOpenBasket(0.004f, 0.85f);

            StoneBody piece = SpawnVoxelStone(CagePoint(0.5f), Vector3.one * 0.0020f);
            yield return null;
            yield return null;

            FragmentManager fm = FragmentManager.Instance;
            double initialMm3 = fm.InitialVolumeMm3;
            Assert.Greater(initialMm3, 0.5, "T7: StoneBody should have positive voxel volume.");

            yield return CloseBasketSlowly();
            Assert.AreEqual(1, basket.HeldCount, "T7: 2 mm piece should be gripped before withdrawal.");

            int destroyedEvents = 0;
            basket.FragmentRetrieved += (_, __) => destroyedEvents++;

            float deadline = Time.realtimeSinceStartup + 5f;
            while (Time.realtimeSinceStartup < deadline && basket.RetrievedCount == 0)
            {
                QueueKeys(Key.S);
                yield return null;
            }
            QueueKeys();
            yield return null; // allow Destroy(b.gameObject) to finalize at end of frame

            Assert.AreEqual(1, basket.RetrievedCount, "T7: RetrievedCount should increment by 1.");
            Assert.AreEqual(1, destroyedEvents, "T7: FragmentRetrieved should fire exactly once.");
            Assert.AreEqual(0, basket.HeldCount, "T7: HeldCount should be 0 after retrieval.");
            Assert.IsTrue(piece == null, "T7: Retrieved piece GameObject should be destroyed.");

            double accounted = fm.ResidualVolumeMm3 + fm.DustVolumeMm3 + fm.RetrievedVolumeMm3;
            Assert.LessOrEqual(Math.Abs(initialMm3 - accounted), 0.01,
                $"T7: Volume accounting mismatch: initial={initialMm3:F4}, res+dust+retr={accounted:F4}");
        }

        [UnityTest]
        public IEnumerator T8_OversizeOrHeldPiece_ReleasedAtDistalExit_DropsDownAndRemovesCompletely()
        {
            yield return BuildScopeAndActivateBasket();
            yield return ExtendAndOpenBasket(0.004f, 0.90f);

            StoneBody piece = SpawnVoxelStone(CagePoint(0.5f), Vector3.one * 0.0035f);
            yield return null;
            yield return null;

            FragmentManager fm = FragmentManager.Instance;
            double initialMm3 = fm.InitialVolumeMm3;

            yield return CloseBasketSlowly();
            Assert.AreEqual(1, basket.HeldCount, "3.5 mm piece should be gripped.");

            // Pull down to distal extraction limit (1 cm)
            float deadline = Time.realtimeSinceStartup + 4f;
            while (Time.realtimeSinceStartup < deadline && scope.Depth > basket.extractionDepthM + 0.001f)
            {
                QueueKeys(Key.S);
                yield return null;
            }
            QueueKeys();
            yield return null;
            Assert.AreEqual(0, basket.RetrievedCount, "Oversize piece remains held until released at exit.");

            // Release via ReleaseAllHeld (or holding R) -> must drop downward off screen and be completely destroyed
            float startY = piece.transform.position.y;
            basket.ReleaseAllHeld();
            yield return null;

            Assert.AreEqual(0, basket.HeldCount);
            Assert.IsTrue(piece != null && piece.IsDroppingOut, "Piece released at exit should enter drop-out fall mode.");

            float dropDeadline = Time.realtimeSinceStartup + 2.5f;
            float minY = startY;
            while (Time.realtimeSinceStartup < dropDeadline && piece != null)
            {
                minY = Mathf.Min(minY, piece.transform.position.y);
                yield return new WaitForFixedUpdate();
            }

            Assert.IsTrue(piece == null, "Dropped stone should be completely destroyed after falling off screen.");
            Assert.Less(minY, startY - 0.03f, "Dropped stone must visibly fall downward (-Y) before removal.");
            Assert.AreEqual(1, basket.RetrievedCount, "Dropped stone must count as retrieved.");
            double accounted = fm.ResidualVolumeMm3 + fm.DustVolumeMm3 + fm.RetrievedVolumeMm3;
            Assert.LessOrEqual(Math.Abs(initialMm3 - accounted), 0.01,
                $"Volume accounting mismatch after drop-out: initial={initialMm3:F4}, res+dust+retr={accounted:F4}");
        }
    }
}
