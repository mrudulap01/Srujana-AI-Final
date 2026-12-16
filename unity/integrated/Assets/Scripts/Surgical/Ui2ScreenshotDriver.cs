using System;
using System.Collections;
using System.IO;
using SurgiTwin.CameraControl;
using SurgiTwin.Core;
using SurgiTwin.Integration;
using SurgiTwin.Patient;
using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Instruments;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SurgiTwin.Surgical
{
    /// <summary>
    /// Captures the 5 verification screenshots cleanly when launched with
    /// '-capture-screens <dir>' (and optional '-capture-model <packageDir>').
    /// Does nothing during normal simulator launches.
    /// </summary>
    public class Ui2ScreenshotDriver : MonoBehaviour
    {
        private static bool started;
        private string outDir;
        private string modelDir;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoStartIfRequested()
        {
            if (started) return;
            string[] args = Environment.GetCommandLineArgs();
            string outArg = GetArg(args, "-capture-screens");
            if (string.IsNullOrWhiteSpace(outArg)) return;

            started = true;
            string modelArg = GetArg(args, "-capture-model");
            var go = new GameObject("Ui2ScreenshotDriver");
            DontDestroyOnLoad(go);
            var driver = go.AddComponent<Ui2ScreenshotDriver>();
            driver.outDir = outArg;
            driver.modelDir = modelArg;
        }

        private static string GetArg(string[] args, string flag)
        {
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }
            return null;
        }

        private IEnumerator Start()
        {
            Directory.CreateDirectory(outDir);
            Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);

            string folder = modelDir;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                folder = Path.Combine(Application.streamingAssetsPath, "TestModels", "patient_model_TEST");
            }

            SessionContext.SelectedPatient = new PatientRecord
            {
                patient_id = "ST-L5DEMO",
                sex = "U",
            };
            SessionContext.SelectedStudy = new StudyRecord
            {
                patient_id = "ST-L5DEMO",
                study_id = "STUDY-L5DEMO",
                model_status = "ready",
                model_folder = folder,
            };
            SessionContext.ModelFolder = folder;

            if (SceneManager.GetActiveScene().name != SceneLoader.SurgicalEnvironmentScene)
            {
                AsyncOperation op = SceneManager.LoadSceneAsync(SceneLoader.SurgicalEnvironmentScene, LoadSceneMode.Single);
                while (!op.isDone) yield return null;
            }

            float waitTimeout = Time.realtimeSinceStartup + 25f;
            PatientModelPackageLoader pkgLoader = null;
            PackageScopeAnatomy pkgAnatomy = null;
            while (Time.realtimeSinceStartup < waitTimeout)
            {
                if (pkgLoader == null) pkgLoader = FindFirstObjectByType<PatientModelPackageLoader>();
                if (pkgAnatomy == null) pkgAnatomy = FindFirstObjectByType<PackageScopeAnatomy>();
                if (pkgLoader != null && pkgLoader.State == PackageState.Loaded && pkgAnatomy != null && pkgAnatomy.BuiltScope != null)
                {
                    break;
                }
                yield return null;
            }

            // Let lights/Taubin smoothing/framing settle cleanly
            for (int i = 0; i < 12; i++) yield return null;

            ScopeController scope = FindFirstObjectByType<ScopeController>();
            FluidSimulationManager fluid = FindFirstObjectByType<FluidSimulationManager>();
            SimulationControlPanel panel = FindFirstObjectByType<SimulationControlPanel>(FindObjectsInactive.Include);
            EndoscopeCameraRig rig = FindFirstObjectByType<EndoscopeCameraRig>(FindObjectsInactive.Include);
            OrbitCameraController orbit = FindFirstObjectByType<OrbitCameraController>(FindObjectsInactive.Include);

            // Advance scope to renal pelvis junction and enter targeted calyx near stone so endoscope preview is rich
            if (scope != null && scope.network != null && scope.network.trunk != null)
            {
                var stepMethod = typeof(ScopeController).GetMethod("CommitPose", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                float jDepth = scope.network.trunk.Length;
                if (stepMethod != null)
                {
                    stepMethod.Invoke(scope, new object[] { jDepth, 0f, 0f });
                    yield return null;
                }
                int targetBranch = 0;
                for (int b = 0; b < scope.network.branches.Count; b++)
                {
                    if (scope.network.NameOf(b).IndexOf("Middle", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        targetBranch = b;
                        break;
                    }
                }
                scope.TrySelectPath(targetBranch);
                yield return null;
                if (stepMethod != null && scope.path != null)
                {
                    float viewDepth = Mathf.Max(0f, scope.MaxDepth - 0.004f);
                    stepMethod.Invoke(scope, new object[] { viewDepth, 0f, 0f });
                }
            }

            for (int i = 0; i < 6; i++) yield return null;

            // 1. Menu closed
            if (panel != null) panel.SetExpanded(false);
            if (rig != null) rig.ResetWindow();
            for (int i = 0; i < 16; i++) yield return null;
            yield return CaptureFrame(Path.Combine(outDir, "menu_closed.png"));

            // 2. Menu open
            if (panel != null)
            {
                panel.SetExpanded(true);
                panel.OpenAccordion(SimulationControlPanel.AccordionSection.Instruments);
            }
            yield return WaitUnscaled(0.28f);
            yield return CaptureFrame(Path.Combine(outDir, "menu_open.png"));

            // 3. Resized camera window (menu closed)
            if (panel != null) panel.SetExpanded(false);
            yield return WaitUnscaled(0.25f);
            if (rig != null)
            {
                rig.BeginWindowDrag(true);
                rig.DragWindowResize(new Vector2(-220f, 220f));
                rig.EndWindowDrag(true);
            }
            for (int i = 0; i < 8; i++) yield return null;
            yield return CaptureFrame(Path.Combine(outDir, "resized_camera.png"));

            if (rig != null) rig.ResetWindow();
            for (int i = 0; i < 4; i++) yield return null;

            // 4. Kidney close-up
            if (orbit != null)
            {
                orbit.ZoomBy(5.5f);
            }
            for (int i = 0; i < 8; i++) yield return null;
            yield return CaptureFrame(Path.Combine(outDir, "kidney_closeup.png"));

            // 5. Irrigation ON + particles + haze
            if (orbit != null) orbit.ResetView();
            if (fluid != null)
            {
                if (fluid.instrumentKit != null && fluid.instrumentKit.irrigation != null)
                {
                    fluid.instrumentKit.irrigation.SetPump(true);
                    fluid.instrumentKit.irrigation.SetPressureCmH2O(140f);
                }
                fluid.Visibility.AddDustM3(2.4e-8f);
            }
            if (panel != null)
            {
                panel.SetExpanded(true);
                panel.OpenAccordion(SimulationControlPanel.AccordionSection.Instruments);
            }
            float simEnd = Time.realtimeSinceStartup + 0.55f;
            while (Time.realtimeSinceStartup < simEnd)
            {
                if (fluid != null) fluid.StepModel(0.02f, Time.time);
                yield return null;
            }
            yield return CaptureFrame(Path.Combine(outDir, "irrigation_on.png"));

            Debug.Log("[Ui2ScreenshotDriver] Captured all 5 verification screenshots to " + outDir);
            Application.Quit(0);
        }

        private static IEnumerator WaitUnscaled(float sec)
        {
            float until = Time.realtimeSinceStartup + sec;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        private static IEnumerator CaptureFrame(string filePath)
        {
            yield return new WaitForEndOfFrame();
            Texture2D tex = ScreenCapture.CaptureScreenshotAsTexture();
            try
            {
                byte[] png = tex.EncodeToPNG();
                File.WriteAllBytes(filePath, png);
                Debug.Log($"[Ui2ScreenshotDriver] Saved {filePath} ({tex.width}x{tex.height})");
            }
            finally
            {
                Destroy(tex);
            }
        }
    }
}
