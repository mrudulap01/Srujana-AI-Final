using System;
using System.Collections.Generic;
using System.IO;
using SurgiTwin.Core;
using SurgiTwin.Integration;
using SurgiTwin.Patient;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Surgical;
using TMPro;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace SurgiTwin.EditorTools
{
    /// <summary>
    /// Phase 6 editor integration menus:
    ///   - SurgiTwin/Integrate Member 4 Simulation (idempotent SurgicalEnvironment wiring + overlap & component checks)
    ///   - SurgiTwin/Apply All Scene Setup (master idempotent scene builder + saver for batchmode & manual use)
    /// </summary>
    public static class SurgiTwinIntegrationMenu
    {
        private const string MainMenuPath = "Assets/Scenes/MainMenu.unity";
        private const string PatientSelectionPath = "Assets/Scenes/PatientSelection.unity";
        private const string SurgicalEnvironmentPath = "Assets/Scenes/SurgicalEnvironment.unity";
        private const string SandboxPath = "Assets/Scenes/Sandbox.unity";
        private const string ScopePrefabPath = "Assets/Prefabs/Instruments/Scope.prefab";
        private const string HoYagProfilePath = "Assets/ScriptableObjects/LaserProfile_HoYAG.asset";
        private const string ThuliumProfilePath = "Assets/ScriptableObjects/LaserProfile_Thulium.asset";

        [MenuItem("SurgiTwin/Integrate Member 4 Simulation")]
        public static void IntegrateMember4Simulation()
        {
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded || scene.name != SceneLoader.SurgicalEnvironmentScene)
            {
                Debug.LogWarning($"[IntegrateM4] Open '{SceneLoader.SurgicalEnvironmentScene}.unity' first (active: '{scene.name}').");
                return;
            }

            SurgiTwinBuildMenu.EnsureEventSystem(scene);
            Canvas canvas = SurgiTwinBuildMenu.EnsureCanvas(scene);

            // 1. Only build initial HUD/ScopeAnatomy scaffolding if missing (preserves fileIDs for idempotency).
            if (canvas.transform.Find("SurgiTwinSessionHudUI") == null)
            {
                SurgiTwinSceneSetup.AddSurgicalIntegrationObjects();
            }

            if (FindInScene<PackageScopeAnatomy>(scene) == null
                || canvas.transform.Find("GenericPlaceholderBanner") == null
                || canvas.transform.Find("ScopeControlsHint") == null)
            {
                SurgiTwinBuildMenu.AddScopeAnatomyToSurgicalScene();
            }

            // 2. Ensure FragmentManager + FragmentationSettings (IMGUI disabled so it never covers SessionHudPanel).
            FragmentManager fragMgr = FindInScene<FragmentManager>(scene);
            if (fragMgr == null)
            {
                var fmGo = new GameObject("FragmentManager");
                SceneManager.MoveGameObjectToScene(fmGo, scene);
                fragMgr = fmGo.AddComponent<FragmentManager>();
            }
            if (fragMgr.settings == null)
            {
                fragMgr.settings = new FragmentationSettings();
            }
            fragMgr.showHud = false;
            EditorUtility.SetDirty(fragMgr);

            // 3. Ensure Scope (from M4 Scope.prefab if missing) with ScopeController + LaserMachine + LaserStoneBridge + BasketController.
            ScopeController scope = FindInScene<ScopeController>(scene);
            if (scope == null)
            {
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ScopePrefabPath);
                GameObject scopeGo;
                if (prefab != null)
                {
                    scopeGo = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                    scopeGo.name = "Scope";
                }
                else
                {
                    scopeGo = new GameObject("Scope");
                    SceneManager.MoveGameObjectToScene(scopeGo, scene);
                    scopeGo.AddComponent<ScopeController>();
                }
                scope = scopeGo.GetComponent<ScopeController>() ?? scopeGo.AddComponent<ScopeController>();
            }

            // Ensure Tip/Shaft exist
            if (scope.tip == null)
            {
                Transform tipTr = scope.transform.Find("Tip");
                if (tipTr == null)
                {
                    tipTr = new GameObject("Tip").transform;
                    tipTr.SetParent(scope.transform, false);
                }
                scope.tip = tipTr;
            }
            scope.showDebugHud = false;
            scope.collisionMask = LayerMask.GetMask("Anatomy", "Stone");
            EditorUtility.SetDirty(scope);

            LaserMachine laser = scope.GetComponent<LaserMachine>() ?? scope.gameObject.AddComponent<LaserMachine>();
            laser.scope = scope;
            laser.showPanel = false;
            if (laser.profiles == null)
            {
                laser.profiles = new List<LaserProfile>();
            }
            if (laser.profiles.Count == 0)
            {
                LaserProfile ho = AssetDatabase.LoadAssetAtPath<LaserProfile>(HoYagProfilePath);
                LaserProfile tm = AssetDatabase.LoadAssetAtPath<LaserProfile>(ThuliumProfilePath);
                if (ho != null) laser.profiles.Add(ho);
                if (tm != null) laser.profiles.Add(tm);
            }
            laser.targetMask = LayerMask.GetMask("Anatomy", "Stone", "Fragment");
            EditorUtility.SetDirty(laser);

            LaserStoneBridge bridge = scope.GetComponent<LaserStoneBridge>() ?? scope.gameObject.AddComponent<LaserStoneBridge>();
            bridge.laser = laser;
            EditorUtility.SetDirty(bridge);

            BasketController basket = scope.GetComponent<BasketController>() ?? scope.gameObject.AddComponent<BasketController>();
            basket.scope = scope;
            basket.laser = laser;
            basket.showPanel = false;
            EditorUtility.SetDirty(basket);

            InstrumentKit kit = scope.GetComponent<InstrumentKit>() ?? scope.gameObject.AddComponent<InstrumentKit>();
            kit.EnsureAccessories();
            EditorUtility.SetDirty(kit);

            FluidSimulationManager fluid = scope.GetComponent<FluidSimulationManager>() ?? scope.gameObject.AddComponent<FluidSimulationManager>();
            fluid.ResolveDependencies();
            EditorUtility.SetDirty(fluid);

            FragmentPusher pusher = scope.GetComponent<FragmentPusher>() ?? scope.gameObject.AddComponent<FragmentPusher>();
            pusher.ResolveDependencies();
            EditorUtility.SetDirty(pusher);

            // 4. Wire EndoscopeCameraRig to Scope Tip & Camera.main.
            EndoscopeCameraRig rig = FindInScene<EndoscopeCameraRig>(scene);
            if (rig != null)
            {
                var rigSo = new SerializedObject(rig);
                rigSo.FindProperty("tip").objectReferenceValue = scope.tip;
                if (Camera.main != null)
                {
                    rigSo.FindProperty("mainCamera").objectReferenceValue = Camera.main;
                }
                rigSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(rig);
            }

            // 5. Wire PackageScopeAnatomy (useMember4Loader = true, sceneScope, loader, recorder, rig, banners).
            PackageScopeAnatomy pkgAnatomy = FindInScene<PackageScopeAnatomy>(scene);
            PatientModelPackageLoader pkgLoader = FindInScene<PatientModelPackageLoader>(scene);
            SimulationSessionRecorder recorder = FindInScene<SimulationSessionRecorder>(scene);
            if (pkgAnatomy != null)
            {
                Transform phTr = canvas.transform.Find("GenericPlaceholderBanner");
                Transform chTr = canvas.transform.Find("ScopeControlsHint");
                TMP_Text phTxt = phTr != null ? phTr.GetComponentInChildren<TMP_Text>(true) : null;
                TMP_Text chTxt = chTr != null ? chTr.GetComponentInChildren<TMP_Text>(true) : null;

                var pSo = new SerializedObject(pkgAnatomy);
                pSo.FindProperty("useMember4Loader").boolValue = true;
                pSo.FindProperty("packageLoader").objectReferenceValue = pkgLoader;
                pSo.FindProperty("sessionRecorder").objectReferenceValue = recorder;
                pSo.FindProperty("endoscopeRig").objectReferenceValue = rig;
                pSo.FindProperty("sceneScope").objectReferenceValue = scope;
                if (phTxt != null) pSo.FindProperty("placeholderBannerText").objectReferenceValue = phTxt;
                if (chTxt != null) pSo.FindProperty("controlsHintText").objectReferenceValue = chTxt;
                pSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(pkgAnatomy);
            }

            // 6. Ensure non-overlapping SimulationInstrumentHudBar + ScopeControlsHint layout.
            EnsureSurgicalHudAndControls(scene, canvas, pkgAnatomy);

            // 7. Run PolishUi layout pass & enforce compact font on bottom telemetry/controls bars.
            SurgiTwinBuildMenu.PolishSurgicalEnvironmentLayout(scene, canvas);
            EnsureSurgicalHudAndControls(scene, canvas, pkgAnatomy);

            // 8. One Debug.Log line per check + UI overlap validation at 1920x1080 and 1280x720.
            EmitIntegrationCheckLogs(scene, canvas, pkgAnatomy, fragMgr, scope, laser, bridge, basket, rig, recorder);
        }

        [MenuItem("SurgiTwin/Apply All Scene Setup")]
        public static void ApplyAllSceneSetup()
        {
            Debug.Log("[ApplyAllSceneSetup] Starting full scene setup...");
            SurgiTwinBuildMenu.RegisterScenes();

            // 1. MainMenu
            Scene mainScene = EditorSceneManager.OpenScene(MainMenuPath, OpenSceneMode.Single);
            Canvas mainCanvas = SurgiTwinBuildMenu.EnsureCanvas(mainScene);
            if (mainCanvas.transform.Find("SurgiTwinMainMenuUI") == null)
            {
                SurgiTwinBuildMenu.BuildMainMenu();
            }
            SurgiTwinBuildMenu.PolishUi();
            EditorSceneManager.SaveScene(mainScene);
            Debug.Log("[ApplyAllSceneSetup] MainMenu.unity saved.");

            // 2. PatientSelection
            Scene patScene = EditorSceneManager.OpenScene(PatientSelectionPath, OpenSceneMode.Single);
            Canvas patCanvas = SurgiTwinBuildMenu.EnsureCanvas(patScene);
            if (patCanvas.transform.Find("SurgiTwinPatientSelectionUI") == null)
            {
                SurgiTwinBuildMenu.BuildPatientSelectionUi();
            }
            SurgiTwinBuildMenu.PolishUi();
            EditorSceneManager.SaveScene(patScene);
            Debug.Log("[ApplyAllSceneSetup] PatientSelection.unity saved.");

            // 3. SurgicalEnvironment
            Scene surgScene = EditorSceneManager.OpenScene(SurgicalEnvironmentPath, OpenSceneMode.Single);
            IntegrateMember4Simulation();
            SurgiTwinBuildMenu.PolishUi();
            EnsureSurgicalHudAndControls(
                surgScene,
                SurgiTwinBuildMenu.EnsureCanvas(surgScene),
                FindInScene<PackageScopeAnatomy>(surgScene));
            EditorSceneManager.SaveScene(surgScene);
            Debug.Log("[ApplyAllSceneSetup] SurgicalEnvironment.unity saved.");

            // 4. Sandbox
            Scene sbScene = EditorSceneManager.OpenScene(SandboxPath, OpenSceneMode.Single);
            SurgiTwinBuildMenu.AddEndoscopeViewToSandbox();
            EditorSceneManager.SaveScene(sbScene);
            Debug.Log("[ApplyAllSceneSetup] Sandbox.unity saved.");

            AssetDatabase.SaveAssets();
            Debug.Log("[ApplyAllSceneSetup] Completed all 4 scenes.");
        }

        private static void EnsureSurgicalHudAndControls(Scene scene, Canvas canvas, PackageScopeAnatomy pkgAnatomy)
        {
            // ScopeControlsHint: bottom-centre, clear of StructurePanel (X<=0.180) and EndoscopePreviewPanel (X>=0.823).
            Transform hintTr = canvas.transform.Find("ScopeControlsHint");
            if (hintTr != null)
            {
                var rt = hintTr.GetComponent<RectTransform>();
                if (rt != null)
                {
                    rt.anchorMin = new Vector2(0.188f, 0.015f);
                    rt.anchorMax = new Vector2(0.812f, 0.088f);
                    rt.offsetMin = Vector2.zero;
                    rt.offsetMax = Vector2.zero;
                }
                TMP_Text hintTmp = hintTr.GetComponentInChildren<TMP_Text>(true);
                if (hintTmp != null)
                {
                    hintTmp.text = PackageScopeAnatomy.ControlsHintText;
                    hintTmp.fontSize = 15f;
                    hintTmp.enableAutoSizing = false;
                    hintTmp.alignment = TextAlignmentOptions.Center;
                    hintTmp.textWrappingMode = TextWrappingModes.Normal;
                    hintTmp.overflowMode = TextOverflowModes.Ellipsis;
                    hintTmp.raycastTarget = false;
                }
            }

            // SimulationInstrumentHudBar: widened directly above ScopeControlsHint, clear of EndoscopePreviewPanel (X>=0.823).
            Transform barTr = canvas.transform.Find("SimulationInstrumentHudBar");
            GameObject barGo;
            if (barTr == null)
            {
                barGo = new GameObject("SimulationInstrumentHudBar", typeof(RectTransform), typeof(Image));
                barGo.transform.SetParent(canvas.transform, false);
                var lblGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
                lblGo.transform.SetParent(barGo.transform, false);
            }
            else
            {
                barGo = barTr.gameObject;
            }

            var barRt = barGo.GetComponent<RectTransform>();
            barRt.anchorMin = new Vector2(0.188f, 0.095f);
            barRt.anchorMax = new Vector2(0.812f, 0.160f);
            barRt.offsetMin = Vector2.zero;
            barRt.offsetMax = Vector2.zero;

            Image barBg = barGo.GetComponent<Image>();
            barBg.color = new Color(0.039f, 0.067f, 0.157f, 0.88f);
            barBg.raycastTarget = false;

            TMP_Text barTmp = barGo.GetComponentInChildren<TMP_Text>(true);
            if (barTmp != null)
            {
                var lblRt = barTmp.GetComponent<RectTransform>();
                lblRt.anchorMin = Vector2.zero;
                lblRt.anchorMax = Vector2.one;
                lblRt.offsetMin = new Vector2(10f, 2f);
                lblRt.offsetMax = new Vector2(-10f, -2f);
                if (string.IsNullOrEmpty(barTmp.text))
                {
                    barTmp.text = "Simulation: standby (loads with centerlines.json)";
                }
                barTmp.fontSize = 15f;
                barTmp.enableAutoSizing = false;
                barTmp.fontStyle = FontStyles.Bold;
                barTmp.color = SurgiTwinBuildMenu.ColorCyanAccent;
                barTmp.alignment = TextAlignmentOptions.Center;
                barTmp.textWrappingMode = TextWrappingModes.Normal;
                barTmp.overflowMode = TextOverflowModes.Ellipsis;
                barTmp.raycastTarget = false;
            }

            GameObject integrationRoot = null;
            foreach (GameObject go in scene.GetRootGameObjects())
            {
                if (go.name == "SurgiTwinIntegration")
                {
                    integrationRoot = go;
                    break;
                }
            }
            if (integrationRoot != null)
            {
                SimulationInstrumentHud hud = integrationRoot.GetComponent<SimulationInstrumentHud>()
                    ?? integrationRoot.AddComponent<SimulationInstrumentHud>();
                var hSo = new SerializedObject(hud);
                hSo.FindProperty("statusLineText").objectReferenceValue = barTmp;
                hSo.FindProperty("scopeAnatomy").objectReferenceValue = pkgAnatomy;
                hSo.ApplyModifiedPropertiesWithoutUndo();

                EnsureLaserSimControlPanel(canvas, integrationRoot, pkgAnatomy);
            }
        }

        private static void EnsureLaserSimControlPanel(Canvas canvas, GameObject integrationRoot, PackageScopeAnatomy pkgAnatomy)
        {
            // Toggle button directly above left side of SimulationInstrumentHudBar
            Transform toggleTr = canvas.transform.Find("LaserSimToggleButton");
            GameObject toggleGo;
            if (toggleTr == null)
            {
                toggleGo = new GameObject("LaserSimToggleButton", typeof(RectTransform), typeof(Image), typeof(Button));
                toggleGo.transform.SetParent(canvas.transform, false);
                var lblGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
                lblGo.transform.SetParent(toggleGo.transform, false);
            }
            else
            {
                toggleGo = toggleTr.gameObject;
            }

            var tRt = toggleGo.GetComponent<RectTransform>();
            tRt.anchorMin = new Vector2(0.715f, 0.672f);
            tRt.anchorMax = new Vector2(0.990f, 0.712f);
            tRt.offsetMin = Vector2.zero;
            tRt.offsetMax = Vector2.zero;

            var tImg = toggleGo.GetComponent<Image>();
            tImg.color = SurgiTwinBuildMenu.ColorBluePrimary;
            var toggleBtn = toggleGo.GetComponent<Button>();
            toggleBtn.targetGraphic = tImg;

            TMP_Text toggleTmp = toggleGo.GetComponentInChildren<TMP_Text>(true);
            if (toggleTmp != null)
            {
                var lRt = toggleTmp.GetComponent<RectTransform>();
                lRt.anchorMin = Vector2.zero;
                lRt.anchorMax = Vector2.one;
                lRt.offsetMin = new Vector2(8f, 2f);
                lRt.offsetMax = new Vector2(-8f, -2f);
                toggleTmp.text = "Hide Controls (P)";
                toggleTmp.fontSize = 15f;
                toggleTmp.enableAutoSizing = false;
                toggleTmp.fontStyle = FontStyles.Bold;
                toggleTmp.color = Color.white;
                toggleTmp.alignment = TextAlignmentOptions.Center;
                toggleTmp.overflowMode = TextOverflowModes.Ellipsis;
                toggleTmp.raycastTarget = false;
            }

            // Docked right-side workstation control panel (clear of SessionHudPanel above and EndoscopePreviewPanel below, leaves centre kidney open!)
            Transform panelTr = canvas.transform.Find("LaserSimControlPanel");
            GameObject panelGo;
            if (panelTr == null)
            {
                panelGo = new GameObject("LaserSimControlPanel", typeof(RectTransform), typeof(Image), typeof(ScrollRect));
                panelGo.transform.SetParent(canvas.transform, false);
            }
            else
            {
                panelGo = panelTr.gameObject;
            }

            var pRt = panelGo.GetComponent<RectTransform>();
            pRt.anchorMin = new Vector2(0.715f, 0.325f);
            pRt.anchorMax = new Vector2(0.990f, 0.665f);
            pRt.offsetMin = Vector2.zero;
            pRt.offsetMax = Vector2.zero;

            var pImg = panelGo.GetComponent<Image>();
            pImg.color = SurgiTwinBuildMenu.ColorNavyBg;
            pImg.raycastTarget = true;

            Transform vpTr = panelGo.transform.Find("Viewport");
            GameObject vpGo;
            if (vpTr == null)
            {
                vpGo = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
                vpGo.transform.SetParent(panelGo.transform, false);
            }
            else
            {
                vpGo = vpTr.gameObject;
            }
            var vpRt = vpGo.GetComponent<RectTransform>();
            vpRt.anchorMin = Vector2.zero;
            vpRt.anchorMax = Vector2.one;
            vpRt.offsetMin = new Vector2(10f, 10f);
            vpRt.offsetMax = new Vector2(-10f, -10f);

            Transform contentTr = vpGo.transform.Find("Content");
            GameObject contentGo;
            if (contentTr == null)
            {
                contentGo = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
                contentGo.transform.SetParent(vpGo.transform, false);
            }
            else
            {
                contentGo = contentTr.gameObject;
            }
            var contentRt = contentGo.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0f, 1f);
            contentRt.anchorMax = new Vector2(1f, 1f);
            contentRt.pivot = new Vector2(0.5f, 1f);
            contentRt.anchoredPosition = Vector2.zero;
            contentRt.sizeDelta = Vector2.zero;

            var vlg = contentGo.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = 8f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var csf = contentGo.GetComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var sr = panelGo.GetComponent<ScrollRect>();
            sr.viewport = vpRt;
            sr.content = contentRt;
            sr.horizontal = false;
            sr.vertical = true;
            sr.scrollSensitivity = 25f;

            SimulationControlPanel ctrl = integrationRoot.GetComponent<SimulationControlPanel>()
                ?? integrationRoot.AddComponent<SimulationControlPanel>();
            var cSo = new SerializedObject(ctrl);
            cSo.FindProperty("scopeAnatomy").objectReferenceValue = pkgAnatomy;
            cSo.FindProperty("panelRoot").objectReferenceValue = panelGo;
            cSo.FindProperty("toggleButton").objectReferenceValue = toggleBtn;
            cSo.FindProperty("toggleButtonText").objectReferenceValue = toggleTmp;
            cSo.FindProperty("contentRoot").objectReferenceValue = contentRt;
            cSo.FindProperty("startExpanded").boolValue = true;
            cSo.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(ctrl);
        }

        private static void EmitIntegrationCheckLogs(
            Scene scene,
            Canvas canvas,
            PackageScopeAnatomy pkgAnatomy,
            FragmentManager fragMgr,
            ScopeController scope,
            LaserMachine laser,
            LaserStoneBridge bridge,
            BasketController basket,
            EndoscopeCameraRig rig,
            SimulationSessionRecorder recorder)
        {
            string[] layerNames = { "Scope", "UI", "Anatomy", "Stone", "Fragment" };
            var layerParts = new List<string>();
            foreach (string ln in layerNames)
            {
                layerParts.Add($"{ln}={LayerMask.NameToLayer(ln)}");
            }
            Debug.Log($"[IntegrateM4] Layers: {string.Join(", ", layerParts)}");

            StoneBody[] editStones = UnityEngine.Object.FindObjectsByType<StoneBody>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            Debug.Log($"[IntegrateM4] Stones with StoneBody: edit-mode={editStones.Length} (runtime stones built by PatientModelLoader when useMember4Loader={pkgAnatomy != null && pkgAnatomy.UseMember4Loader})");

            Debug.Log($"[IntegrateM4] FragmentManager: present={fragMgr != null}, settings={fragMgr != null && fragMgr.settings != null}, showHud={fragMgr != null && fragMgr.showHud}");
            Debug.Log($"[IntegrateM4] Scope: present={scope != null}, tip={scope != null && scope.tip != null}, showDebugHud={scope != null && scope.showDebugHud}");
            Debug.Log($"[IntegrateM4] Laser: LaserMachine={laser != null}, profiles={(laser != null && laser.profiles != null ? laser.profiles.Count : 0)}, LaserStoneBridge={bridge != null}, showPanel={laser != null && laser.showPanel}");
            Debug.Log($"[IntegrateM4] Basket: present={basket != null}, showPanel={basket != null && basket.showPanel}");
            Debug.Log($"[IntegrateM4] EndoscopeCameraRig: present={rig != null}, tipBound={rig != null && rig.tip != null}, sessionRecorder={recorder != null}");

            CheckCanvasOverlapAtResolution(canvas, 1920, 1080);
            CheckCanvasOverlapAtResolution(canvas, 1280, 720);
        }

        private static void CheckCanvasOverlapAtResolution(Canvas canvas, int width, int height)
        {
            if (canvas == null) return;
            var rects = new List<(string name, Rect rect)>();
            string[] tracked =
            {
                "BackButton", "ResetButton", "FocusButton", "ShowAllButton",
                "ZoomInButton", "ZoomOutButton",
                "StructurePanel", "SyntheticBanner", "GenericPlaceholderBanner",
                "ScopeControlsHint", "SimulationInstrumentHudBar",
                "LaserSimToggleButton", "LaserSimControlPanel"
            };
            foreach (string n in tracked)
            {
                Transform tr = canvas.transform.Find(n);
                if (tr != null && tr.GetComponent<RectTransform>() is RectTransform rt)
                {
                    rects.Add((n, ToScreenRect(rt, width, height)));
                }
            }
            Transform hudUi = canvas.transform.Find("SurgiTwinSessionHudUI");
            if (hudUi != null)
            {
                foreach (string n in new[] { "PersistentResearchDisclaimer", "SessionHudPanel" })
                {
                    Transform tr = hudUi.Find(n);
                    if (tr != null && tr.GetComponent<RectTransform>() is RectTransform rt)
                    {
                        rects.Add((n, ToScreenRect(rt, width, height)));
                    }
                }
            }
            // EndoscopePreviewPanel runtime position: bottom-right 320x320 with 20px margin in 1920x1080 reference space.
            float scale = Mathf.Pow(width / 1920f, 0.5f) * Mathf.Pow(height / 1080f, 0.5f);
            float pipW = 320f * scale;
            float pipM = 20f * scale;
            rects.Add(("EndoscopePreviewPanel(runtime)", new Rect(width - pipM - pipW, pipM, pipW, pipW)));

            var overlaps = new List<string>();
            for (int i = 0; i < rects.Count; i++)
            {
                for (int j = i + 1; j < rects.Count; j++)
                {
                    if (rects[i].rect.Overlaps(rects[j].rect))
                    {
                        overlaps.Add($"{rects[i].name} <-> {rects[j].name}");
                    }
                }
            }
            Debug.Log($"[IntegrateM4] UI overlap check ({width}x{height}): {(overlaps.Count == 0 ? "PASS (0 overlaps)" : "OVERLAP: " + string.Join(", ", overlaps))}");
        }

        private static Rect ToScreenRect(RectTransform rt, int width, int height)
        {
            float scale = Mathf.Pow(width / 1920f, 0.5f) * Mathf.Pow(height / 1080f, 0.5f);
            float refW = width / scale;
            float refH = height / scale;
            float xMin = (rt.anchorMin.x * refW + rt.offsetMin.x) * scale;
            float yMin = (rt.anchorMin.y * refH + rt.offsetMin.y) * scale;
            float xMax = (rt.anchorMax.x * refW + rt.offsetMax.x) * scale;
            float yMax = (rt.anchorMax.y * refH + rt.offsetMax.y) * scale;
            if (rt.anchorMin == new Vector2(0f, 1f) && rt.anchorMax == new Vector2(0f, 1f))
            {
                // Top-left fixed-size element (BackButton..ShowAllButton)
                float w = rt.sizeDelta.x * scale;
                float h = rt.sizeDelta.y * scale;
                float left = rt.anchoredPosition.x * scale;
                float top = height + rt.anchoredPosition.y * scale;
                return new Rect(left, top - h, w, h);
            }
            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }

        private static T FindInScene<T>(Scene scene) where T : Component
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

        [MenuItem("SurgiTwin/Build Standalone Win64", false, 200)]
        public static void BuildStandaloneWin64()
        {
            string buildRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "..", "Build", "SurgiTwin"));
            Directory.CreateDirectory(buildRoot);
            string exePath = Path.Combine(buildRoot, "SurgiTwin.exe");

            string[] scenes = { MainMenuPath, PatientSelectionPath, SurgicalEnvironmentPath };
            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = exePath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;
            Debug.Log($"[BuildWin64] result={summary.result}, totalErrors={summary.totalErrors}, totalWarnings={summary.totalWarnings}, totalSize={summary.totalSize} bytes, output='{exePath}'");

            if (Application.isBatchMode)
            {
                EditorApplication.Exit(summary.result == BuildResult.Succeeded ? 0 : 1);
            }
        }
    }
}
