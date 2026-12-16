using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using SurgiTwin.Simulation.Anatomy;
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
    public class L2L3PackageVarietyTests
    {
        private string tempRoot;
        private readonly List<GameObject> spawned = new List<GameObject>();
        private readonly List<InputDevice> disabledKeyboards = new List<InputDevice>();
        private Keyboard virtualKb;
        private InputSettings.BackgroundBehavior prevBg;
        private bool prevRunInBg;
#if UNITY_EDITOR
        private InputSettings.EditorInputBehaviorInPlayMode prevEditorInput;
#endif

        [OneTimeSetUp]
        public void BuildTempPackages()
        {
            string repoRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", ".."));
            string pyExe = Path.Combine(repoRoot, "kits_pipeline", ".venv", "Scripts", "python.exe");
            string ctPath = Path.Combine(repoRoot, "kits_pipeline", "data", "sample", "kits23_case_00064", "imaging.nii.gz");
            string maskPath = Path.Combine(repoRoot, "kits_pipeline", "data", "sample", "kits23_case_00064", "segmentation.nii.gz");

            if (!File.Exists(pyExe) || !File.Exists(ctPath) || !File.Exists(maskPath))
            {
                Assert.Ignore("KiTS23 sample or kits_pipeline .venv missing; skipping L2/L3 package build PlayMode tests.");
                return;
            }

            tempRoot = Path.Combine(Path.GetTempPath(), "surgitwin_l2l3_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempRoot);

            string scriptPath = Path.Combine(tempRoot, "gen_pkgs.py");
            File.WriteAllText(scriptPath,
                "import sys, pathlib\n" +
                $"sys.path.insert(0, r'{Path.Combine(repoRoot, "kits_pipeline")}')\n" +
                "from core.io_loader import load_nifti\n" +
                "from core.meshing import KITS23_LABELS\n" +
                "from core.segmentation import load_and_align_mask\n" +
                "from core.package_builder import build_patient_model_package\n" +
                $"vol = load_nifti(r'{ctPath}')\n" +
                $"mask, _, _ = load_and_align_mask(r'{maskPath}', vol, label_names=KITS23_LABELS)\n" +
                $"out_base = pathlib.Path(r'{tempRoot}')\n" +
                "for c in ('upper', 'middle', 'lower'):\n" +
                "    build_patient_model_package(vol, mask, KITS23_LABELS, out_base / f'calyx_{c}', 'ST-L2PM', f'STUDY-{c.upper()}', 'PlayMode L2', 'expert_annotation', True, True, smoothing_iters=2, decimate_ratio=0.35, stone_calyx=c, stone_seed=42)\n" +
                "build_patient_model_package(vol, mask, KITS23_LABELS, out_base / 'no_patho', 'ST-L3PM', 'STUDY-NOPATHO', 'PlayMode L3', 'expert_annotation', True, True, smoothing_iters=2, decimate_ratio=0.35, include_tumor=False, include_cyst=False)\n");

            var psi = new ProcessStartInfo
            {
                FileName = pyExe,
                Arguments = $"\"{scriptPath}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using (Process p = Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                Assert.IsTrue(p.WaitForExit(120000), "Timed out building KiTS23 temp packages for L2/L3 tests.");
                Assert.AreEqual(0, p.ExitCode, $"Python builder failed: {stdout}\n{stderr}");
            }
        }

        [OneTimeTearDown]
        public void CleanupTempPackages()
        {
            if (!string.IsNullOrEmpty(tempRoot) && Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }

        [SetUp]
        public void SetUpInput()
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
            virtualKb = InputSystem.AddDevice<Keyboard>("L2L3TestKb");
            virtualKb.MakeCurrent();
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
            if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);
        }

        [TearDown]
        public void TearDownScene()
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
            Application.runInBackground = prevRunInBg;

            for (int i = spawned.Count - 1; i >= 0; i--)
            {
                if (spawned[i] != null) Object.DestroyImmediate(spawned[i]);
            }
            spawned.Clear();
            LumenGuard.Current = null;
            if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);
        }

        [UnityTest]
        public IEnumerator L2_ThreeCalyxPackages_LoadWithoutLumenWarning_AndScopeReachesStoneWithin3Mm()
        {
            string[] calyces = { "upper", "middle", "lower" };
            Key[] keys = { Key.Digit1, Key.Digit2, Key.Digit3 };

            for (int c = 0; c < calyces.Length; c++)
            {
                if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);

                var fmGo = new GameObject("L2FragMgr_" + calyces[c]);
                spawned.Add(fmGo);
                var fm = fmGo.AddComponent<FragmentManager>();
                fm.showHud = false;

                var loaderGo = new GameObject("L2Loader_" + calyces[c]);
                loaderGo.SetActive(false);
                spawned.Add(loaderGo);
                var loader = loaderGo.AddComponent<PatientModelLoader>();
                loader.side = KidneySide.Left;
                loader.packageFolder = Path.Combine(tempRoot, "calyx_" + calyces[c]);
                loader.disableTestAnatomy = false;
                loader.assignToScope = false;
                loader.showBanner = false;
                loader.loadOnAwake = false;
                loaderGo.SetActive(true);

                var lumenWarnings = new List<string>();
                Application.LogCallback cb = (cond, _, type) =>
                {
                    if ((type == LogType.Warning || type == LogType.Error) &&
                        cond.IndexOf("not fully inside the lumen", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        lumenWarnings.Add(cond);
                    }
                };
                Application.logMessageReceived += cb;
                try { loader.Load(); }
                finally { Application.logMessageReceived -= cb; }
                yield return null;

                Assert.IsEmpty(lumenWarnings, $"Stone outside lumen warning for calyx '{calyces[c]}': {string.Join("; ", lumenWarnings)}");
                Assert.GreaterOrEqual(fm.Bodies.Count, 1, $"Stone not spawned for calyx '{calyces[c]}'.");
                StoneBody stone = fm.Bodies[0];
                Vector3 stonePos = stone.transform.position;

                var scopeGo = new GameObject("L2Scope_" + calyces[c]);
                scopeGo.SetActive(false);
                spawned.Add(scopeGo);
                var scope = scopeGo.AddComponent<ScopeController>();
                scope.network = loader.Network;
                scope.path = loader.Network.trunk;
                scope.collisionEnabled = false; // test centerline reachability directly
                scope.showDebugHud = false;
                scope.advanceSpeed = 0.25f;
                scope.acceleration = 2.0f;
                scopeGo.SetActive(true);
                yield return null;

                // 1. Advance along main ureter path to renal pelvis junction
                float junction = loader.Network.trunk.Length;
                float tEnd = Time.realtimeSinceStartup + 3f;
                while (scope.Depth < junction - 0.004f && Time.realtimeSinceStartup < tEnd)
                {
                    InputSystem.QueueStateEvent(virtualKb, new KeyboardState(Key.W));
                    yield return null;
                }
                InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
                yield return null;

                // 2. Select matching calyx via Digit1/Digit2/Digit3 key
                InputSystem.QueueStateEvent(virtualKb, new KeyboardState(keys[c]));
                yield return null;
                InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
                yield return null;
                Assert.AreEqual(c, scope.ActiveBranch, $"Failed to switch to branch {c} ({calyces[c]}) via {keys[c]}.");

                // 3. Advance to stone along the truncated calyx path
                tEnd = Time.realtimeSinceStartup + 3f;
                while (scope.Depth < scope.MaxDepth - 0.0005f && Time.realtimeSinceStartup < tEnd)
                {
                    InputSystem.QueueStateEvent(virtualKb, new KeyboardState(Key.W));
                    yield return null;
                }
                InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
                yield return null;

                float distToCenterMm = Vector3.Distance(scope.tip.position, stonePos) * 1000f;
                Collider stoneCol = stone.GetComponentInChildren<Collider>();
                float distToSurfaceMm = stoneCol != null
                    ? Vector3.Distance(scope.tip.position, stoneCol.ClosestPoint(scope.tip.position)) * 1000f
                    : distToCenterMm;
                Debug.Log($"[L2PlayMode] calyx={calyces[c]} distCenter={distToCenterMm:F2}mm distSurface={distToSurfaceMm:F2}mm");
                Assert.LessOrEqual(Mathf.Min(distToCenterMm, distToSurfaceMm), 3.05f,
                    $"Scope tip did not reach within 3 mm of stone in calyx '{calyces[c]}' (center={distToCenterMm:F2}mm, surf={distToSurfaceMm:F2}mm).");

                Object.DestroyImmediate(scopeGo);
                Object.DestroyImmediate(loaderGo);
                Object.DestroyImmediate(fmGo);
            }
        }

        [UnityTest]
        public IEnumerator L3_PackageWithoutTumorAndCyst_LoadsWithZeroErrors()
        {
            string noPathoDir = Path.Combine(tempRoot, "no_patho");
            Assert.IsTrue(Directory.Exists(noPathoDir));
            Assert.IsFalse(File.Exists(Path.Combine(noPathoDir, "tumor.glb")));
            Assert.IsFalse(File.Exists(Path.Combine(noPathoDir, "cyst.glb")));

            Type mlType = Type.GetType("SurgiTwin.Integration.ModelLoader, Assembly-CSharp");
            Type pmlType = Type.GetType("SurgiTwin.Integration.PatientModelPackageLoader, Assembly-CSharp");
            Assert.NotNull(mlType);
            Assert.NotNull(pmlType);

            var rootGo = new GameObject("L3PatientRoot");
            spawned.Add(rootGo);
            Component ml = rootGo.AddComponent(mlType);
            Component pml = rootGo.AddComponent(pmlType);

            mlType.GetField("patientRoot", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(ml, rootGo.transform);
            pmlType.GetField("modelLoader", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(pml, ml);
            pmlType.GetField("loadOnStart", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(pml, false);

            var errors = new List<string>();
            Application.LogCallback cb = (cond, _, type) =>
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                {
                    errors.Add(cond);
                }
            };
            Application.logMessageReceived += cb;
            Task<bool> task = null;
            try
            {
                var m = pmlType.GetMethod("LoadPackageAsync");
                task = (Task<bool>)m.Invoke(pml, new object[] { noPathoDir });
                while (!task.IsCompleted) yield return null;
            }
            finally
            {
                Application.logMessageReceived -= cb;
            }

            Assert.IsNotNull(task);
            Assert.IsTrue(task.Result, "LoadPackageAsync should return true when tumour/cyst are intentionally absent.");
            Assert.IsEmpty(errors, "Unexpected errors loading package without tumour/cyst: " + string.Join("; ", errors));

            var roots = (IReadOnlyDictionary<string, GameObject>)pmlType.GetProperty("LoadedStructureRoots").GetValue(pml);
            Assert.IsTrue(roots.ContainsKey("kidney_left"));
            Assert.IsTrue(roots.ContainsKey("stone_001"));
            Assert.IsFalse(roots.ContainsKey("tumor"));
            Assert.IsFalse(roots.ContainsKey("cyst"));
        }
    }
}
