using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SurgiTwin.Simulation.Validation
{
    /// <summary>
    /// Reads the human-controlled ValidationStatus gate.
    /// Programmatic callers must treat all outputs as "simulated, uncalibrated" unless a human
    /// explicitly signs off and updates ValidationStatus.json per docs/VALIDATION_PLAN.md.
    /// </summary>
    public static class ValidationStatus
    {
        public const string DefaultStatus = "uncalibrated";
        public const string DefaultDisplayLabel = "simulated, uncalibrated";
        public const string RelativeJsonPath = "Assets/Scripts/Simulation/Validation/ValidationStatus.json";

        public static string ReadStatus(string overridePath = null)
        {
            string path = ResolvePath(overridePath);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return DefaultStatus;
            try
            {
                JObject obj = JObject.Parse(File.ReadAllText(path));
                string status = obj["status"]?.ToString()?.Trim();
                return string.IsNullOrEmpty(status) ? DefaultStatus : status;
            }
            catch
            {
                return DefaultStatus;
            }
        }

        public static string ReadDisplayLabel(string overridePath = null)
        {
            string status = ReadStatus(overridePath);
            if (!string.Equals(status, DefaultStatus, StringComparison.OrdinalIgnoreCase))
            {
                return $"simulated ({status})";
            }
            return DefaultDisplayLabel;
        }

        private static string ResolvePath(string overridePath)
        {
            if (!string.IsNullOrEmpty(overridePath)) return overridePath;
#if UNITY_EDITOR
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string editorPath = Path.Combine(projectRoot, RelativeJsonPath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(editorPath)) return editorPath;
#endif
            string streaming = Path.Combine(Application.streamingAssetsPath, "ValidationStatus.json");
            return File.Exists(streaming) ? streaming : null;
        }
    }
}
