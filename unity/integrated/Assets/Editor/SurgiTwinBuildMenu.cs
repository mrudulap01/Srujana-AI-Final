using System.Collections.Generic;
using SurgiTwin.CameraControl;
using SurgiTwin.Core;
using SurgiTwin.Integration;
using SurgiTwin.Patient;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Surgical;
using TMPro;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace SurgiTwin.EditorTools
{
    /// <summary>
    /// Shared Editor UI helpers and menu commands for registering build scenes,
    /// building MainMenu / PatientSelection UI, and polishing canvases across scenes.
    /// </summary>
    public static class SurgiTwinBuildMenu
    {
        // Web console palette: navy #0A1128, panel #111C3D, slate #1E2D5A, blue #1F6FEB, cyan #22D3EE, white
        internal static readonly Color ColorNavyBg = new Color(0.039f, 0.067f, 0.157f, 0.94f);
        internal static readonly Color ColorNavyPanel = new Color(0.067f, 0.110f, 0.239f, 0.95f);
        internal static readonly Color ColorNavySecondary = new Color(0.118f, 0.176f, 0.353f, 1f);
        internal static readonly Color ColorBluePrimary = new Color(0.122f, 0.435f, 0.922f, 1f);
        internal static readonly Color ColorCyanAccent = new Color(0.133f, 0.827f, 0.933f, 1f);
        internal static readonly Color ColorWhiteText = Color.white;

        internal static readonly Vector2 ReferenceResolution = new Vector2(1920f, 1080f);
        internal const float ReferenceMatchWidthOrHeight = 0.5f;

        internal const float MinBodyFontSize = 22f;
        internal const float MinButtonFontSize = 24f;
        internal const float MinBannerFontSize = 24f;
        internal const float MinTitleFontSize = 40f;

        private static readonly string[] RequiredBuildScenePaths =
        {
            "Assets/Scenes/MainMenu.unity",
            "Assets/Scenes/PatientSelection.unity",
            "Assets/Scenes/SurgicalEnvironment.unity",
            "Assets/Scenes/Sandbox.unity"
        };

        [MenuItem("SurgiTwin/Register Scenes")]
        public static void RegisterScenes()
        {
            var scenes = new List<EditorBuildSettingsScene>();
            foreach (string path in RequiredBuildScenePaths)
            {
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (string.IsNullOrEmpty(guid))
                {
                    Debug.LogWarning($"SurgiTwinBuildMenu: Scene not found at '{path}', skipping.");
                    continue;
                }

                scenes.Add(new EditorBuildSettingsScene(path, true));
            }

            EditorBuildSettings.scenes = scenes.ToArray();
            AssetDatabase.SaveAssets();
            Debug.Log($"SurgiTwinBuildMenu: Registered {scenes.Count} scene(s) in EditorBuildSettings.");
        }

        [MenuItem("SurgiTwin/Build Main Menu")]
        public static void BuildMainMenu()
        {
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded || scene.name != SceneLoader.MainMenuScene)
            {
                Debug.LogWarning($"SurgiTwinBuildMenu: Open '{SceneLoader.MainMenuScene}.unity' before running Build Main Menu (active: '{scene.name}').");
                return;
            }

            EnsureEventSystem(scene);
            Canvas canvas = EnsureCanvas(scene);
            SceneLoader loader = EnsureSceneComponent<SceneLoader>(scene, "SceneLoader");

            DestroyChildIfExists(canvas.transform, "SurgiTwinMainMenuUI");

            GameObject root = CreatePanel(canvas.transform, "SurgiTwinMainMenuUI", ColorNavyBg,
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            CreateText(root.transform, "TitleText", "SurgiTwin - RIRS research prototype", 44f, FontStyles.Bold, ColorWhiteText,
                TextAlignmentOptions.Center, new Vector2(0.08f, 0.66f), new Vector2(0.92f, 0.86f), Vector2.zero, Vector2.zero);

            Button startBtn = CreateButton(root.transform, "StartButton", "Start", ColorBluePrimary,
                new Vector2(0.35f, 0.48f), new Vector2(0.65f, 0.59f), Vector2.zero, Vector2.zero, 26f);
            UnityEventTools.AddVoidPersistentListener(startBtn.onClick, loader.LoadPatientSelection);

            Button quitBtn = CreateButton(root.transform, "QuitButton", "Quit", ColorNavySecondary,
                new Vector2(0.35f, 0.33f), new Vector2(0.65f, 0.44f), Vector2.zero, Vector2.zero, 26f);
            UnityEventTools.AddVoidPersistentListener(quitBtn.onClick, loader.QuitApplication);

            CreateText(root.transform, "FooterDisclaimer", "Research prototype - not for clinical use", MinBannerFontSize, FontStyles.Bold,
                ColorCyanAccent, TextAlignmentOptions.Center,
                new Vector2(0.08f, 0.06f), new Vector2(0.92f, 0.14f), Vector2.zero, Vector2.zero);

            PolishMainMenuLayout(canvas);
            EditorSceneManager.MarkSceneDirty(scene);
            Debug.Log("SurgiTwinBuildMenu: Built SurgiTwinMainMenuUI in MainMenu.");
        }

        [MenuItem("SurgiTwin/Build Patient Selection UI")]
        public static void BuildPatientSelectionUi()
        {
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded || scene.name != SceneLoader.PatientSelectionScene)
            {
                Debug.LogWarning($"SurgiTwinBuildMenu: Open '{SceneLoader.PatientSelectionScene}.unity' before running Build Patient Selection UI (active: '{scene.name}').");
                return;
            }

            EnsureEventSystem(scene);
            Canvas canvas = EnsureCanvas(scene);
            SceneLoader loader = EnsureSceneComponent<SceneLoader>(scene, "SceneLoader");
            BackendClient backend = EnsureSceneComponent<BackendClient>(scene, "BackendClient");
            PatientSelectionController controller = EnsureSceneComponent<PatientSelectionController>(scene, "PatientSelectionController");

            DestroyChildIfExists(canvas.transform, "SurgiTwinPatientSelectionUI");

            GameObject root = CreatePanel(canvas.transform, "SurgiTwinPatientSelectionUI", ColorNavyBg,
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            // Top bar: title + status chip
            CreateText(root.transform, "HeaderTitle", "Patient & Study Selection", MinTitleFontSize, FontStyles.Bold, ColorWhiteText,
                TextAlignmentOptions.MidlineLeft, new Vector2(0.02f, 0.89f), new Vector2(0.56f, 0.97f), Vector2.zero, Vector2.zero);

            TMP_Text statusChip = CreateText(root.transform, "BackendStatusChip", "BACKEND: CHECKING...", MinBannerFontSize, FontStyles.Bold,
                ColorCyanAccent, TextAlignmentOptions.MidlineRight,
                new Vector2(0.58f, 0.89f), new Vector2(0.98f, 0.97f), Vector2.zero, Vector2.zero);

            // Left panel (45% width): scrollable list of patients & studies
            GameObject leftPanel = CreatePanel(root.transform, "StudyListPanel", ColorNavyPanel,
                new Vector2(0.02f, 0.16f), new Vector2(0.47f, 0.87f), Vector2.zero, Vector2.zero);
            RectTransform listContent = CreateScrollableContent(leftPanel.transform, "StudyScrollView", 10f);

            // Right panel (50% width, scrollable): model details
            GameObject rightPanel = CreatePanel(root.transform, "ModelDetailPanel", ColorNavyPanel,
                new Vector2(0.48f, 0.16f), new Vector2(0.98f, 0.87f), Vector2.zero, Vector2.zero);
            RectTransform detailContent = CreateScrollableContent(rightPanel.transform, "DetailScrollView", 0f);
            TMP_Text detailText = CreateText(detailContent, "DetailText",
                "Select a study on the left to inspect model flags and structure provenance.", MinBodyFontSize, FontStyles.Normal,
                ColorWhiteText, TextAlignmentOptions.TopLeft,
                new Vector2(0f, 1f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero);

            // Bottom bar: progress + Back / Refresh / Load & Open
            TMP_Text progressText = CreateText(root.transform, "ProgressText", "Ready.", MinBodyFontSize, FontStyles.Normal,
                ColorCyanAccent, TextAlignmentOptions.MidlineLeft,
                new Vector2(0.02f, 0.03f), new Vector2(0.40f, 0.13f), Vector2.zero, Vector2.zero);

            Button backBtn = CreateButton(root.transform, "BackButton", "Back", ColorNavySecondary,
                new Vector2(0.42f, 0.035f), new Vector2(0.54f, 0.125f), Vector2.zero, Vector2.zero);
            Button refreshBtn = CreateButton(root.transform, "RefreshButton", "Refresh", ColorNavySecondary,
                new Vector2(0.56f, 0.035f), new Vector2(0.69f, 0.125f), Vector2.zero, Vector2.zero);
            Button loadBtn = CreateButton(root.transform, "LoadModelButton", "Load model and open surgical view",
                ColorBluePrimary,
                new Vector2(0.71f, 0.035f), new Vector2(0.98f, 0.125f), Vector2.zero, Vector2.zero);

            // Wire serialized fields on PatientSelectionController
            var so = new SerializedObject(controller);
            so.FindProperty("backendClient").objectReferenceValue = backend;
            so.FindProperty("sceneLoader").objectReferenceValue = loader;
            so.FindProperty("studyListContent").objectReferenceValue = listContent;
            so.FindProperty("statusChipText").objectReferenceValue = statusChip;
            so.FindProperty("detailText").objectReferenceValue = detailText;
            so.FindProperty("progressText").objectReferenceValue = progressText;
            so.FindProperty("refreshButton").objectReferenceValue = refreshBtn;
            so.FindProperty("backButton").objectReferenceValue = backBtn;
            so.FindProperty("loadAndOpenButton").objectReferenceValue = loadBtn;
            so.ApplyModifiedPropertiesWithoutUndo();

            PolishPatientSelectionLayout(canvas);
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = controller.gameObject;
            Debug.Log("SurgiTwinBuildMenu: Built SurgiTwinPatientSelectionUI and wired PatientSelectionController.");
        }

        [MenuItem("SurgiTwin/Polish UI")]
        public static void PolishUi()
        {
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded)
            {
                Debug.LogWarning("SurgiTwinBuildMenu: No valid loaded scene found.");
                return;
            }

            int canvasCount = 0;
            Canvas primaryCanvas = null;
            foreach (GameObject rootGo in scene.GetRootGameObjects())
            {
                Canvas[] canvases = rootGo.GetComponentsInChildren<Canvas>(true);
                for (int i = 0; i < canvases.Length; i++)
                {
                    Canvas c = canvases[i];
                    if (c == null)
                    {
                        continue;
                    }

                    ConfigureCanvasScaler(c.gameObject);
                    canvasCount++;
                    if (primaryCanvas == null && c.gameObject.name != "EndoscopePreviewCanvas")
                    {
                        primaryCanvas = c;
                    }
                }
            }

            if (primaryCanvas != null)
            {
                if (primaryCanvas.transform.Find("SurgiTwinMainMenuUI") != null || scene.name == SceneLoader.MainMenuScene)
                {
                    PolishMainMenuLayout(primaryCanvas);
                }

                if (primaryCanvas.transform.Find("SurgiTwinPatientSelectionUI") != null || scene.name == SceneLoader.PatientSelectionScene)
                {
                    PolishPatientSelectionLayout(primaryCanvas);
                }

                if (primaryCanvas.transform.Find("SurgiTwinSessionHudUI") != null
                    || primaryCanvas.transform.Find("StructurePanel") != null
                    || primaryCanvas.transform.Find("SyntheticBanner") != null
                    || scene.name == SceneLoader.SurgicalEnvironmentScene)
                {
                    PolishSurgicalEnvironmentLayout(scene, primaryCanvas);
                }

                // Safety pass: ensure no remaining TMP_Text in the scene drops below body minimum or loses wrap/ellipsis.
                foreach (GameObject rootGo in scene.GetRootGameObjects())
                {
                    Canvas[] canvases = rootGo.GetComponentsInChildren<Canvas>(true);
                    for (int cIdx = 0; cIdx < canvases.Length; cIdx++)
                    {
                        TMP_Text[] allTexts = canvases[cIdx].GetComponentsInChildren<TMP_Text>(true);
                        for (int tIdx = 0; tIdx < allTexts.Length; tIdx++)
                        {
                            TMP_Text tmp = allTexts[tIdx];
                            if (tmp == null)
                            {
                                continue;
                            }

                            if (IsCompactWorkstationText(tmp.transform))
                            {
                                continue;
                            }

                            float minSize = tmp.GetComponentInParent<Button>() != null ? MinButtonFontSize : MinBodyFontSize;
                            ConfigureTmp(tmp, minSize);
                        }
                    }
                }
            }

            EditorSceneManager.MarkSceneDirty(scene);
            Debug.Log($"SurgiTwinBuildMenu: Polished {canvasCount} Canvas(es) in scene '{scene.name}' (1920x1080, match=0.5, crisp TMP sizes). Press Ctrl+S to save.");
        }

        [MenuItem("SurgiTwin/Add Endoscope View To Sandbox")]
        public static void AddEndoscopeViewToSandbox()
        {
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded || scene.name != "Sandbox")
            {
                Debug.LogWarning($"SurgiTwinBuildMenu: Open 'Sandbox.unity' before running Add Endoscope View To Sandbox (active: '{scene.name}').");
                return;
            }

            EndoscopeCameraRig rig = EnsureEndoscopeRigInScene(scene, "EndoscopeRig", wireTipIfFound: true);
            if (rig == null)
            {
                return;
            }

            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = rig.gameObject;
            Debug.Log("SurgiTwinBuildMenu: EndoscopeRig configured in Sandbox. Press Ctrl+S to save.");
        }

        [MenuItem("SurgiTwin/Add Scope Anatomy To Surgical Scene")]
        public static void AddScopeAnatomyToSurgicalScene()
        {
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded || scene.name != SceneLoader.SurgicalEnvironmentScene)
            {
                Debug.LogWarning($"SurgiTwinBuildMenu: Open '{SceneLoader.SurgicalEnvironmentScene}.unity' before running Add Scope Anatomy To Surgical Scene (active: '{scene.name}').");
                return;
            }

            EnsureEventSystem(scene);
            Canvas canvas = EnsureCanvas(scene);

            // Place PackageScopeAnatomy on SurgiTwinIntegration if present, else PackageScopeAnatomy root.
            PackageScopeAnatomy scopeAnatomy = FindComponentInScene<PackageScopeAnatomy>(scene);
            GameObject hostGo;
            if (scopeAnatomy != null)
            {
                hostGo = scopeAnatomy.gameObject;
            }
            else
            {
                GameObject integrationRoot = null;
                foreach (GameObject go in scene.GetRootGameObjects())
                {
                    if (go.name == "SurgiTwinIntegration" || go.name == "PackageScopeAnatomy")
                    {
                        integrationRoot = go;
                        break;
                    }
                }

                if (integrationRoot == null)
                {
                    integrationRoot = new GameObject("PackageScopeAnatomy");
                    SceneManager.MoveGameObjectToScene(integrationRoot, scene);
                    Undo.RegisterCreatedObjectUndo(integrationRoot, "Create PackageScopeAnatomy");
                }

                hostGo = integrationRoot;
                scopeAnatomy = hostGo.GetComponent<PackageScopeAnatomy>() ?? Undo.AddComponent<PackageScopeAnatomy>(hostGo);
            }

            EndoscopeCameraRig rig = EnsureEndoscopeRigInScene(scene, hostGo.name, wireTipIfFound: false);

            // Idempotently build clean non-overlapping placeholder label & controls hint on Canvas.
            TMP_Text placeholderTxt = CreateOrReplaceSceneBanner(
                canvas.transform,
                "GenericPlaceholderBanner",
                "GENERIC PLACEHOLDER lumen - not from the CT",
                ColorCyanAccent,
                new Vector2(0.194f, 0.818f),
                new Vector2(0.698f, 0.859f),
                initiallyActive: false);

            TMP_Text controlsHintTxt = CreateOrReplaceSceneBanner(
                canvas.transform,
                "ScopeControlsHint",
                PackageScopeAnatomy.ControlsHintText,
                ColorWhiteText,
                new Vector2(0.194f, 0.018f),
                new Vector2(0.807f, 0.082f),
                initiallyActive: true);

            PatientModelPackageLoader pkgLoader = FindComponentInScene<PatientModelPackageLoader>(scene);
            SimulationSessionRecorder recorder = FindComponentInScene<SimulationSessionRecorder>(scene);
            Material wallMat = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Anatomy_Wall.mat");

            var so = new SerializedObject(scopeAnatomy);
            so.FindProperty("packageLoader").objectReferenceValue = pkgLoader;
            so.FindProperty("sessionRecorder").objectReferenceValue = recorder;
            so.FindProperty("endoscopeRig").objectReferenceValue = rig;
            if (wallMat != null)
            {
                so.FindProperty("anatomyWallMaterial").objectReferenceValue = wallMat;
            }
            so.FindProperty("placeholderBannerText").objectReferenceValue = placeholderTxt;
            so.FindProperty("controlsHintText").objectReferenceValue = controlsHintTxt;
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = hostGo;
            Debug.Log("SurgiTwinBuildMenu: PackageScopeAnatomy, EndoscopeCameraRig, and scope controls hint added to SurgicalEnvironment. Press Ctrl+S to save.");
        }

        private static EndoscopeCameraRig EnsureEndoscopeRigInScene(Scene scene, string defaultHostName, bool wireTipIfFound)
        {
            EndoscopeCameraRig rig = FindComponentInScene<EndoscopeCameraRig>(scene);
            GameObject rigGo = rig != null ? rig.gameObject : null;

            if (rig == null)
            {
                foreach (GameObject go in scene.GetRootGameObjects())
                {
                    if (go.name == defaultHostName || go.name == "EndoscopeRig")
                    {
                        rigGo = go;
                        break;
                    }
                }

                if (rigGo == null)
                {
                    rigGo = new GameObject(defaultHostName);
                    SceneManager.MoveGameObjectToScene(rigGo, scene);
                    Undo.RegisterCreatedObjectUndo(rigGo, "Create " + defaultHostName);
                }

                rig = rigGo.GetComponent<EndoscopeCameraRig>() ?? Undo.AddComponent<EndoscopeCameraRig>(rigGo);
            }

            var so = new SerializedObject(rig);
            SerializedProperty mainCamProp = so.FindProperty("mainCamera");
            if (mainCamProp != null && mainCamProp.objectReferenceValue == null && Camera.main != null)
            {
                mainCamProp.objectReferenceValue = Camera.main;
            }

            SerializedProperty sizeProp = so.FindProperty("panelSize");
            if (sizeProp != null)
            {
                sizeProp.vector2Value = new Vector2(320f, 320f);
            }

            SerializedProperty marginProp = so.FindProperty("panelMargin");
            if (marginProp != null)
            {
                marginProp.vector2Value = new Vector2(20f, 20f);
            }

            if (wireTipIfFound)
            {
                SerializedProperty tipProp = so.FindProperty("tip");
                if (tipProp != null && tipProp.objectReferenceValue == null)
                {
                    ScopeController sc = FindComponentInScene<ScopeController>(scene);
                    if (sc != null)
                    {
                        Transform foundTip = sc.tip != null ? sc.tip : sc.transform.Find("Tip");
                        if (foundTip != null)
                        {
                            tipProp.objectReferenceValue = foundTip;
                        }
                    }
                }
            }

            so.ApplyModifiedPropertiesWithoutUndo();
            return rig;
        }

        private static TMP_Text CreateOrReplaceSceneBanner(
            Transform canvasTransform,
            string panelName,
            string message,
            Color textColor,
            Vector2 anchorMin,
            Vector2 anchorMax,
            bool initiallyActive)
        {
            DestroyChildIfExists(canvasTransform, panelName);
            GameObject panel = CreatePanel(canvasTransform, panelName, ColorNavyBg, anchorMin, anchorMax, Vector2.zero, Vector2.zero);
            panel.GetComponent<Image>().raycastTarget = false;
            TMP_Text tmp = CreateText(
                panel.transform,
                "Label",
                message,
                MinBodyFontSize,
                FontStyles.Bold,
                textColor,
                TextAlignmentOptions.Center,
                Vector2.zero,
                Vector2.one,
                new Vector2(10f, 2f),
                new Vector2(-10f, -2f));
            tmp.raycastTarget = false;
            panel.SetActive(initiallyActive);
            return tmp;
        }

        private static T FindComponentInScene<T>(Scene scene) where T : Component
        {
            foreach (GameObject go in scene.GetRootGameObjects())
            {
                T found = go.GetComponentInChildren<T>(true);
                if (found != null)
                {
                    return found;
                }
            }
            return null;
        }

        internal static void PolishMainMenuLayout(Canvas canvas)
        {
            Transform menuRoot = canvas.transform.Find("SurgiTwinMainMenuUI");
            if (menuRoot == null)
            {
                return;
            }

            SetPanelColor(menuRoot, ColorNavyBg);
            ApplyRect(menuRoot.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            Transform titleTr = menuRoot.Find("TitleText");
            if (titleTr != null)
            {
                ApplyRect(titleTr.GetComponent<RectTransform>(), new Vector2(0.08f, 0.66f), new Vector2(0.92f, 0.86f), Vector2.zero, Vector2.zero);
                ConfigureTmp(titleTr.GetComponent<TMP_Text>(), MinTitleFontSize, ColorWhiteText, FontStyles.Bold, TextAlignmentOptions.Center, 44f);
            }

            Transform startTr = menuRoot.Find("StartButton");
            if (startTr != null)
            {
                ApplyRect(startTr.GetComponent<RectTransform>(), new Vector2(0.35f, 0.48f), new Vector2(0.65f, 0.59f), Vector2.zero, Vector2.zero);
                PolishButton(startTr.GetComponent<Button>(), ColorBluePrimary, 26f);
            }

            Transform quitTr = menuRoot.Find("QuitButton");
            if (quitTr != null)
            {
                ApplyRect(quitTr.GetComponent<RectTransform>(), new Vector2(0.35f, 0.33f), new Vector2(0.65f, 0.44f), Vector2.zero, Vector2.zero);
                PolishButton(quitTr.GetComponent<Button>(), ColorNavySecondary, 26f);
            }

            Transform footerTr = menuRoot.Find("FooterDisclaimer");
            if (footerTr != null)
            {
                ApplyRect(footerTr.GetComponent<RectTransform>(), new Vector2(0.08f, 0.06f), new Vector2(0.92f, 0.14f), Vector2.zero, Vector2.zero);
                ConfigureTmp(footerTr.GetComponent<TMP_Text>(), MinBannerFontSize, ColorCyanAccent, FontStyles.Bold, TextAlignmentOptions.Center, MinBannerFontSize);
            }
        }

        internal static void PolishPatientSelectionLayout(Canvas canvas)
        {
            Transform root = canvas.transform.Find("SurgiTwinPatientSelectionUI");
            if (root == null)
            {
                return;
            }

            SetPanelColor(root, ColorNavyBg);
            ApplyRect(root.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            Transform headerTr = root.Find("HeaderTitle");
            if (headerTr != null)
            {
                ApplyRect(headerTr.GetComponent<RectTransform>(), new Vector2(0.02f, 0.89f), new Vector2(0.56f, 0.97f), Vector2.zero, Vector2.zero);
                ConfigureTmp(headerTr.GetComponent<TMP_Text>(), MinTitleFontSize, ColorWhiteText, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, MinTitleFontSize);
            }

            Transform chipTr = root.Find("BackendStatusChip");
            if (chipTr != null)
            {
                ApplyRect(chipTr.GetComponent<RectTransform>(), new Vector2(0.58f, 0.89f), new Vector2(0.98f, 0.97f), Vector2.zero, Vector2.zero);
                ConfigureTmp(chipTr.GetComponent<TMP_Text>(), MinBannerFontSize, ColorCyanAccent, FontStyles.Bold, TextAlignmentOptions.MidlineRight, MinBannerFontSize);
            }

            // Left: 45% width (0.02 .. 0.47)
            Transform leftPanelTr = root.Find("StudyListPanel");
            if (leftPanelTr != null)
            {
                SetPanelColor(leftPanelTr, ColorNavyPanel);
                ApplyRect(leftPanelTr.GetComponent<RectTransform>(), new Vector2(0.02f, 0.16f), new Vector2(0.47f, 0.87f), Vector2.zero, Vector2.zero);
                Transform sv = leftPanelTr.Find("StudyScrollView");
                if (sv != null)
                {
                    ApplyRect(sv.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, new Vector2(10f, 10f), new Vector2(-10f, -10f));
                    VerticalLayoutGroup vlg = sv.GetComponentInChildren<VerticalLayoutGroup>(true);
                    if (vlg != null)
                    {
                        vlg.spacing = 10f;
                    }
                }
            }

            // Right: 50% width (0.48 .. 0.98), scrollable
            Transform rightPanelTr = root.Find("ModelDetailPanel");
            if (rightPanelTr != null)
            {
                SetPanelColor(rightPanelTr, ColorNavyPanel);
                ApplyRect(rightPanelTr.GetComponent<RectTransform>(), new Vector2(0.48f, 0.16f), new Vector2(0.98f, 0.87f), Vector2.zero, Vector2.zero);
                EnsureScrollableDetailText(rightPanelTr);
            }

            Transform progressTr = root.Find("ProgressText");
            if (progressTr != null)
            {
                ApplyRect(progressTr.GetComponent<RectTransform>(), new Vector2(0.02f, 0.03f), new Vector2(0.40f, 0.13f), Vector2.zero, Vector2.zero);
                ConfigureTmp(progressTr.GetComponent<TMP_Text>(), MinBodyFontSize, ColorCyanAccent, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, MinBodyFontSize);
            }

            Transform backTr = root.Find("BackButton");
            if (backTr != null)
            {
                ApplyRect(backTr.GetComponent<RectTransform>(), new Vector2(0.42f, 0.035f), new Vector2(0.54f, 0.125f), Vector2.zero, Vector2.zero);
                PolishButton(backTr.GetComponent<Button>(), ColorNavySecondary, MinButtonFontSize);
            }

            Transform refreshTr = root.Find("RefreshButton");
            if (refreshTr != null)
            {
                ApplyRect(refreshTr.GetComponent<RectTransform>(), new Vector2(0.56f, 0.035f), new Vector2(0.69f, 0.125f), Vector2.zero, Vector2.zero);
                PolishButton(refreshTr.GetComponent<Button>(), ColorNavySecondary, MinButtonFontSize);
            }

            Transform loadTr = root.Find("LoadModelButton");
            if (loadTr != null)
            {
                ApplyRect(loadTr.GetComponent<RectTransform>(), new Vector2(0.71f, 0.035f), new Vector2(0.98f, 0.125f), Vector2.zero, Vector2.zero);
                PolishButton(loadTr.GetComponent<Button>(), ColorBluePrimary, MinButtonFontSize);
            }
        }

        private static bool IsCompactWorkstationText(Transform tr)
        {
            while (tr != null)
            {
                string n = tr.name;
                if (n == "LaserSimControlPanel" || n == "SimulationInstrumentHudBar" ||
                    n == "ScopeControlsHint" || n == "SessionStatusChip" ||
                    n == "ReportOutputText" || n == "ZoomInButton" || n == "ZoomOutButton" ||
                    n == "HamburgerDrawer" || n == "HamburgerButton" ||
                    n == "ToastBanner" || n == "FaintResearchDisclaimer")
                {
                    return true;
                }
                tr = tr.parent;
            }
            return false;
        }

        internal static void PolishSurgicalEnvironmentLayout(Scene scene, Canvas canvas)
        {
            // 1. Top-left camera/navigation button column + Zoom+ / Zoom- buttons
            // Region at 1920x1080: X=[16, 256], Y=[814, 1064]
            PolishTopLeftColumnButton(canvas.transform.Find("BackButton"), new Vector2(16f, -16f), ColorNavySecondary, 240f, 44f);
            PolishTopLeftColumnButton(canvas.transform.Find("ResetButton"), new Vector2(16f, -68f), ColorBluePrimary, 240f, 44f);
            PolishTopLeftColumnButton(canvas.transform.Find("FocusButton"), new Vector2(16f, -120f), ColorBluePrimary, 240f, 44f);
            PolishTopLeftColumnButton(canvas.transform.Find("ShowAllButton"), new Vector2(16f, -172f), ColorBluePrimary, 240f, 44f);

            EnsureTopLeftZoomButtons(scene, canvas);

            // 2. Left-middle structure visibility panel (strictly below Zoom+/- buttons, left of centre panels)
            // Region at 1920x1080: X=[15.4, 345.6], Y=[21.6, 799.2]
            Transform structPanelTr = canvas.transform.Find("StructurePanel");
            if (structPanelTr != null)
            {
                SetPanelColor(structPanelTr, ColorNavyBg);
                ApplyRect(structPanelTr.GetComponent<RectTransform>(), new Vector2(0.008f, 0.020f), new Vector2(0.180f, 0.740f), Vector2.zero, Vector2.zero);
                VerticalLayoutGroup vlg = structPanelTr.GetComponent<VerticalLayoutGroup>();
                if (vlg != null)
                {
                    vlg.padding = new RectOffset(10, 10, 10, 10);
                    vlg.spacing = 6f;
                    vlg.childAlignment = TextAnchor.UpperLeft;
                    vlg.childControlWidth = true;
                    vlg.childControlHeight = true;
                    vlg.childForceExpandWidth = true;
                    vlg.childForceExpandHeight = false;
                }
            }

            // 3. Top-centre banner row for SYNTHETIC/data_warning
            Transform synthBannerTr = canvas.transform.Find("SyntheticBanner");
            if (synthBannerTr != null)
            {
                ApplyRect(synthBannerTr.GetComponent<RectTransform>(), new Vector2(0.144f, 0.917f), new Vector2(0.708f, 0.985f), Vector2.zero, Vector2.zero);
                TMP_Text synthTmp = synthBannerTr.GetComponent<TMP_Text>();
                if (synthTmp != null)
                {
                    ConfigureTmp(synthTmp, MinBannerFontSize, ColorWhiteText, FontStyles.Bold, TextAlignmentOptions.Center, MinBannerFontSize);
                    synthTmp.raycastTarget = false;
                }
            }

            // 4. Top-centre thin research disclaimer strip directly below SyntheticBanner
            Transform hudRoot = canvas.transform.Find("SurgiTwinSessionHudUI");
            if (hudRoot != null)
            {
                ApplyRect(hudRoot.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

                Transform disclaimerTr = hudRoot.Find("PersistentResearchDisclaimer");
                if (disclaimerTr != null)
                {
                    ApplyRect(disclaimerTr.GetComponent<RectTransform>(), new Vector2(0.144f, 0.867f), new Vector2(0.708f, 0.909f), Vector2.zero, Vector2.zero);
                    TMP_Text disclaimerTmp = disclaimerTr.GetComponent<TMP_Text>();
                    if (disclaimerTmp != null)
                    {
                        ConfigureTmp(disclaimerTmp, MinBannerFontSize, ColorCyanAccent, FontStyles.Bold, TextAlignmentOptions.Center, MinBannerFontSize);
                        disclaimerTmp.raycastTarget = false;
                    }
                }

                // 5. Compact top-right session chip + report buttons (leaves middle-right Y=[0.325, 0.712] clear for docked controls)
                Transform hudPanelTr = hudRoot.Find("SessionHudPanel");
                if (hudPanelTr != null)
                {
                    SetPanelColor(hudPanelTr, ColorNavyBg);
                    ApplyRect(hudPanelTr.GetComponent<RectTransform>(), new Vector2(0.715f, 0.720f), new Vector2(0.990f, 0.985f), Vector2.zero, Vector2.zero);

                    Transform statusChipTr = hudPanelTr.Find("SessionStatusChip");
                    if (statusChipTr != null)
                    {
                        ApplyRect(statusChipTr.GetComponent<RectTransform>(), new Vector2(0.03f, 0.65f), new Vector2(0.97f, 0.97f), Vector2.zero, Vector2.zero);
                        ConfigureTmp(statusChipTr.GetComponent<TMP_Text>(), 17f, ColorCyanAccent, FontStyles.Bold, TextAlignmentOptions.TopLeft, 18f);
                    }

                    Transform endBtnTr = hudPanelTr.Find("EndSessionAndReportButton");
                    if (endBtnTr != null)
                    {
                        ApplyRect(endBtnTr.GetComponent<RectTransform>(), new Vector2(0.03f, 0.42f), new Vector2(0.97f, 0.62f), Vector2.zero, Vector2.zero);
                        PolishButton(endBtnTr.GetComponent<Button>(), ColorBluePrimary, 20f);
                    }

                    Transform backListBtnTr = hudPanelTr.Find("BackToPatientListButton");
                    if (backListBtnTr != null)
                    {
                        ApplyRect(backListBtnTr.GetComponent<RectTransform>(), new Vector2(0.03f, 0.21f), new Vector2(0.97f, 0.39f), Vector2.zero, Vector2.zero);
                        PolishButton(backListBtnTr.GetComponent<Button>(), ColorNavySecondary, 20f);
                    }

                    Transform reportOutTr = hudPanelTr.Find("ReportOutputText");
                    if (reportOutTr != null)
                    {
                        ApplyRect(reportOutTr.GetComponent<RectTransform>(), new Vector2(0.03f, 0.02f), new Vector2(0.97f, 0.19f), Vector2.zero, Vector2.zero);
                        ConfigureTmp(reportOutTr.GetComponent<TMP_Text>(), 15f, ColorWhiteText, FontStyles.Normal, TextAlignmentOptions.TopLeft, 16f);
                    }
                }
            }

            // 6. Ensure EndoscopeCameraRig uses bottom-right 320x320 with 20px margin (X=[1580, 1900], Y=[20, 340])
            ConfigureEndoscopeRigs(scene);
        }

        private static void EnsureTopLeftZoomButtons(Scene scene, Canvas canvas)
        {
            OrbitCameraController orbit = null;
            foreach (GameObject rootGo in scene.GetRootGameObjects())
            {
                orbit = rootGo.GetComponentInChildren<OrbitCameraController>(true);
                if (orbit != null) break;
            }

            ConfigureZoomButton(canvas, "ZoomInButton", "Zoom +", new Vector2(16f, -224f), orbit, +1.5f);
            ConfigureZoomButton(canvas, "ZoomOutButton", "Zoom -", new Vector2(140f, -224f), orbit, -1.5f);
        }

        private static void ConfigureZoomButton(
            Canvas canvas,
            string buttonName,
            string caption,
            Vector2 topLeftPos,
            OrbitCameraController orbit,
            float stepDelta)
        {
            Transform tr = canvas.transform.Find(buttonName);
            GameObject go;
            if (tr == null)
            {
                go = new GameObject(buttonName, typeof(RectTransform), typeof(Image), typeof(Button));
                go.transform.SetParent(canvas.transform, false);
                var lblGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
                lblGo.transform.SetParent(go.transform, false);
            }
            else
            {
                go = tr.gameObject;
            }

            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = new Vector2(116f, 42f);
            rt.anchoredPosition = topLeftPos;

            go.GetComponent<Image>().color = ColorNavySecondary;
            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = go.GetComponent<Image>();

            TMP_Text tmp = go.GetComponentInChildren<TMP_Text>(true);
            if (tmp != null)
            {
                ApplyRect(tmp.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, new Vector2(4f, 2f), new Vector2(-4f, -2f));
                tmp.text = caption;
                ConfigureTmp(tmp, 18f, ColorWhiteText, FontStyles.Bold, TextAlignmentOptions.Center, 20f);
                tmp.raycastTarget = false;
            }

            while (btn.onClick.GetPersistentEventCount() > 0)
            {
                UnityEventTools.RemovePersistentListener(btn.onClick, 0);
            }
            if (orbit != null)
            {
                UnityEventTools.AddFloatPersistentListener(btn.onClick, orbit.ZoomBy, stepDelta);
            }
        }

        internal static void ConfigureEndoscopeRigs(Scene scene)
        {
            foreach (GameObject rootGo in scene.GetRootGameObjects())
            {
                EndoscopeCameraRig[] rigs = rootGo.GetComponentsInChildren<EndoscopeCameraRig>(true);
                for (int i = 0; i < rigs.Length; i++)
                {
                    var so = new SerializedObject(rigs[i]);
                    SerializedProperty sizeProp = so.FindProperty("panelSize");
                    SerializedProperty marginProp = so.FindProperty("panelMargin");
                    if (sizeProp != null)
                    {
                        sizeProp.vector2Value = new Vector2(320f, 320f);
                    }
                    if (marginProp != null)
                    {
                        marginProp.vector2Value = new Vector2(20f, 20f);
                    }
                    so.ApplyModifiedPropertiesWithoutUndo();
                }

                Transform previewPanel = rootGo.transform.Find("EndoscopePreviewPanel");
                if (previewPanel != null)
                {
                    RectTransform rt = previewPanel.GetComponent<RectTransform>();
                    if (rt != null)
                    {
                        rt.anchorMin = new Vector2(1f, 0f);
                        rt.anchorMax = new Vector2(1f, 0f);
                        rt.pivot = new Vector2(1f, 0f);
                        rt.sizeDelta = new Vector2(320f, 320f);
                        rt.anchoredPosition = new Vector2(-20f, 20f);
                    }
                }
            }
        }

        private static void PolishTopLeftColumnButton(Transform btnTr, Vector2 topLeftAnchoredPos, Color bgColor, float width = 240f, float height = 48f)
        {
            if (btnTr == null)
            {
                return;
            }

            RectTransform rt = btnTr.GetComponent<RectTransform>();
            if (rt != null)
            {
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 1f);
                rt.sizeDelta = new Vector2(width, height);
                rt.anchoredPosition = topLeftAnchoredPos;
            }

            PolishButton(btnTr.GetComponent<Button>(), bgColor, MinButtonFontSize);
        }

        private static void EnsureScrollableDetailText(Transform rightPanelTr)
        {
            Transform existingDetailScroll = rightPanelTr.Find("DetailScrollView");
            TMP_Text directDetailTmp = rightPanelTr.Find("DetailText")?.GetComponent<TMP_Text>();
            RectTransform detailContent = null;

            if (existingDetailScroll != null)
            {
                Transform contentTr = existingDetailScroll.Find("Viewport/Content");
                detailContent = contentTr != null ? contentTr.GetComponent<RectTransform>() : null;
                if (detailContent == null)
                {
                    detailContent = CreateScrollableContent(rightPanelTr, "DetailScrollView", 0f);
                }
                else
                {
                    ApplyRect(existingDetailScroll.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, new Vector2(14f, 14f), new Vector2(-14f, -14f));
                }
            }
            else
            {
                detailContent = CreateScrollableContent(rightPanelTr, "DetailScrollView", 0f);
            }

            if (detailContent == null)
            {
                return;
            }

            TMP_Text detailTmp = detailContent.Find("DetailText")?.GetComponent<TMP_Text>();
            if (detailTmp == null && directDetailTmp != null)
            {
                // Reparent existing DetailText cleanly into scrollable Content so controller links stay intact.
                Undo.SetTransformParent(directDetailTmp.transform, detailContent, "Move DetailText into DetailScrollView");
                detailTmp = directDetailTmp;
            }

            if (detailTmp != null)
            {
                RectTransform dRt = detailTmp.GetComponent<RectTransform>();
                ApplyRect(dRt, new Vector2(0f, 1f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero, new Vector2(0.5f, 1f));
                ConfigureTmp(detailTmp, MinBodyFontSize, ColorWhiteText, FontStyles.Normal, TextAlignmentOptions.TopLeft, MinBodyFontSize);
            }
        }

        internal static Canvas EnsureCanvas(Scene scene)
        {
            foreach (GameObject go in scene.GetRootGameObjects())
            {
                Canvas existing = go.GetComponent<Canvas>();
                if (existing != null)
                {
                    ConfigureCanvasScaler(go);
                    if (go.GetComponent<GraphicRaycaster>() == null)
                    {
                        go.AddComponent<GraphicRaycaster>();
                    }
                    return existing;
                }
            }

            var canvasGo = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            SceneManager.MoveGameObjectToScene(canvasGo, scene);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            ConfigureCanvasScaler(canvasGo);
            return canvas;
        }

        internal static void ConfigureCanvasScaler(GameObject canvasGo)
        {
            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            if (scaler == null)
            {
                scaler = canvasGo.AddComponent<CanvasScaler>();
            }

            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = ReferenceResolution;
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = ReferenceMatchWidthOrHeight;
        }

        internal static void EnsureEventSystem(Scene scene)
        {
            foreach (GameObject go in scene.GetRootGameObjects())
            {
                if (go.GetComponent<EventSystem>() != null)
                {
                    return;
                }
            }

            var esGo = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            SceneManager.MoveGameObjectToScene(esGo, scene);
        }

        internal static T EnsureSceneComponent<T>(Scene scene, string defaultObjectName) where T : Component
        {
            foreach (GameObject go in scene.GetRootGameObjects())
            {
                T found = go.GetComponentInChildren<T>(true);
                if (found != null)
                {
                    return found;
                }
            }

            var host = new GameObject(defaultObjectName);
            SceneManager.MoveGameObjectToScene(host, scene);
            Undo.RegisterCreatedObjectUndo(host, "Create " + defaultObjectName);
            return host.AddComponent<T>();
        }

        internal static void DestroyChildIfExists(Transform parent, string childName)
        {
            Transform existing = parent.Find(childName);
            if (existing != null)
            {
                Undo.DestroyObjectImmediate(existing.gameObject);
            }
        }

        internal static GameObject CreatePanel(
            Transform parent,
            string name,
            Color color,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            ApplyRect(go.GetComponent<RectTransform>(), anchorMin, anchorMax, offsetMin, offsetMax);
            go.GetComponent<Image>().color = color;
            return go;
        }

        internal static TMP_Text CreateText(
            Transform parent,
            string name,
            string text,
            float fontSize,
            FontStyles style,
            Color color,
            TextAlignmentOptions alignment,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            ApplyRect(go.GetComponent<RectTransform>(), anchorMin, anchorMax, offsetMin, offsetMax);
            var tmp = go.GetComponent<TextMeshProUGUI>();
            tmp.text = text;
            ConfigureTmp(tmp, MinBodyFontSize, color, style, alignment, fontSize);
            return tmp;
        }

        internal static Button CreateButton(
            Transform parent,
            string name,
            string label,
            Color bgColor,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax,
            float fontSize = MinButtonFontSize)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            ApplyRect(go.GetComponent<RectTransform>(), anchorMin, anchorMax, offsetMin, offsetMax);

            var img = go.GetComponent<Image>();
            img.color = bgColor;

            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;

            TMP_Text tmp = CreateText(go.transform, "Label", label, Mathf.Max(MinButtonFontSize, fontSize), FontStyles.Bold, ColorWhiteText,
                TextAlignmentOptions.Center, Vector2.zero, Vector2.one, new Vector2(10f, 4f), new Vector2(-10f, -4f));
            tmp.raycastTarget = false;
            return btn;
        }

        internal static void PolishButton(Button btn, Color bgColor, float fontSize = MinButtonFontSize)
        {
            if (btn == null)
            {
                return;
            }

            Image img = btn.GetComponent<Image>();
            if (img != null)
            {
                img.color = bgColor;
            }

            TMP_Text tmp = btn.GetComponentInChildren<TMP_Text>(true);
            if (tmp != null)
            {
                ApplyRect(tmp.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, new Vector2(10f, 4f), new Vector2(-10f, -4f));
                ConfigureTmp(tmp, MinButtonFontSize, ColorWhiteText, FontStyles.Bold, TextAlignmentOptions.Center, Mathf.Max(MinButtonFontSize, fontSize));
                tmp.raycastTarget = false;
            }
        }

        internal static void ConfigureTmp(
            TMP_Text tmp,
            float minFontSize,
            Color? color = null,
            FontStyles? style = null,
            TextAlignmentOptions? alignment = null,
            float? exactFontSize = null)
        {
            if (tmp == null)
            {
                return;
            }

            tmp.enableAutoSizing = false;
            tmp.fontSize = exactFontSize.HasValue
                ? Mathf.Max(minFontSize, exactFontSize.Value)
                : Mathf.Max(minFontSize, tmp.fontSize);
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.overflowMode = TextOverflowModes.Ellipsis;

            if (color.HasValue)
            {
                tmp.color = color.Value;
            }

            if (style.HasValue)
            {
                tmp.fontStyle = style.Value;
            }

            if (alignment.HasValue)
            {
                tmp.alignment = alignment.Value;
            }
        }

        internal static void ApplyRect(
            RectTransform rt,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax,
            Vector2? pivot = null)
        {
            if (rt == null)
            {
                return;
            }

            rt.pivot = pivot ?? new Vector2(0.5f, 0.5f);
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
        }

        private static void SetPanelColor(Transform panelTr, Color color)
        {
            if (panelTr == null)
            {
                return;
            }

            Image img = panelTr.GetComponent<Image>();
            if (img != null)
            {
                img.color = color;
            }
        }

        private static RectTransform CreateScrollableContent(Transform parent, string name, float itemSpacing)
        {
            var scrollGo = new GameObject(name, typeof(RectTransform), typeof(ScrollRect));
            scrollGo.transform.SetParent(parent, false);
            ApplyRect(scrollGo.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, new Vector2(12f, 12f), new Vector2(-12f, -12f));

            var viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
            viewportGo.transform.SetParent(scrollGo.transform, false);
            var vpRt = viewportGo.GetComponent<RectTransform>();
            ApplyRect(vpRt, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            var contentGo = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            contentGo.transform.SetParent(viewportGo.transform, false);
            var contentRt = contentGo.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0f, 1f);
            contentRt.anchorMax = new Vector2(1f, 1f);
            contentRt.pivot = new Vector2(0.5f, 1f);
            contentRt.anchoredPosition = Vector2.zero;
            contentRt.sizeDelta = Vector2.zero;

            var vlg = contentGo.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = itemSpacing;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var csf = contentGo.GetComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var sr = scrollGo.GetComponent<ScrollRect>();
            sr.viewport = vpRt;
            sr.content = contentRt;
            sr.horizontal = false;
            sr.vertical = true;
            sr.scrollSensitivity = 25f;

            return contentRt;
        }
    }
}
