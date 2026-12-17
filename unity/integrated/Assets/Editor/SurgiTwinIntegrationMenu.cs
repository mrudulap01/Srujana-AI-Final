using System;
using System.Collections.Generic;
using System.IO;
using SurgiTwin.Core;
using SurgiTwin.Integration;
using SurgiTwin.Patient;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Events;
using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Simulation.Tissue;
using SurgiTwin.Surgical;
using SurgiTwin.Visualization;
using TMPro;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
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

            IrrigationParticleEffects irrigationFx = scope.GetComponent<IrrigationParticleEffects>() ?? scope.gameObject.AddComponent<IrrigationParticleEffects>();
            EditorUtility.SetDirty(irrigationFx);

            TissueSystem tissue = scope.GetComponent<TissueSystem>() ?? scope.gameObject.AddComponent<TissueSystem>();
            EnsureTissueMaterials(out Material bleedParticleMat, out Material bleedDecalMat);
            tissue.scope = scope;
            tissue.laser = laser;
            tissue.fluid = fluid;
            tissue.bleedParticleMaterial = bleedParticleMat;
            tissue.bleedDecalMaterial = bleedDecalMat;
            tissue.ResolveDependencies();
            fluid.ResolveDependencies();
            EditorUtility.SetDirty(fluid);
            EditorUtility.SetDirty(tissue);

            FragmentPusher pusher = scope.GetComponent<FragmentPusher>() ?? scope.gameObject.AddComponent<FragmentPusher>();
            pusher.ResolveDependencies();
            EditorUtility.SetDirty(pusher);

            SessionRecorder localRecorder = scope.GetComponent<SessionRecorder>() ?? scope.gameObject.AddComponent<SessionRecorder>();
            localRecorder.ResolveReferences();
            EditorUtility.SetDirty(localRecorder);

            // 4. Wire EndoscopeCameraRig to Scope Tip & Camera.main.
            EndoscopeCameraRig rig = FindInScene<EndoscopeCameraRig>(scene);
            if (rig != null)
            {
                var rigSo = new SerializedObject(rig);
                rigSo.FindProperty("tip").objectReferenceValue = scope.tip;
                SerializedProperty lbProp = rigSo.FindProperty("lightBrightness");
                if (lbProp != null && Mathf.Approximately(lbProp.floatValue, 0.28f))
                    lbProp.floatValue = 0.45f;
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

            // 6-7. Run PolishUi layout pass, hide legacy clutter, build L1 Hamburger UI, and wire L5 realism lighting + Volume.
            SurgiTwinBuildMenu.PolishSurgicalEnvironmentLayout(scene, canvas);
            EnsureSurgicalHudAndControls(scene, canvas, pkgAnatomy);
            EnsureRealismLightingAndPostFx(scene);

            // 8. One Debug.Log line per check + UI overlap validation across resolutions in Closed & Open states.
            EmitIntegrationCheckLogs(scene, canvas, pkgAnatomy, fragMgr, scope, laser, bridge, basket, rig, recorder);
        }

        private const string RealismVolumePath = "Assets/Settings/SurgiTwinRealismVolume.asset";

        private static void EnsureRealismLightingAndPostFx(Scene scene)
        {
            // Dark neutral background (#141821) + post-processing on Main Camera
            Camera mainCam = Camera.main;
            if (mainCam != null)
            {
                mainCam.clearFlags = CameraClearFlags.SolidColor;
                mainCam.backgroundColor = new Color(0.078f, 0.094f, 0.129f, 1f);
                UniversalAdditionalCameraData uac = mainCam.GetComponent<UniversalAdditionalCameraData>();
                if (uac == null) uac = mainCam.gameObject.AddComponent<UniversalAdditionalCameraData>();
                uac.renderPostProcessing = true;
                EditorUtility.SetDirty(mainCam);
                EditorUtility.SetDirty(uac);
            }

            // 3-light studio setup (Key, Fill, Rim)
            GameObject keyGo = FindRootByName(scene, "KeyLight");
            if (keyGo == null) keyGo = FindRootByName(scene, "Directional Light");
            if (keyGo == null)
            {
                keyGo = new GameObject("KeyLight");
                SceneManager.MoveGameObjectToScene(keyGo, scene);
            }
            keyGo.name = "KeyLight";
            ConfigureDirectionalLight(keyGo, Quaternion.Euler(42f, -35f, 0f), new Color(1.0f, 0.97f, 0.93f), 0.95f, LightShadows.Soft);

            GameObject fillGo = FindRootByName(scene, "FillLight");
            if (fillGo == null)
            {
                fillGo = new GameObject("FillLight");
                SceneManager.MoveGameObjectToScene(fillGo, scene);
            }
            ConfigureDirectionalLight(fillGo, Quaternion.Euler(-20f, 125f, 0f), new Color(0.75f, 0.84f, 0.96f), 0.38f, LightShadows.None);

            GameObject rimGo = FindRootByName(scene, "RimLight");
            if (rimGo == null)
            {
                rimGo = new GameObject("RimLight");
                SceneManager.MoveGameObjectToScene(rimGo, scene);
            }
            ConfigureDirectionalLight(rimGo, Quaternion.Euler(22f, 165f, 0f), new Color(0.98f, 0.88f, 0.82f), 0.58f, LightShadows.None);

            // Global URP Volume with Bloom, Vignette, and ACES Tonemapping
            VolumeProfile profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(RealismVolumePath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                AssetDatabase.CreateAsset(profile, RealismVolumePath);

                Bloom bloom = profile.Add<Bloom>(true);
                bloom.threshold.overrideState = true; bloom.threshold.value = 1.05f;
                bloom.intensity.overrideState = true; bloom.intensity.value = 0.22f;
                bloom.scatter.overrideState = true; bloom.scatter.value = 0.55f;

                Vignette vig = profile.Add<Vignette>(true);
                vig.intensity.overrideState = true; vig.intensity.value = 0.18f;
                vig.smoothness.overrideState = true; vig.smoothness.value = 0.35f;

                Tonemapping tm = profile.Add<Tonemapping>(true);
                tm.mode.overrideState = true; tm.mode.value = TonemappingMode.ACES;

                AssetDatabase.AddObjectToAsset(bloom, profile);
                AssetDatabase.AddObjectToAsset(vig, profile);
                AssetDatabase.AddObjectToAsset(tm, profile);
                EditorUtility.SetDirty(profile);
                AssetDatabase.SaveAssets();
            }

            GameObject volGo = FindRootByName(scene, "SurgiTwinPostVolume");
            if (volGo == null)
            {
                volGo = new GameObject("SurgiTwinPostVolume");
                SceneManager.MoveGameObjectToScene(volGo, scene);
            }
            Volume vol = volGo.GetComponent<Volume>();
            if (vol == null) vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.priority = 1f;
            vol.sharedProfile = profile;
            EditorUtility.SetDirty(vol);

            // Wire StructureAppearance -> SimulationControlPanel
            StructureAppearance appearance = FindInScene<StructureAppearance>(scene);
            SimulationControlPanel panel = FindInScene<SimulationControlPanel>(scene);
            if (appearance != null)
            {
                appearance.smoothDisplayMeshes = true;
                var appSo = new SerializedObject(appearance);
                if (panel != null)
                {
                    SerializedProperty cpProp = appSo.FindProperty("controlPanel");
                    if (cpProp != null) cpProp.objectReferenceValue = panel;
                }
                appSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(appearance);
            }
        }

        private static void EnsureTissueMaterials(out Material particleMat, out Material decalMat)
        {
            const string resDir = "Assets/Resources";
            if (!AssetDatabase.IsValidFolder(resDir))
            {
                AssetDatabase.CreateFolder("Assets", "Resources");
            }

            const string particlePath = "Assets/Resources/TissueBleedParticle.mat";
            particleMat = AssetDatabase.LoadAssetAtPath<Material>(particlePath);
            if (particleMat == null)
            {
                Shader sh = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                            ?? Shader.Find("Universal Render Pipeline/Unlit")
                            ?? Shader.Find("Sprites/Default");
                particleMat = new Material(sh) { name = "TissueBleedParticle" };
                if (particleMat.HasProperty("_Surface")) particleMat.SetFloat("_Surface", 1f);
                if (particleMat.HasProperty("_BaseColor")) particleMat.SetColor("_BaseColor", new Color(0.8f, 0.1f, 0.1f, 0.8f));
                particleMat.renderQueue = 3100;
                AssetDatabase.CreateAsset(particleMat, particlePath);
            }

            const string decalPath = "Assets/Resources/TissueBleedDecal.mat";
            decalMat = AssetDatabase.LoadAssetAtPath<Material>(decalPath);
            if (decalMat == null)
            {
                Shader sh = Shader.Find("Universal Render Pipeline/Unlit")
                            ?? Shader.Find("Sprites/Default");
                decalMat = new Material(sh) { name = "TissueBleedDecal" };
                if (decalMat.HasProperty("_Surface")) decalMat.SetFloat("_Surface", 1f);
                if (decalMat.HasProperty("_ZWrite")) decalMat.SetFloat("_ZWrite", 0f);
                if (decalMat.HasProperty("_BaseColor")) decalMat.SetColor("_BaseColor", new Color(0.7f, 0.05f, 0.05f, 0.78f));
                decalMat.renderQueue = 3050;
                AssetDatabase.CreateAsset(decalMat, decalPath);
            }

            AssetDatabase.SaveAssets();
        }

        private static GameObject FindRootByName(Scene scene, string exactName)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (string.Equals(root.name, exactName, StringComparison.Ordinal)) return root;
            }
            return null;
        }

        private static void ConfigureDirectionalLight(GameObject go, Quaternion rot, Color col, float intensity, LightShadows shadows)
        {
            go.transform.rotation = rot;
            Light l = go.GetComponent<Light>();
            if (l == null) l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.color = col;
            l.intensity = intensity;
            l.shadows = shadows;
            EditorUtility.SetDirty(go.transform);
            EditorUtility.SetDirty(l);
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
            // Deactivate legacy default-view panels/buttons so closed state stays minimal (components stay intact on canvas/scene)
            string[] legacyToHide =
            {
                "BackButton", "ResetButton", "FocusButton", "ShowAllButton",
                "ZoomInButton", "ZoomOutButton", "StructurePanel", "SyntheticBanner",
                "GenericPlaceholderBanner", "ScopeControlsHint", "SimulationInstrumentHudBar",
                "LaserSimToggleButton", "LaserSimControlPanel"
            };
            foreach (string n in legacyToHide)
            {
                Transform tr = canvas.transform.Find(n);
                if (tr != null && tr.gameObject.activeSelf)
                {
                    tr.gameObject.SetActive(false);
                }
            }

            Transform hudUi = canvas.transform.Find("SurgiTwinSessionHudUI");
            if (hudUi != null)
            {
                foreach (string sub in new[] { "PersistentResearchDisclaimer", "SessionHudPanel" })
                {
                    Transform st = hudUi.Find(sub);
                    if (st != null && st.gameObject.activeSelf) st.gameObject.SetActive(false);
                }
            }

            // Disable old bottom SimulationInstrumentHud if attached on integrationRoot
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
                SimulationInstrumentHud oldHud = integrationRoot.GetComponent<SimulationInstrumentHud>();
                if (oldHud != null)
                {
                    oldHud.enabled = false;
                    EditorUtility.SetDirty(oldHud);
                }
            }

            // Build L1 Faint Bottom-Centre Disclaimer ("RESEARCH PROTOTYPE - NOT FOR CLINICAL USE - illustrative rendering")
            GameObject discGo = EnsureUiChild(canvas.transform, "FaintResearchDisclaimer", typeof(RectTransform), typeof(TextMeshProUGUI));
            var discRt = discGo.GetComponent<RectTransform>();
            discRt.anchorMin = new Vector2(0.200f, 0.006f);
            discRt.anchorMax = new Vector2(0.800f, 0.036f);
            discRt.offsetMin = Vector2.zero;
            discRt.offsetMax = Vector2.zero;
            var discTmp = discGo.GetComponent<TextMeshProUGUI>();
            discTmp.text = SessionHud.ResearchDisclaimerText;
            discTmp.fontSize = 13f;
            discTmp.enableAutoSizing = false;
            discTmp.fontStyle = FontStyles.Normal;
            discTmp.color = new Color(1f, 1f, 1f, 0.45f);
            discTmp.alignment = TextAlignmentOptions.Center;
            discTmp.overflowMode = TextOverflowModes.Ellipsis;
            discTmp.raycastTarget = false;

            // Build L1 Short Fading Toast Banner (2.5 s)
            GameObject toastGo = EnsureUiChild(canvas.transform, "ToastBanner", typeof(RectTransform), typeof(Image), typeof(CanvasGroup));
            var toastRt = toastGo.GetComponent<RectTransform>();
            toastRt.anchorMin = new Vector2(0.280f, 0.050f);
            toastRt.anchorMax = new Vector2(0.720f, 0.095f);
            toastRt.offsetMin = Vector2.zero;
            toastRt.offsetMax = Vector2.zero;
            var toastBg = toastGo.GetComponent<Image>();
            toastBg.color = new Color(0.05f, 0.09f, 0.19f, 0.90f);
            toastBg.raycastTarget = false;
            var toastCg = toastGo.GetComponent<CanvasGroup>();
            toastCg.alpha = 0f;
            toastCg.blocksRaycasts = false;
            toastCg.interactable = false;

            GameObject toastLblGo = EnsureUiChild(toastGo.transform, "ToastText", typeof(RectTransform), typeof(TextMeshProUGUI));
            var tLblRt = toastLblGo.GetComponent<RectTransform>();
            tLblRt.anchorMin = Vector2.zero; tLblRt.anchorMax = Vector2.one;
            tLblRt.offsetMin = new Vector2(12f, 2f); tLblRt.offsetMax = new Vector2(-12f, -2f);
            var toastTmp = toastLblGo.GetComponent<TextMeshProUGUI>();
            toastTmp.text = "";
            toastTmp.fontSize = 16f;
            toastTmp.enableAutoSizing = false;
            toastTmp.fontStyle = FontStyles.Bold;
            toastTmp.color = SurgiTwinBuildMenu.ColorCyanAccent;
            toastTmp.alignment = TextAlignmentOptions.Center;
            toastTmp.overflowMode = TextOverflowModes.Ellipsis;
            toastTmp.raycastTarget = false;

            if (integrationRoot != null)
            {
                EnsureHamburgerDrawerUi(canvas, integrationRoot, pkgAnatomy, toastCg, toastTmp);
            }
        }

        private static GameObject EnsureUiChild(Transform parent, string name, params Type[] components)
        {
            Transform existing = parent.Find(name);
            if (existing != null) return existing.gameObject;
            var go = new GameObject(name, components);
            go.transform.SetParent(parent, false);
            return go;
        }

        private static void EnsureHamburgerDrawerUi(
            Canvas canvas,
            GameObject integrationRoot,
            PackageScopeAnatomy pkgAnatomy,
            CanvasGroup toastCg,
            TMP_Text toastTmp)
        {
            // 1. Sliding Left Drawer (360 px at 1080p, scroll inside so it fits 1280x720)
            GameObject drawerGo = EnsureUiChild(canvas.transform, "HamburgerDrawer", typeof(RectTransform), typeof(Image), typeof(CanvasGroup));
            var dRt = drawerGo.GetComponent<RectTransform>();
            dRt.anchorMin = new Vector2(0f, 0f);
            dRt.anchorMax = new Vector2(0f, 1f);
            dRt.pivot = new Vector2(0f, 0.5f);
            dRt.sizeDelta = new Vector2(SimulationControlPanel.DrawerWidthRef, 0f);
            dRt.anchoredPosition = new Vector2(-(SimulationControlPanel.DrawerWidthRef + 8f), 0f);
            var dImg = drawerGo.GetComponent<Image>();
            dImg.color = new Color(0.039f, 0.067f, 0.157f, 0.96f);
            dImg.raycastTarget = true;
            var dCg = drawerGo.GetComponent<CanvasGroup>();
            dCg.alpha = 0f;
            dCg.interactable = false;
            dCg.blocksRaycasts = false;

            // Drawer Sticky Header (top 154 px; leaves X=[16,60], Y=[-16,-60] clear for HamburgerButton/X)
            GameObject hdrGo = EnsureUiChild(drawerGo.transform, "DrawerHeader", typeof(RectTransform), typeof(Image));
            var hdrRt = hdrGo.GetComponent<RectTransform>();
            hdrRt.anchorMin = new Vector2(0f, 1f); hdrRt.anchorMax = new Vector2(1f, 1f);
            hdrRt.pivot = new Vector2(0.5f, 1f);
            hdrRt.sizeDelta = new Vector2(0f, 158f);
            hdrRt.anchoredPosition = Vector2.zero;
            hdrGo.GetComponent<Image>().color = new Color(0.055f, 0.095f, 0.215f, 1f);

            GameObject hdrTitleGo = EnsureUiChild(hdrGo.transform, "DrawerTitle", typeof(RectTransform), typeof(TextMeshProUGUI));
            var htRt = hdrTitleGo.GetComponent<RectTransform>();
            htRt.anchorMin = new Vector2(0f, 1f); htRt.anchorMax = new Vector2(1f, 1f);
            htRt.pivot = new Vector2(0.5f, 1f);
            htRt.offsetMin = new Vector2(70f, -58f); htRt.offsetMax = new Vector2(-10f, -14f);
            var htTmp = hdrTitleGo.GetComponent<TextMeshProUGUI>();
            htTmp.text = "SurgiTwin Controls (P)";
            htTmp.fontSize = 18f;
            htTmp.enableAutoSizing = false;
            htTmp.fontStyle = FontStyles.Bold;
            htTmp.color = Color.white;
            htTmp.alignment = TextAlignmentOptions.MidlineLeft;
            htTmp.raycastTarget = false;

            TMP_Text statusTmp = EnsureHeaderInfoText(hdrGo.transform, "HeaderStatusText", -62f, -104f, 12.5f, SurgiTwinBuildMenu.ColorCyanAccent, "Patient: - | Study: -");
            TMP_Text synthTmp = EnsureHeaderInfoText(hdrGo.transform, "HeaderSyntheticText", -104f, -130f, 11.5f, new Color(1f, 0.80f, 0.28f, 1f), "");
            TMP_Text phTmp = EnsureHeaderInfoText(hdrGo.transform, "HeaderPlaceholderText", -130f, -156f, 11.5f, new Color(0.65f, 0.92f, 1f, 1f), "GENERIC PLACEHOLDER lumen - not from the CT");

            // ScrollRect filling drawer below header
            GameObject scrollGo = EnsureUiChild(drawerGo.transform, "DrawerScroll", typeof(RectTransform), typeof(ScrollRect));
            var srRt = scrollGo.GetComponent<RectTransform>();
            srRt.anchorMin = Vector2.zero; srRt.anchorMax = Vector2.one;
            srRt.offsetMin = new Vector2(8f, 8f); srRt.offsetMax = new Vector2(-10f, -162f);

            GameObject vpGo = EnsureUiChild(scrollGo.transform, "Viewport", typeof(RectTransform), typeof(RectMask2D));
            var vpRt = vpGo.GetComponent<RectTransform>();
            vpRt.anchorMin = Vector2.zero; vpRt.anchorMax = Vector2.one;
            vpRt.offsetMin = Vector2.zero; vpRt.offsetMax = Vector2.zero;

            GameObject contentGo = EnsureUiChild(vpGo.transform, "Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            var contentRt = contentGo.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0f, 1f); contentRt.anchorMax = new Vector2(1f, 1f);
            contentRt.pivot = new Vector2(0.5f, 1f);
            contentRt.anchoredPosition = Vector2.zero;
            contentRt.sizeDelta = Vector2.zero;

            var vlg = contentGo.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = 6f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            contentGo.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var sr = scrollGo.GetComponent<ScrollRect>();
            sr.viewport = vpRt;
            sr.content = contentRt;
            sr.horizontal = false;
            sr.vertical = true;
            sr.scrollSensitivity = 25f;

            // 2. Top-left 44px Hamburger Button (sits above HamburgerDrawer in sibling order so X remains clickable)
            GameObject hbGo = EnsureUiChild(canvas.transform, "HamburgerButton", typeof(RectTransform), typeof(Image), typeof(Button));
            hbGo.transform.SetAsLastSibling();
            var hbRt = hbGo.GetComponent<RectTransform>();
            hbRt.anchorMin = new Vector2(0f, 1f);
            hbRt.anchorMax = new Vector2(0f, 1f);
            hbRt.pivot = new Vector2(0f, 1f);
            hbRt.sizeDelta = new Vector2(44f, 44f);
            hbRt.anchoredPosition = new Vector2(16f, -16f);

            var hbImg = hbGo.GetComponent<Image>();
            hbImg.color = Color.white;
            var hbBtn = hbGo.GetComponent<Button>();
            hbBtn.targetGraphic = hbImg;
            ColorBlock cb = hbBtn.colors;
            cb.normalColor = new Color(0.086f, 0.141f, 0.290f, 0.92f);
            cb.highlightedColor = SurgiTwinBuildMenu.ColorBluePrimary;
            cb.pressedColor = new Color(0.075f, 0.227f, 0.486f, 1f);
            cb.selectedColor = cb.normalColor;
            hbBtn.colors = cb;
            Navigation nav = hbBtn.navigation;
            nav.mode = Navigation.Mode.None;
            hbBtn.navigation = nav;

            RectTransform bar1 = EnsureHamburgerBar(hbGo.transform, "Bar1", 7f);
            RectTransform bar2 = EnsureHamburgerBar(hbGo.transform, "Bar2", 0f);
            RectTransform bar3 = EnsureHamburgerBar(hbGo.transform, "Bar3", -7f);

            // Wire SimulationControlPanel + PackageScopeAnatomy placeholder label
            SimulationControlPanel ctrl = integrationRoot.GetComponent<SimulationControlPanel>()
                ?? integrationRoot.AddComponent<SimulationControlPanel>();
            var cSo = new SerializedObject(ctrl);
            cSo.FindProperty("scopeAnatomy").objectReferenceValue = pkgAnatomy;
            cSo.FindProperty("panelRoot").objectReferenceValue = drawerGo;
            cSo.FindProperty("toggleButton").objectReferenceValue = hbBtn;
            cSo.FindProperty("toggleButtonText").objectReferenceValue = null;
            cSo.FindProperty("contentRoot").objectReferenceValue = contentRt;
            cSo.FindProperty("startExpanded").boolValue = false;
            cSo.FindProperty("drawerRect").objectReferenceValue = dRt;
            cSo.FindProperty("drawerCanvasGroup").objectReferenceValue = dCg;
            cSo.FindProperty("bar1Rect").objectReferenceValue = bar1;
            cSo.FindProperty("bar2Rect").objectReferenceValue = bar2;
            cSo.FindProperty("bar3Rect").objectReferenceValue = bar3;
            cSo.FindProperty("toastGroup").objectReferenceValue = toastCg;
            cSo.FindProperty("toastText").objectReferenceValue = toastTmp;
            cSo.FindProperty("headerStatusText").objectReferenceValue = statusTmp;
            cSo.FindProperty("headerSyntheticText").objectReferenceValue = synthTmp;
            cSo.FindProperty("headerPlaceholderText").objectReferenceValue = phTmp;
            cSo.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(ctrl);

            if (pkgAnatomy != null)
            {
                var pSo = new SerializedObject(pkgAnatomy);
                pSo.FindProperty("placeholderBannerText").objectReferenceValue = phTmp;
                pSo.FindProperty("controlsHintText").objectReferenceValue = null;
                pSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(pkgAnatomy);
            }
        }

        private static TMP_Text EnsureHeaderInfoText(Transform parent, string name, float yTop, float yBot, float fontSize, Color color, string defText)
        {
            GameObject go = EnsureUiChild(parent, name, typeof(RectTransform), typeof(TextMeshProUGUI));
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f); rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(10f, yBot); rt.offsetMax = new Vector2(-10f, yTop);
            var tmp = go.GetComponent<TextMeshProUGUI>();
            if (string.IsNullOrEmpty(tmp.text)) tmp.text = defText;
            tmp.fontSize = fontSize;
            tmp.enableAutoSizing = false;
            tmp.color = color;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static RectTransform EnsureHamburgerBar(Transform parent, string name, float yPos)
        {
            GameObject go = EnsureUiChild(parent, name, typeof(RectTransform), typeof(Image));
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(22f, 3f);
            rt.anchoredPosition = new Vector2(0f, yPos);
            rt.localRotation = Quaternion.identity;
            var img = go.GetComponent<Image>();
            img.color = Color.white;
            img.raycastTarget = false;
            return rt;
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

            CheckCanvasOverlapAtResolution(canvas, 1280, 720, drawerOpen: false);
            CheckCanvasOverlapAtResolution(canvas, 1280, 720, drawerOpen: true);
            CheckCanvasOverlapAtResolution(canvas, 1600, 900, drawerOpen: false);
            CheckCanvasOverlapAtResolution(canvas, 1600, 900, drawerOpen: true);
            CheckCanvasOverlapAtResolution(canvas, 1920, 1080, drawerOpen: false);
            CheckCanvasOverlapAtResolution(canvas, 1920, 1080, drawerOpen: true);
        }

        private static void CheckCanvasOverlapAtResolution(Canvas canvas, int width, int height, bool drawerOpen)
        {
            if (canvas == null) return;
            var rects = new List<(string name, Rect rect)>();
            if (drawerOpen)
            {
                Transform dTr = canvas.transform.Find("HamburgerDrawer");
                if (dTr != null && dTr.GetComponent<RectTransform>() is RectTransform dRt)
                {
                    // Measure drawer in its open position (anchored x=0, width 360 in ref coords)
                    float sc = Mathf.Pow(width / 1920f, 0.5f) * Mathf.Pow(height / 1080f, 0.5f);
                    rects.Add(("HamburgerDrawer", new Rect(0f, 0f, SimulationControlPanel.DrawerWidthRef * sc, height)));
                }
            }
            else
            {
                Transform hTr = canvas.transform.Find("HamburgerButton");
                if (hTr != null && hTr.GetComponent<RectTransform>() is RectTransform hRt)
                {
                    rects.Add(("HamburgerButton", ToScreenRect(hRt, width, height)));
                }
            }

            foreach (string n in new[] { "FaintResearchDisclaimer", "ToastBanner" })
            {
                Transform tr = canvas.transform.Find(n);
                if (tr != null && tr.GetComponent<RectTransform>() is RectTransform rt)
                {
                    rects.Add((n, ToScreenRect(rt, width, height)));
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
            string stateLabel = drawerOpen ? "OPEN" : "CLOSED";
            Debug.Log($"[IntegrateM4] UI overlap check ({width}x{height}, {stateLabel}): {(overlaps.Count == 0 ? "PASS (0 overlaps)" : "OVERLAP: " + string.Join(", ", overlaps))}");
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
