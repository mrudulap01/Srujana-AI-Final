using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using SurgiTwin.Core;
using SurgiTwin.Integration;
using SurgiTwin.Patient;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Simulation.Navigation;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;

namespace SurgiTwin.Surgical
{
    /// <summary>
    /// Runtime driver for Phase 9 automated smoke testing in SurgicalEnvironment and Sandbox.
    /// Activated only when Temp/SurgiTwinSmokeMode.txt is written by SmokeTestRunner.
    /// </summary>
    public class SurgiTwinSmokeDriver : MonoBehaviour
    {
        public const string ModeFileRelative = "Temp/SurgiTwinSmokeMode.txt";
        public const string SurgicalResultRelative = "Temp/SurgiTwinSmokeResult_SurgicalEnvironment.json";
        public const string SandboxResultRelative = "Temp/SurgiTwinSmokeResult_Sandbox.json";

        [Serializable]
        public class CheckEntry
        {
            public string id;
            public string description;
            public bool passed;
            public string detail;
        }

        [Serializable]
        public class SceneSmokeResult
        {
            public string scene;
            public bool passed;
            public double durationSeconds;
            public List<string> errors = new List<string>();
            public List<CheckEntry> checks = new List<CheckEntry>();
        }

        private string targetSceneMode;
        private readonly List<string> capturedErrors = new List<string>();
        private float startRealtime;
        private Keyboard virtualKeyboard;
        private bool addedVirtualKeyboard;
        private readonly List<InputDevice> disabledOtherKeyboards = new List<InputDevice>();
        private InputSettings.BackgroundBehavior prevBackgroundBehavior;
#if UNITY_EDITOR
        private InputSettings.EditorInputBehaviorInPlayMode prevEditorInputBehavior;
#endif
        private bool prevRunInBackground;
        private bool savedInputSettings;
        private bool finished;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void ConfigureSmokeContextBeforeLoad()
        {
            string modePath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ModeFileRelative));
            if (!File.Exists(modePath))
            {
                return;
            }

            string mode = File.ReadAllText(modePath).Trim();
            if (string.Equals(mode, "SurgicalEnvironment", StringComparison.Ordinal))
            {
                string pkgDir = Path.Combine(Application.streamingAssetsPath, "TestModels", "patient_model_TEST");
                SessionContext.SelectedPatient = new PatientRecord
                {
                    patient_id = "ST-TEST-SYN",
                    sex = "unknown",
                    age_years = -1
                };
                SessionContext.SelectedStudy = new StudyRecord
                {
                    study_id = "STUDY-SYN-001",
                    patient_id = "ST-TEST-SYN",
                    status = "processed",
                    model_status = "ready",
                    model_folder = "TestModels/patient_model_TEST"
                };
                SessionContext.ModelFolder = pkgDir;
                Debug.Log($"[SmokeDriver] Configured offline SessionContext for ST-TEST-SYN at '{pkgDir}'.");
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AttachSmokeDriverIfRequested()
        {
            string modePath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ModeFileRelative));
            if (!File.Exists(modePath))
            {
                return;
            }

            string mode = File.ReadAllText(modePath).Trim();
            string activeName = SceneManager.GetActiveScene().name;
            if (!string.Equals(mode, activeName, StringComparison.Ordinal))
            {
                return;
            }

