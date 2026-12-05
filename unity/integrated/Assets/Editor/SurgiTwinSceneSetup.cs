using SurgiTwin.Core;
using SurgiTwin.Integration;
using SurgiTwin.Surgical;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace SurgiTwin.EditorTools
{
    /// <summary>
    /// Editor helper to idempotently wire SurgiTwin integration components and Session HUD
    /// into the open SurgicalEnvironment scene.
    /// </summary>
    public static class SurgiTwinSceneSetup
    {
        private const string RootObjectName = "SurgiTwinIntegration";
        private const string HudUiRootName = "SurgiTwinSessionHudUI";

        [MenuItem("SurgiTwin/Add Surgical Integration Objects")]
        public static void AddSurgicalIntegrationObjects()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogWarning("SurgiTwinSceneSetup: No valid loaded scene found.");
                return;
            }

            SurgiTwinBuildMenu.EnsureEventSystem(activeScene);
            Canvas canvas = SurgiTwinBuildMenu.EnsureCanvas(activeScene);
            SceneLoader loader = SurgiTwinBuildMenu.EnsureSceneComponent<SceneLoader>(activeScene, "SceneLoader");

            GameObject root = FindOrCreateRoot(activeScene, RootObjectName);

            BackendClient backend = EnsureComponent<BackendClient>(root);
            SimulationSessionRecorder recorder = EnsureComponent<SimulationSessionRecorder>(root);
            EndoscopeCameraRig endoscopeRig = EnsureComponent<EndoscopeCameraRig>(root);
            SessionHud sessionHud = EnsureComponent<SessionHud>(root);

            // Rebuild Session HUD UI cleanly under Canvas (idempotent)
            SurgiTwinBuildMenu.DestroyChildIfExists(canvas.transform, HudUiRootName);
            var hudUiGo = new GameObject(HudUiRootName, typeof(RectTransform));
            hudUiGo.transform.SetParent(canvas.transform, false);
            var hudRt = hudUiGo.GetComponent<RectTransform>();
            hudRt.anchorMin = Vector2.zero;
            hudRt.anchorMax = Vector2.one;
            hudRt.offsetMin = Vector2.zero;
            hudRt.offsetMax = Vector2.zero;

            // Persistent clinical disclaimer label (thin top-centre strip directly below SyntheticBanner)
            TMP_Text disclaimerLabel = SurgiTwinBuildMenu.CreateText(
                hudUiGo.transform,
                "PersistentResearchDisclaimer",
                SessionHud.ResearchDisclaimerText,
                SurgiTwinBuildMenu.MinBannerFontSize,
                FontStyles.Bold,
                SurgiTwinBuildMenu.ColorCyanAccent,
                TextAlignmentOptions.Center,
                new Vector2(0.144f, 0.867f),
                new Vector2(0.698f, 0.909f),
                Vector2.zero,
                Vector2.zero);
            disclaimerLabel.raycastTarget = false;

            // Top-right HUD panel: status chip + buttons + report output (stays strictly above 320x320 endoscope preview)
            GameObject topRightPanel = SurgiTwinBuildMenu.CreatePanel(
                hudUiGo.transform,
                "SessionHudPanel",
                SurgiTwinBuildMenu.ColorNavyBg,
                new Vector2(0.708f, 0.343f),
                new Vector2(0.990f, 0.985f),
                Vector2.zero,
                Vector2.zero);

            TMP_Text statusChip = SurgiTwinBuildMenu.CreateText(
                topRightPanel.transform,
                "SessionStatusChip",
                "Patient: - | Study: -\nSession: pending | Events: 0 | OFFLINE",
                SurgiTwinBuildMenu.MinBodyFontSize,
                FontStyles.Bold,
                SurgiTwinBuildMenu.ColorCyanAccent,
                TextAlignmentOptions.TopLeft,
                new Vector2(0.04f, 0.78f),
                new Vector2(0.96f, 0.97f),
                Vector2.zero,
                Vector2.zero);

            Button endReportBtn = SurgiTwinBuildMenu.CreateButton(
                topRightPanel.transform,
                "EndSessionAndReportButton",
                "End session and generate report",
                SurgiTwinBuildMenu.ColorBluePrimary,
                new Vector2(0.04f, 0.62f),
                new Vector2(0.96f, 0.75f),
                Vector2.zero,
                Vector2.zero);

            Button backBtn = SurgiTwinBuildMenu.CreateButton(
                topRightPanel.transform,
                "BackToPatientListButton",
                "Back to patient list",
                SurgiTwinBuildMenu.ColorNavySecondary,
                new Vector2(0.04f, 0.47f),
                new Vector2(0.96f, 0.60f),
                Vector2.zero,
                Vector2.zero);

            TMP_Text reportOutput = SurgiTwinBuildMenu.CreateText(
                topRightPanel.transform,
                "ReportOutputText",
                string.Empty,
                SurgiTwinBuildMenu.MinBodyFontSize,
                FontStyles.Normal,
                SurgiTwinBuildMenu.ColorWhiteText,
                TextAlignmentOptions.TopLeft,
                new Vector2(0.04f, 0.03f),
                new Vector2(0.96f, 0.44f),
                Vector2.zero,
                Vector2.zero);

            // Wire SimulationSessionRecorder
            var recSo = new SerializedObject(recorder);
            SerializedProperty recBackendProp = recSo.FindProperty("backendClient");
            if (recBackendProp != null)
            {
                recBackendProp.objectReferenceValue = backend;
            }
            recSo.ApplyModifiedPropertiesWithoutUndo();

            // Wire EndoscopeCameraRig and apply polished SurgicalEnvironment layout
            if (Camera.main != null)
            {
                var rigSo = new SerializedObject(endoscopeRig);
                SerializedProperty mainCamProp = rigSo.FindProperty("mainCamera");
                if (mainCamProp != null && mainCamProp.objectReferenceValue == null)
                {
                    mainCamProp.objectReferenceValue = Camera.main;
                    rigSo.ApplyModifiedPropertiesWithoutUndo();
                }
            }
            SurgiTwinBuildMenu.PolishSurgicalEnvironmentLayout(activeScene, canvas);

            // Wire SessionHud
            var hudSo = new SerializedObject(sessionHud);
            hudSo.FindProperty("backendClient").objectReferenceValue = backend;
            hudSo.FindProperty("recorder").objectReferenceValue = recorder;
            hudSo.FindProperty("sceneLoader").objectReferenceValue = loader;
            hudSo.FindProperty("statusChipText").objectReferenceValue = statusChip;
            hudSo.FindProperty("disclaimerText").objectReferenceValue = disclaimerLabel;
            hudSo.FindProperty("reportOutputText").objectReferenceValue = reportOutput;
            hudSo.FindProperty("endAndReportButton").objectReferenceValue = endReportBtn;
            hudSo.FindProperty("backToPatientsButton").objectReferenceValue = backBtn;
            hudSo.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.MarkSceneDirty(activeScene);
            Selection.activeGameObject = root;
            Debug.Log($"SurgiTwinSceneSetup: Integration objects and SessionHud ensured on '{RootObjectName}' in scene '{activeScene.name}'.");
        }

        private static GameObject FindOrCreateRoot(Scene scene, string objectName)
        {
            foreach (GameObject go in scene.GetRootGameObjects())
            {
                if (go.name == objectName)
                {
                    return go;
                }
            }

            var created = new GameObject(objectName);
            SceneManager.MoveGameObjectToScene(created, scene);
            Undo.RegisterCreatedObjectUndo(created, "Create " + objectName);
            return created;
        }

        private static T EnsureComponent<T>(GameObject target) where T : Component
        {
            T existing = target.GetComponent<T>();
            if (existing != null)
            {
                return existing;
            }

            return Undo.AddComponent<T>(target);
        }
    }
}
