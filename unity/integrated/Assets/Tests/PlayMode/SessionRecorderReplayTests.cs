using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Events;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Simulation.Navigation;
using SurgiTwin.Simulation.Replay;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SurgiTwin.Tests.PlayMode
{
    public class SessionRecorderReplayTests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();
        private readonly List<string> tempFiles = new List<string>();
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
            if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);
            SessionReplayer.ExternalLiveSessionCheck = null;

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
            virtualKeyboard = InputSystem.AddDevice<Keyboard>("ReplayTestKb");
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
            if (virtualKeyboard != null && virtualKeyboard.added) InputSystem.RemoveDevice(virtualKeyboard);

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
            for (int i = 0; i < tempFiles.Count; i++)
            {
                if (File.Exists(tempFiles[i])) File.Delete(tempFiles[i]);
            }
            tempFiles.Clear();
            if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);
        }

        private void QueueKeys(params Key[] keys)
        {
            if (virtualKeyboard == null || !virtualKeyboard.added) return;
            var state = keys != null && keys.Length > 0 ? new KeyboardState(keys) : new KeyboardState();
            InputSystem.QueueStateEvent(virtualKeyboard, state);
        }

        [UnityTest]
        public IEnumerator ScriptedSession_SaveAndReplay_TrajectoryWithin1mmAndCountersMatchHud()
        {
            var fmGo = new GameObject("ReplayFM");
            spawned.Add(fmGo);
            var fm = fmGo.AddComponent<FragmentManager>();
            fm.showHud = false;
            fm.settings = new FragmentationSettings { refreshInterval = 0.02f, voxelsAcrossLongestAxis = 18 };

            var pathGo = new GameObject("ReplayPath");
            spawned.Add(pathGo);
            var trunk = pathGo.AddComponent<CenterlinePath>();
            trunk.SetLocalPoints(new List<Vector3> { Vector3.zero, new Vector3(0f, 0f, 0.14f) });

            var netGo = new GameObject("ReplayNet");
            spawned.Add(netGo);
            var net = netGo.AddComponent<PathNetwork>();
            net.trunk = trunk;

            // Side wall (above centerline at Y=+2.2 mm) grazed via brief tip bend, then straightened
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            spawned.Add(wall);
            wall.name = "WallObstacle";
            wall.layer = Mathf.Max(0, LayerMask.NameToLayer("Anatomy"));
            wall.transform.position = new Vector3(0f, 0.0028f, 0.040f);
            wall.transform.localScale = new Vector3(0.01f, 0.001f, 0.01f);

            GameObject prim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh stoneMesh = Object.Instantiate(prim.GetComponent<MeshFilter>().sharedMesh);
            Object.DestroyImmediate(prim);
            Vector3[] sv = stoneMesh.vertices;
            for (int i = 0; i < sv.Length; i++) sv[i] *= 0.0020f;
            stoneMesh.vertices = sv;
            stoneMesh.RecalculateBounds();

            var stoneGo = new GameObject("ReplayTargetStone");
            spawned.Add(stoneGo);
            stoneGo.layer = Mathf.Max(0, LayerMask.NameToLayer("Stone"));
            stoneGo.transform.position = new Vector3(0f, 0f, 0.075f);
            stoneGo.AddComponent<MeshFilter>().sharedMesh = stoneMesh;
            stoneGo.AddComponent<MeshRenderer>().sharedMaterial =
                new Material(Shader.Find("Standard") ?? Shader.Find("Universal Render Pipeline/Lit"));
            stoneGo.AddComponent<MeshCollider>().convex = true;
            var sInfo = stoneGo.AddComponent<StoneInfo>();
            sInfo.stoneId = "replay_stone";
            sInfo.meshVolumeMm3 = 4.19f;
            var stoneBody = stoneGo.AddComponent<StoneBody>();

            var scopeGo = new GameObject("ReplayScope");
            scopeGo.SetActive(false);
            spawned.Add(scopeGo);
            var scope = scopeGo.AddComponent<ScopeController>();
            scope.network = net;
            scope.path = trunk;
            scope.startDepth = 0.015f;
            scope.minDepth = 0f;
            scope.showDebugHud = false;

            var laser = scopeGo.AddComponent<LaserMachine>();
            laser.scope = scope;
            laser.showPanel = false;
            laser.profiles = new List<LaserProfile> { LaserProfile.CreateHolmium() };
            laser.SelectProfile(0);
            laser.targetMask = LayerMask.GetMask("Anatomy", "Stone", "Fragment");

            var bridge = scopeGo.AddComponent<LaserStoneBridge>();
            bridge.laser = laser;

            var basket = scopeGo.AddComponent<BasketController>();
            basket.scope = scope;
            basket.laser = laser;
            basket.showPanel = false;

            var recorder = scopeGo.AddComponent<SessionRecorder>();
            recorder.autoStart = true;
            recorder.sampleIntervalS = 0.02f;
            scopeGo.SetActive(true);

            yield return null;
            yield return null;

            // Record ground-truth tip samples during scripted motion
            var groundTruth = new List<(float t, Vector3 pos)>();
            float t0 = Time.time;

            // 1. Advance to 4 cm, bend Up to graze side wall (collision), straighten C, advance to 6.9 cm (stone in cage)
            float advance1 = Time.realtimeSinceStartup + 2.0f;
            while (Time.realtimeSinceStartup < advance1 && scope.Depth < 0.038f)
            {
                QueueKeys(Key.W);
                yield return null;
                recorder.SampleNow(Time.time - t0);
            }
            float bendLimit = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < bendLimit && scope.ContactCount == 0)
            {
                QueueKeys(Key.UpArrow);
                yield return null;
            }
            float straightLimit = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < straightLimit && Mathf.Abs(scope.Articulation) > 1f)
            {
                QueueKeys(Key.C);
                yield return null;
            }
            float advanceLimit = Time.realtimeSinceStartup + 2.0f;
            while (Time.realtimeSinceStartup < advanceLimit && scope.Depth < 0.0685f)
            {
                QueueKeys(Key.W);
                yield return null;
                recorder.SampleNow(Time.time - t0);
                groundTruth.Add((Time.time - t0, scope.State.tipPosition));
            }
            QueueKeys();
            yield return null;

            // 2. Fire laser briefly for activation counter
            laser.SetReady(true);
            laser.SetFibreExtension(0.006f);
            float fireEnd = Time.realtimeSinceStartup + 0.15f;
            while (Time.realtimeSinceStartup < fireEnd)
            {
                QueueKeys(Key.F);
                yield return null;
            }
            QueueKeys();
            laser.SetReady(false);
            yield return null;

            // 3. Swap to basket, open, grip stone, withdraw to retrieve
            QueueKeys(Key.B); yield return null; QueueKeys(); yield return null;
            float openEnd = Time.realtimeSinceStartup + 2.0f;
            while (Time.realtimeSinceStartup < openEnd && basket.Openness < 0.85f)
            {
                QueueKeys(Key.R);
                yield return null;
            }
            QueueKeys();
            yield return null;

            float closeEnd = Time.realtimeSinceStartup + 2.0f;
            while (Time.realtimeSinceStartup < closeEnd && basket.HeldCount == 0 && basket.RetrievedCount == 0)
            {
                QueueKeys(Key.F);
                yield return null;
            }
            QueueKeys();
            yield return null;

            float withdrawEnd = Time.realtimeSinceStartup + 3.0f;
            while (Time.realtimeSinceStartup < withdrawEnd && basket.RetrievedCount == 0)
            {
                QueueKeys(Key.S);
                yield return null;
                recorder.SampleNow(Time.time - t0);
                groundTruth.Add((Time.time - t0, scope.State.tipPosition));
            }
            QueueKeys();
            yield return null;

            int liveCollisions = scope.ContactCount;
            int liveLaserActs = laser.ActivationLog.Count;
            double liveRetrVol = basket.RetrievedVolumeMm3;

            Assert.GreaterOrEqual(liveCollisions, 1, "Scripted session should trigger at least 1 wall collision.");
            Assert.GreaterOrEqual(liveLaserActs, 1, "Scripted session should record at least 1 laser activation.");
            Assert.Greater(liveRetrVol, 0.5, "Scripted session should retrieve stone volume.");

            // Save local JSON archive
            string savePath = Path.Combine(Path.GetTempPath(), $"surgitwin_replay_test_{Guid.NewGuid():N}.json");
            tempFiles.Add(savePath);
            recorder.Save(savePath);
            Assert.IsTrue(File.Exists(savePath));

            // Create replayer and verify it REFUSES while recorder is still live
            var replayGo = new GameObject("TestSessionReplayer");
            spawned.Add(replayGo);
            var replayer = replayGo.AddComponent<SessionReplayer>();
            yield return null;

            Assert.IsTrue(replayer.LoadFromFile(savePath));
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("live session is active"));
            Assert.IsFalse(replayer.Play(), "Replayer must refuse to run during a live session.");

            // Stop live session -> Replay starts cleanly with collider-free ghost scope
            recorder.StopRecording();
            Assert.IsTrue(replayer.Play(), "Replayer should start after live session ends.");
            Assert.IsNotNull(replayer.GhostScopeObject);
            Assert.AreEqual(0, replayer.GhostScopeObject.GetComponentsInChildren<Collider>(true).Length,
                "Ghost scope must have zero colliders.");

            // Speed clamping 0.25x..4x and pause check
            replayer.SetSpeed(10f);
            Assert.AreEqual(4f, replayer.playbackSpeed, 1e-4f);
            replayer.SetSpeed(0.1f);
            Assert.AreEqual(0.25f, replayer.playbackSpeed, 1e-4f);
            replayer.Pause();
            Assert.IsTrue(replayer.IsPaused);

            // Check 10 sampled timestamps match original tip trajectory within 1 mm (0.001 m)
            Assert.GreaterOrEqual(replayer.LoadedData.trajectory.Count, 10);
            int totalPts = replayer.LoadedData.trajectory.Count;
            for (int k = 0; k < 10; k++)
            {
                int idx = Mathf.Clamp((totalPts - 1) * k / 9, 0, totalPts - 1);
                RecordedTrajectoryPoint pt = replayer.LoadedData.trajectory[idx];
                replayer.Seek(pt.time_s);
                Vector3 expected = new Vector3(pt.position[0], pt.position[1], pt.position[2]);
                float errM = Vector3.Distance(replayer.CurrentTipPosition, expected);
                Assert.LessOrEqual(errM, 0.001f, $"Replay sample {k} error {errM * 1000f:F3} mm > 1 mm");
            }

            // Summary counters match live HUD/component values
            Assert.AreEqual(liveCollisions, replayer.LoadedSummary.collision_count);
            Assert.AreEqual(liveLaserActs, replayer.LoadedSummary.laser_activation_count);
            Assert.AreEqual(liveRetrVol, replayer.LoadedSummary.retrieved_volume_mm3, 1e-3);
        }
    }
}