            var go = new GameObject("SurgiTwinSmokeDriver");
            var drv = go.AddComponent<SurgiTwinSmokeDriver>();
            drv.targetSceneMode = mode;
        }

        private void Awake()
        {
            startRealtime = Time.realtimeSinceStartup;
            Application.logMessageReceived += HandleLogMessage;
            prevRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            prevBackgroundBehavior = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
#if UNITY_EDITOR
            prevEditorInputBehavior = InputSystem.settings.editorInputBehaviorInPlayMode;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
#endif
            savedInputSettings = true;
        }

        private void OnDestroy()
        {
            Application.logMessageReceived -= HandleLogMessage;
            foreach (InputDevice dev in disabledOtherKeyboards)
            {
                if (dev != null && dev.added) InputSystem.EnableDevice(dev);
            }
            disabledOtherKeyboards.Clear();
            if (addedVirtualKeyboard && virtualKeyboard != null && virtualKeyboard.added)
            {
                InputSystem.RemoveDevice(virtualKeyboard);
            }
            if (savedInputSettings)
            {
                InputSystem.settings.backgroundBehavior = prevBackgroundBehavior;
#if UNITY_EDITOR
                InputSystem.settings.editorInputBehaviorInPlayMode = prevEditorInputBehavior;
#endif
                Application.runInBackground = prevRunInBackground;
                savedInputSettings = false;
            }
        }

        private void HandleLogMessage(string condition, string stackTrace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
            {
                capturedErrors.Add($"[{type}] {condition}");
            }
        }

        private void Start()
        {
            foreach (InputDevice dev in InputSystem.devices)
            {
                if (dev is Keyboard otherKb && otherKb.enabled)
                {
                    InputSystem.DisableDevice(otherKb);
                    disabledOtherKeyboards.Add(otherKb);
                }
            }
            virtualKeyboard = InputSystem.AddDevice<Keyboard>("SmokeVirtualKeyboard");
            addedVirtualKeyboard = true;
            virtualKeyboard.MakeCurrent();
            QueueKeys(); // clear state

            if (string.Equals(targetSceneMode, "SurgicalEnvironment", StringComparison.Ordinal))
            {
                StartCoroutine(RunSurgicalEnvironmentChecks());
            }
            else if (string.Equals(targetSceneMode, "Sandbox", StringComparison.Ordinal))
            {
                StartCoroutine(RunSandboxChecks());
            }
        }

        private void QueueKeys(params Key[] keys)
        {
            if (virtualKeyboard == null || !virtualKeyboard.added) return;
            var state = keys != null && keys.Length > 0 ? new KeyboardState(keys) : new KeyboardState();
            InputSystem.QueueStateEvent(virtualKeyboard, state);
        }

        private IEnumerator RunSandboxChecks()
        {
            Debug.Log("[SmokeDriver] Starting Sandbox checks (1-4)...");
            var res = new SceneSmokeResult { scene = "Sandbox" };
            float deadline = Time.realtimeSinceStartup + 12f;

            ScopeController sc = null;
            EndoscopeCameraRig rig = null;
            FragmentManager fm = null;
            StoneBody[] stones = Array.Empty<StoneBody>();

            while (Time.realtimeSinceStartup < deadline)
            {
                sc = FindFirstObjectByType<ScopeController>();
                rig = FindFirstObjectByType<EndoscopeCameraRig>();
                fm = FragmentManager.Existing ?? FindFirstObjectByType<FragmentManager>();
                stones = FindObjectsByType<StoneBody>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                if (sc != null && sc.tip != null && rig != null && rig.tip != null && fm != null && stones.Length > 0)
                {
                    break;
                }
                yield return null;
            }

            yield return new WaitForSecondsRealtime(1.5f);

            bool c2 = sc != null && sc.tip != null && rig != null && rig.tip == sc.tip;
            bool c3 = stones.Length >= 1;
            bool c4 = fm != null;
            bool c1 = capturedErrors.Count == 0;

            res.checks.Add(new CheckEntry { id = "1_no_errors", description = "No Error/Exception log lines", passed = c1, detail = $"errors={capturedErrors.Count}" });
            res.checks.Add(new CheckEntry { id = "2_scope_and_tip", description = "Scope exists and EndoscopeCameraRig tip bound", passed = c2, detail = $"scope={sc != null}, rigTipBound={rig != null && sc != null && rig.tip == sc.tip}" });
            res.checks.Add(new CheckEntry { id = "3_stone_body", description = "At least one stone has StoneBody", passed = c3, detail = $"stoneBodies={stones.Length}" });
            res.checks.Add(new CheckEntry { id = "4_fragment_manager", description = "FragmentManager present", passed = c4, detail = $"fm={fm != null}" });

            res.errors.AddRange(capturedErrors);
            res.durationSeconds = Math.Round(Time.realtimeSinceStartup - startRealtime, 2);
            res.passed = c1 && c2 && c3 && c4;

            WriteResultAndSignal(SandboxResultRelative, res);
        }

        private IEnumerator RunSurgicalEnvironmentChecks()
        {
            Debug.Log("[SmokeDriver] Starting SurgicalEnvironment checks (1-8)...");
            var res = new SceneSmokeResult { scene = "SurgicalEnvironment" };
            float waitDeadline = Time.realtimeSinceStartup + 15f;

            PackageScopeAnatomy psa = FindFirstObjectByType<PackageScopeAnatomy>();
            EndoscopeCameraRig rig = FindFirstObjectByType<EndoscopeCameraRig>();
            SimulationSessionRecorder recorder = FindFirstObjectByType<SimulationSessionRecorder>();

            while (Time.realtimeSinceStartup < waitDeadline)
            {
                if (psa != null && psa.BuiltScope != null && psa.BuiltNetwork != null)
                {
                    break;
                }
                yield return null;
            }

            // Let StoneBody.Start() finish voxelization
            yield return null;
            yield return null;

            ScopeController sc = psa != null ? psa.BuiltScope : FindFirstObjectByType<ScopeController>();
            PathNetwork net = psa != null ? psa.BuiltNetwork : FindFirstObjectByType<PathNetwork>();
            FragmentManager fm = FragmentManager.Existing ?? FindFirstObjectByType<FragmentManager>();
            StoneBody[] initialStones = FindObjectsByType<StoneBody>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);

            bool c2 = sc != null && sc.tip != null && rig != null && rig.tip == sc.tip && rig.EndoscopeCamera != null;
            bool c3 = initialStones.Length >= 1;
            bool c4 = fm != null;
            Debug.Log($"[SmokeDriver] Initial checks: c2(scope+tip)={c2}, c3(stones={initialStones.Length})={c3}, c4(fm)={c4}");

            bool c5 = false;
            string c5Detail = "not run";
            bool c6 = false;
            string c6Detail = "not run";
            bool c7 = false;
            string c7Detail = "not run";
            bool c8 = false;
            string c8Detail = "not run";
            bool c9 = false;
            string c9Detail = "not run";

            if (c2 && c3 && c4 && net != null)
            {
                InstrumentKit kit = sc.GetComponent<InstrumentKit>();
                bool gwOk = false, sheathOk = false, irrOk = false, stentOk = false;

                if (kit != null)
                {
                    // Phase 3.6 scripted workflow step 1: guidewire -> sheath -> irrigation ON
                    QueueKeys(Key.K);
                    yield return null;
                    QueueKeys();
                    yield return null;
                    for (int f = 0; f < 5; f++) { QueueKeys(Key.W); yield return null; }
                    QueueKeys();
                    yield return null;
                    gwOk = kit.guidewire != null && kit.guidewire.IsPlaced;
                    QueueKeys(Key.K); // exit guidewire mode so W/S control scope
                    yield return null;
                    QueueKeys();
                    yield return null;

                    QueueKeys(Key.H);
                    yield return null;
                    QueueKeys();
                    yield return null;
                    sheathOk = kit.accessSheath != null && kit.accessSheath.IsPlaced;

                    QueueKeys(Key.I);
                    yield return null;
                    QueueKeys();
                    yield return null;
                    irrOk = kit.irrigation != null && kit.irrigation.IsPumpOn;
                }

                // ---- Check 5: Drive scope forward along trunk using Input System W key until depth > 0.02 m and into pelvis ----
                float junctionDepth = net.JunctionDepth(net.trunk);
                float tLimit = Time.realtimeSinceStartup + 8f;
                while (Time.realtimeSinceStartup < tLimit && sc.Depth < junctionDepth - 0.002f)
                {
                    QueueKeys(Key.W);
                    yield return null;
                }
                QueueKeys();
                yield return null;

                c5 = sc.Depth > 0.02f;
                c5Detail = $"depth={sc.Depth:F4}m (junction={junctionDepth:F4}m)";
                Debug.Log($"[SmokeDriver] Check 5: {c5} ({c5Detail})");

                // ---- Pick branch closest to a stone (calyx_middle_right -> stone_001) ----
                int stoneBranch = FindClosestStoneBranch(net, initialStones);
                sc.TrySelectPath(stoneBranch);
                yield return null;

                LaserMachine laser = sc.GetComponent<LaserMachine>();
                BasketController basket = sc.GetComponent<BasketController>();
                if (laser != null)
                {
                    laser.SetFibreExtension(0.008f);
                    tLimit = Time.realtimeSinceStartup + 6f;
                    while (Time.realtimeSinceStartup < tLimit)
                    {
                        if (laser.TargetCollider != null && laser.TargetCollider.GetComponent<StoneBody>() != null && laser.TargetInRange)
                        {
                            break;
                        }
                        if (sc.Depth >= sc.MaxDepth - 0.0005f)
                        {
                            break;
                        }
                        QueueKeys(Key.W);
                        yield return null;
                    }
                    QueueKeys();
                    yield return null;

                    if (laser.TargetCollider == null || !laser.TargetInRange)
                    {
                        laser.SetFibreExtension(laser.fibreMaxExtension);
                        yield return null;
                    }

                    // ---- Check 6: Laser READY + fire until fragments > 1 ----
                    laser.SetReady(true);
                    laser.SetEnergy(1.5f);
                    laser.SetFrequency(20f);
                    yield return null;

                    tLimit = Time.realtimeSinceStartup + 10f;
                    while (Time.realtimeSinceStartup < tLimit && fm.FragmentCount <= 1)
                    {
                        if (laser.TargetCollider == null || laser.TargetCollider.GetComponent<StoneBody>() == null)
                        {
                            StoneBody nearestStone = FindAnyLiveBody(fm);
                            if (nearestStone != null) AimTipAtPoint(sc, nearestStone.transform.position);
                        }
                        QueueKeys(Key.F);
                        yield return null;
                    }
                    QueueKeys();
                    yield return null;

                    if (basket != null && !HasExtractableFragment(fm, basket.maxExtractableSizeM))
                    {
                        float extraEnd = Time.realtimeSinceStartup + 14f;
                        while (Time.realtimeSinceStartup < extraEnd && !HasExtractableFragment(fm, basket.maxExtractableSizeM))
                        {
                            Vector3 chanOrigin = sc.tip.TransformPoint(laser.channelOffset);
                            StoneBody targetFrag = FindBestLaserTarget(fm, chanOrigin, laser.fibreMaxExtension + 0.0015f);
                            bool needAdvance = false, needRetract = false;
                            if (targetFrag != null)
                            {
                                Collider col = targetFrag.GetComponent<Collider>();
                                Vector3 aimPt = col != null ? col.ClosestPoint(chanOrigin) : targetFrag.transform.position;
                                AimChannelAtPoint(sc, laser.channelOffset, aimPt);
                                chanOrigin = sc.tip.TransformPoint(laser.channelOffset);
                                float distToSurface = Vector3.Distance(chanOrigin, aimPt);
                                if (distToSurface > laser.fibreMaxExtension + 0.001f)
                                {
                                    // Keep fibre retracted while closing distance so FragmentPusher does not punt the piece away.
                                    laser.SetFibreExtension(laser.fibreMinVisible);
                                    float along = Vector3.Dot(aimPt - sc.tip.position, sc.tip.forward);
                                    if (along >= 0f && sc.Depth < sc.MaxDepth - 0.001f) needAdvance = true;
                                    else if (along < 0f && sc.Depth > sc.minDepth + 0.005f) needRetract = true;
                                }
                                else
                                {
                                    laser.SetFibreExtension(Mathf.Clamp(distToSurface - 0.0005f, laser.fibreMinVisible, laser.fibreMaxExtension));
                                }
                            }
                            if (needAdvance) QueueKeys(Key.W);
                            else if (needRetract) QueueKeys(Key.S);
                            else QueueKeys(Key.F);
                            yield return null;
                        }
                        QueueKeys();
                        yield return null;
                    }

                    double totalVol = fm.ResidualVolumeMm3 + fm.DustVolumeMm3 + fm.RetrievedVolumeMm3;
                    double initVol = fm.InitialVolumeMm3;
                    double relErr = initVol > 1e-6 ? Math.Abs(totalVol - initVol) / initVol : 1.0;
                    c6 = fm.FragmentCount > 1 && relErr <= 0.001;
                    c6Detail = $"frags={fm.FragmentCount}, init={initVol:F2}, res={fm.ResidualVolumeMm3:F2}, dust={fm.DustVolumeMm3:F2}, retr={fm.RetrievedVolumeMm3:F2}, relErr={relErr:P4}";
                    Debug.Log($"[SmokeDriver] Check 6: {c6} ({c6Detail})");

                    // ---- Check 7: Swap to basket, grip a fragment, withdraw to extraction depth ----
                    if (basket != null)
                    {
                        laser.SetReady(false);
                        yield return null;
                        for (int tries = 0; tries < 5 && !basket.IsBasketActive; tries++)
                        {
                            QueueKeys(Key.B);
                            yield return null;
                            Debug.Log($"[SmokeDriver] Key.B try={tries} f={Time.frameCount}: cur={Keyboard.current == virtualKeyboard}, pressed={Keyboard.current?[Key.B].isPressed}, wasPressed={Keyboard.current?[Key.B].wasPressedThisFrame}, swapKey={basket.swapKey}, inputEnabled={basket.inputEnabled}");
                            QueueKeys();
                            yield return null;
                        }
                        Debug.Log($"[SmokeDriver] After Key.B: basketActive={basket.IsBasketActive}, fibreInChannel={laser.fibreInChannel}");

                        StoneBody frag = FindSmallestLiveFragment(fm);
                        Debug.Log($"[SmokeDriver] Target fragment for basket: {(frag != null ? $"{frag.name} size={frag.MaxExtentM * 1000f:F2}mm" : "null")}");
                        if (frag != null && basket.IsBasketActive)
                        {
                            tLimit = Time.realtimeSinceStartup + 5f;
                            while (Time.realtimeSinceStartup < tLimit && (basket.Openness < 0.5f || basket.InsideCount == 0))
                            {
                                Vector3 chanOrigin = sc.tip.TransformPoint(basket.channelOffset);
                                AimChannelAtPoint(sc, basket.channelOffset, frag.transform.position);
                                chanOrigin = sc.tip.TransformPoint(basket.channelOffset);
                                float dist = Vector3.Distance(chanOrigin, frag.transform.position);
                                float desiredExt = Mathf.Clamp(dist - basket.cageLength * 0.45f, 0f, basket.maxExtension);
                                bool outOfReach = dist > basket.maxExtension + basket.cageLength * 0.7f;
                                if (outOfReach)
                                {
                                    float along = Vector3.Dot(frag.transform.position - sc.tip.position, sc.tip.forward);
                                    if (along >= 0f && sc.Depth < sc.MaxDepth - 0.001f) QueueKeys(Key.W);
                                    else QueueKeys(Key.S);
                                }
                                else if (basket.Extension < desiredExt - 0.0005f) QueueKeys(Key.R, Key.E);
                                else if (basket.Extension > desiredExt + 0.0005f) QueueKeys(Key.R, Key.Q);
                                else QueueKeys(Key.R);
                                yield return null;
                            }
                            QueueKeys();
                            yield return null;

                            tLimit = Time.realtimeSinceStartup + 3f;
                            while (Time.realtimeSinceStartup < tLimit && basket.HeldCount == 0)
                            {
                                QueueKeys(Key.F);
                                yield return null;
                            }
                            QueueKeys();
                            yield return null;

                            tLimit = Time.realtimeSinceStartup + 8f;
                            while (Time.realtimeSinceStartup < tLimit && basket.RetrievedCount == 0 && sc.Depth > basket.extractionDepthM - 0.002f)
                            {
                                QueueKeys(Key.S);
                                yield return null;
                            }
                            QueueKeys();
                            yield return null;
                        }

                        c7 = basket.RetrievedCount >= 1;
                        c7Detail = $"basketActive={basket.IsBasketActive}, held={basket.HeldCount}, retrieved={basket.RetrievedCount}, vol={basket.RetrievedVolumeMm3:F2}mm3";
                        Debug.Log($"[SmokeDriver] Check 7: {c7} ({c7Detail})");
                        if (!c7 && frag != null)
                        {
                            float endDist = Vector3.Distance(sc.tip.TransformPoint(basket.channelOffset), frag.transform.position);
                            Debug.Log($"[SmokeDriver] Check 7 diag: fragDist={endDist * 1000f:F2}mm, open={basket.Openness:F2}, ext={basket.Extension * 1000f:F2}mm, inside={basket.InsideCount}, scopeDepth={sc.Depth:F4}/{sc.MaxDepth:F4}");
                        }
                    }
                }

                if (kit != null && kit.djStent != null)
                {
                    QueueKeys(Key.J);
                    yield return null;
                    QueueKeys();
                    yield return null;
                    stentOk = kit.djStent.IsPlaced;
                }
                c9 = gwOk && sheathOk && irrOk && stentOk;
                c9Detail = $"gw={gwOk}, sheath={sheathOk}, irr={irrOk}, stent={stentOk}, localEvents={(recorder != null ? recorder.LocalOnlyEventCount : 0)}";
                Debug.Log($"[SmokeDriver] Check 9 (accessories workflow): {c9} ({c9Detail})");
            }

            if (fm != null && c6)
            {
                double totalAfter = fm.ResidualVolumeMm3 + fm.DustVolumeMm3 + fm.RetrievedVolumeMm3;
                double relAfter = fm.InitialVolumeMm3 > 1e-6 ? Math.Abs(totalAfter - fm.InitialVolumeMm3) / fm.InitialVolumeMm3 : 1.0;
                if (relAfter > 0.001)
                {
                    c6 = false;
                }
                c6Detail += $" | postRetrievalRelErr={relAfter:P4}";
            }

            int recCount = recorder != null ? recorder.RecordedEventCount : 0;
            c8 = recCount > 0;
            c8Detail = $"recordedEvents={recCount}";
            Debug.Log($"[SmokeDriver] Check 8: {c8} ({c8Detail})");

            bool c1 = capturedErrors.Count == 0;

            res.checks.Add(new CheckEntry { id = "1_no_errors", description = "No Error/Exception log lines within 30s", passed = c1, detail = $"errors={capturedErrors.Count}" });
            res.checks.Add(new CheckEntry { id = "2_scope_and_tip", description = "Scope exists and EndoscopeCameraRig tip bound", passed = c2, detail = $"scope={sc != null}, tipBound={rig != null && sc != null && rig.tip == sc.tip}" });
            res.checks.Add(new CheckEntry { id = "3_stone_body", description = "At least one stone has StoneBody", passed = c3, detail = $"initialStones={initialStones.Length}" });
            res.checks.Add(new CheckEntry { id = "4_fragment_manager", description = "FragmentManager present", passed = c4, detail = $"fm={fm != null}" });
            res.checks.Add(new CheckEntry { id = "5_drive_scope", description = "Drive scope forward and assert depth > 0.02m", passed = c5, detail = c5Detail });
            res.checks.Add(new CheckEntry { id = "6_laser_fragment_mass", description = "Laser READY + fire -> fragments > 1 and mass conservation <= 0.1%", passed = c6, detail = c6Detail });
            res.checks.Add(new CheckEntry { id = "7_basket_retrieval", description = "Swap to basket, grip fragment, withdraw -> RetrievedCount >= 1", passed = c7, detail = c7Detail });
            res.checks.Add(new CheckEntry { id = "8_recorder_events", description = "SimulationSessionRecorder recorded events > 0", passed = c8, detail = c8Detail });
            res.checks.Add(new CheckEntry { id = "9_accessories_workflow", description = "Guidewire -> sheath -> scope/laser/basket -> stent workflow", passed = c9 && c6 && c7, detail = c9Detail });

            res.errors.AddRange(capturedErrors);
            res.durationSeconds = Math.Round(Time.realtimeSinceStartup - startRealtime, 2);
            res.passed = c1 && c2 && c3 && c4 && c5 && c6 && c7 && c8 && c9;

            WriteResultAndSignal(SurgicalResultRelative, res);
        }

        private static int FindClosestStoneBranch(PathNetwork net, StoneBody[] stones)
        {
            if (net == null || net.branches == null || net.branches.Count == 0 || stones == null || stones.Length == 0)
            {
                return 0;
            }
            int bestIdx = 0;
            float bestDist = float.MaxValue;
            for (int b = 0; b < net.branches.Count; b++)
            {
                CenterlinePath br = net.branches[b];
                if (br == null || !br.IsValid) continue;
                br.Sample(br.Length, out Vector3 endPos, out _);
                for (int s = 0; s < stones.Length; s++)
                {
                    if (stones[s] == null) continue;
                    float d = Vector3.Distance(endPos, stones[s].transform.position);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestIdx = b;
                    }
                }
            }
            return bestIdx;
        }

        private static StoneBody FindAnyLiveBody(FragmentManager fm)
        {
            if (fm == null) return null;
            foreach (StoneBody b in fm.Bodies)
            {
                if (b != null && !b.IsRetrieved) return b;
            }
            return null;
        }

        private static bool HasExtractableFragment(FragmentManager fm, float maxExtractableSizeM)
        {
            if (fm == null) return false;
            foreach (StoneBody b in fm.Bodies)
            {
                if (b != null && b.isFragment && !b.IsRetrieved && b.MaxExtentM <= maxExtractableSizeM)
                {
                    return true;
                }
            }
            return false;
        }

        private static StoneBody FindBestLaserTarget(FragmentManager fm, Vector3 originWorld, float maxReachM)
        {
            if (fm == null) return null;
            StoneBody bestReachable = null;
            float bestReachableSize = float.MaxValue;
            StoneBody closestAny = null;
            float closestDist = float.MaxValue;

            foreach (StoneBody b in fm.Bodies)
            {
                if (b == null || !b.isFragment || b.IsRetrieved) continue;
                Collider col = b.GetComponent<Collider>();
                Vector3 pt = col != null ? col.ClosestPoint(originWorld) : b.transform.position;
                float d = Vector3.Distance(originWorld, pt);
                if (d < closestDist) { closestDist = d; closestAny = b; }
                if (d <= maxReachM && b.MaxExtentM < bestReachableSize)
                {
                    bestReachableSize = b.MaxExtentM;
                    bestReachable = b;
                }
            }
            return bestReachable != null ? bestReachable : closestAny;
        }

        private static StoneBody FindSmallestLiveFragment(FragmentManager fm)
        {
            if (fm == null) return null;
            StoneBody best = null;
            float bestSize = float.MaxValue;
            foreach (StoneBody b in fm.Bodies)
            {
                if (b != null && b.isFragment && !b.IsRetrieved && b.MaxExtentM < bestSize)
                {
                    bestSize = b.MaxExtentM;
                    best = b;
                }
            }
            return best;
        }

        private static void AimTipAtPoint(ScopeController sc, Vector3 worldTarget)
        {
            if (sc == null || sc.tip == null) return;
            Vector3 dir = (worldTarget - sc.tip.position);
            if (dir.sqrMagnitude > 1e-10f)
            {
                sc.tip.rotation = Quaternion.LookRotation(dir.normalized, sc.tip.up);
            }
        }

        private static void AimChannelAtPoint(ScopeController sc, Vector3 channelOffsetLocal, Vector3 worldTarget)
        {
            if (sc == null || sc.tip == null) return;
            for (int iter = 0; iter < 3; iter++)
            {
                Vector3 ch = sc.tip.TransformPoint(channelOffsetLocal);
                Vector3 dir = worldTarget - ch;
                if (dir.sqrMagnitude <= 1e-10f) break;
                sc.tip.rotation = Quaternion.LookRotation(dir.normalized, sc.tip.up);
            }
        }

        private void WriteResultAndSignal(string relPath, SceneSmokeResult result)
        {
            if (finished) return;
            finished = true;
            string full = Path.GetFullPath(Path.Combine(Application.dataPath, "..", relPath));
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, JsonConvert.SerializeObject(result, Formatting.Indented));
            Debug.Log($"[SmokeDriver] Completed '{result.scene}': passed={result.passed} -> {full}");
        }
    }
}
