using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using SurgiTwin.Surgical;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SurgiTwin.EditorTools
{
    /// <summary>
    /// Phase 9 automated Play-mode smoke test runner.
    /// Survives Domain Reload on Play via SessionState + Temp marker files and writes
    /// docs/logs/smoke_test_result.json.
    /// Run via:
    ///   Unity.exe -batchmode -projectPath ... -executeMethod SurgiTwin.EditorTools.SmokeTestRunner.RunAll
    /// </summary>
    [InitializeOnLoad]
    public static class SmokeTestRunner
    {
        private const string ActiveKey = "SurgiTwin_Smoke_Active";
        private const string StageKey = "SurgiTwin_Smoke_Stage";
        private const string StartTimeKey = "SurgiTwin_Smoke_StageStart";

        private const string SurgicalScenePath = "Assets/Scenes/SurgicalEnvironment.unity";
        private const string SandboxScenePath = "Assets/Scenes/Sandbox.unity";

        static SmokeTestRunner()
        {
            EditorApplication.update += OnEditorUpdate;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (SessionState.GetBool(ActiveKey, false) && change == PlayModeStateChange.EnteredPlayMode)
            {
                SessionState.SetString(StartTimeKey, DateTime.UtcNow.Ticks.ToString());
            }
        }

        [MenuItem("SurgiTwin/Run Smoke Test")]
        public static void RunAll()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            CleanupTempFiles(projectRoot);

            SessionState.SetBool(ActiveKey, true);
            StartStage(projectRoot, "SurgicalEnvironment", SurgicalScenePath);
        }

        private static void StartStage(string projectRoot, string stageName, string scenePath)
        {
            string modeFile = Path.Combine(projectRoot, SurgiTwinSmokeDriver.ModeFileRelative);
            Directory.CreateDirectory(Path.GetDirectoryName(modeFile));
            File.WriteAllText(modeFile, stageName);

            SessionState.SetString(StageKey, stageName);
            SessionState.SetString(StartTimeKey, DateTime.UtcNow.Ticks.ToString());

            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            Debug.Log($"[SmokeTestRunner] Entering Play Mode for '{stageName}'...");
            EditorApplication.isPlaying = true;
        }

        private static void OnEditorUpdate()
        {
            if (!SessionState.GetBool(ActiveKey, false))
            {
                return;
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string stage = SessionState.GetString(StageKey, "");

            if (stage == "SurgicalEnvironment")
            {
                string resPath = Path.Combine(projectRoot, SurgiTwinSmokeDriver.SurgicalResultRelative);
                if (File.Exists(resPath))
                {
                    if (EditorApplication.isPlaying)
                    {
                        EditorApplication.isPlaying = false;
                        return;
                    }
                    // Returned to Edit mode: advance to Sandbox stage
                    StartStage(projectRoot, "Sandbox", SandboxScenePath);
                    return;
                }
            }
            else if (stage == "Sandbox")
            {
                string resPath = Path.Combine(projectRoot, SurgiTwinSmokeDriver.SandboxResultRelative);
                if (File.Exists(resPath))
                {
                    if (EditorApplication.isPlaying)
                    {
                        EditorApplication.isPlaying = false;
                        return;
                    }
                    FinalizeAndExit(projectRoot);
                    return;
                }
            }

            // Safety timeout (120s per stage in Play mode) so batchmode never hangs indefinitely
            if (long.TryParse(SessionState.GetString(StartTimeKey, "0"), out long ticks) && ticks > 0)
            {
                double elapsed = (DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc)).TotalSeconds;
                if (elapsed > 120.0)
                {
                    Debug.LogError($"[SmokeTestRunner] Stage '{stage}' timed out after {elapsed:F1}s.");
                    if (EditorApplication.isPlaying)
                    {
                        EditorApplication.isPlaying = false;
                        return;
                    }
                    FinalizeAndExit(projectRoot, timeoutStage: stage);
                }
            }
        }

        private static void FinalizeAndExit(string projectRoot, string timeoutStage = null)
        {
            SessionState.SetBool(ActiveKey, false);
            SessionState.EraseString(StageKey);
            SessionState.EraseString(StartTimeKey);

            string modeFile = Path.Combine(projectRoot, SurgiTwinSmokeDriver.ModeFileRelative);
            if (File.Exists(modeFile)) File.Delete(modeFile);

            var scenes = new List<SurgiTwinSmokeDriver.SceneSmokeResult>();
            bool surgPass = TryReadResult(Path.Combine(projectRoot, SurgiTwinSmokeDriver.SurgicalResultRelative), out var surgRes);
            bool sbPass = TryReadResult(Path.Combine(projectRoot, SurgiTwinSmokeDriver.SandboxResultRelative), out var sbRes);

            if (surgRes != null) scenes.Add(surgRes);
            if (sbRes != null) scenes.Add(sbRes);

            bool allPassed = surgPass && sbPass && string.IsNullOrEmpty(timeoutStage);

            var report = new
            {
                timestamp_utc = DateTime.UtcNow.ToString("o"),
                overall_passed = allPassed,
                timeout_stage = timeoutStage,
                scenes = scenes
            };

            string repoRoot = Path.GetFullPath(Path.Combine(projectRoot, "..", ".."));
            string outPath = Path.Combine(repoRoot, "docs", "logs", "smoke_test_result.json");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, JsonConvert.SerializeObject(report, Formatting.Indented));
            Debug.Log($"[SmokeTestRunner] Wrote {outPath} | overall_passed={allPassed}");

            if (Application.isBatchMode)
            {
                EditorApplication.Exit(allPassed ? 0 : 1);
            }
        }

        private static bool TryReadResult(string path, out SurgiTwinSmokeDriver.SceneSmokeResult res)
        {
            res = null;
            if (!File.Exists(path)) return false;
            res = JsonConvert.DeserializeObject<SurgiTwinSmokeDriver.SceneSmokeResult>(File.ReadAllText(path));
            return res != null && res.passed;
        }

        private static void CleanupTempFiles(string projectRoot)
        {
            foreach (string rel in new[]
            {
                SurgiTwinSmokeDriver.ModeFileRelative,
                SurgiTwinSmokeDriver.SurgicalResultRelative,
                SurgiTwinSmokeDriver.SandboxResultRelative
            })
            {
                string full = Path.Combine(projectRoot, rel);
                if (File.Exists(full)) File.Delete(full);
            }
        }
    }
}
