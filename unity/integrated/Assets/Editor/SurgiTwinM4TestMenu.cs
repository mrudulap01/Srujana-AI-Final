using UnityEditor;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace SurgiTwin.EditorTools
{
    /// <summary>
    /// Interactive Editor menu triggers for Member 4 EditMode and PlayMode NUnit suites.
    /// In batchmode, invoke Unity directly with:
    ///   -runTests -testPlatform EditMode -testResults "docs/logs/m4_phase2_editmode.xml"
    ///   -runTests -testPlatform PlayMode -testResults "docs/logs/m4_phase2_playmode.xml"
    /// </summary>
    public static class SurgiTwinM4TestMenu
    {
        [MenuItem("SurgiTwin/Run M4 EditMode Tests", false, 300)]
        public static void RunEditModeTests()
        {
            ExecuteTests(TestMode.EditMode);
        }

        [MenuItem("SurgiTwin/Run M4 PlayMode Tests", false, 301)]
        public static void RunPlayModeTests()
        {
            ExecuteTests(TestMode.PlayMode);
        }

        private static void ExecuteTests(TestMode mode)
        {
            var api = ScriptableObject.CreateInstance<TestRunnerApi>();
            api.Execute(new ExecutionSettings(new Filter { testMode = mode }));
        }
    }
}
