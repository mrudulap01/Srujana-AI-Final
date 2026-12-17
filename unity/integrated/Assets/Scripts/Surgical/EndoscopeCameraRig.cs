using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Instruments;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace SurgiTwin.Surgical
{
    /// <summary>
    /// Attaches an endoscope camera + tip illumination to <see cref="tip"/> (auto-finding
    /// Member 4's <see cref="ScopeController"/> every 0.5 s if left empty), renders into a
    /// bottom-right circular 320x320 preview or full-screen via Tab, and provides optional
    /// visual-only simulated endoscope overlay effects (toggled with G).
    /// </summary>
    public class EndoscopeCameraRig : MonoBehaviour
    {
        private const float AutoAttachIntervalSeconds = 0.5f;
        private const string NoScopeStatusText = "Endoscope: no scope in scene";
        private const string PipEffectLabelText = "Simulated effect";
        private const string FullscreenEffectLabelText = "Simulated effect (G: toggle)";
        private const string PrefWinX = "SurgiTwin_EndoWin_X";
        private const string PrefWinY = "SurgiTwin_EndoWin_Y";
        private const string PrefWinSize = "SurgiTwin_EndoWin_Size";
        private const float MinWindowPx = 200f;
        private const float MaxWindowHeightRatio = 0.60f;

        [Header("Scope Tip Override (auto-finds ScopeController.tip every 0.5 s if null)")]
        public Transform tip;

        [Header("Camera Orientation Offset (relative to Tip)")]
        [SerializeField] private Vector3 localPositionOffset = new Vector3(0f, 0f, 0.0005f);
        [SerializeField] private Vector3 localEulerOffset = Vector3.zero;
        [SerializeField] private float gizmoAxisLength = 0.015f;

        [Header("Camera Settings")]
        [SerializeField] private Camera mainCamera;
        [SerializeField] private float nearClip = 0.0005f;
        [SerializeField] private float farClip = 0.5f;
        [SerializeField] private float fieldOfView = 90f;
        [SerializeField] private int renderTextureSize = 320;

        [Header("Tip Illumination (Anatomy & Stone layers only)")]
        [SerializeField] private bool lightEnabled = true;
        [Range(0f, 1f)] [SerializeField] private float lightBrightness = 0.45f;
        [Range(0f, 2f)] [SerializeField] private float spotLightIntensity = 0.0025f;
        [Range(0f, 0.5f)] [SerializeField] private float pointFillIntensity = 0.0004f;
        [SerializeField] private float spotRangeMetres = 0.06f;
        [SerializeField] private float spotAngleDeg = 90f;
        [SerializeField] private float lightStandOffMetres = 0.18f;
        [SerializeField] private Color warmWhiteColor = new Color(1.0f, 0.96f, 0.90f, 1f);

        public bool LightEnabled => lightEnabled;
        public float LightBrightness => lightBrightness;

        [Header("Visibility Effects (purely visual simulated effect - not real optics/fluid)")]
        [SerializeField] private bool effectsEnabled = true;
        [Range(0f, 0.3f)] [SerializeField] private float irrigationTintStrength = 0.1f;
        [SerializeField] private Color irrigationTintColor = new Color(0.14f, 0.72f, 0.76f, 1f);
        [SerializeField] private Key toggleEffectsKey = Key.G;

        [Header("UI Preview Panel (bottom-right 320x320)")]
        [SerializeField] private RawImage previewImage;
        [SerializeField] private Vector2 panelSize = new Vector2(320f, 320f);
        [SerializeField] private Vector2 panelMargin = new Vector2(20f, 20f);

        private Camera endoscopeCamera;
        private UniversalAdditionalCameraData endoUac;
        private Light tipSpotLight;
        private Light tipFillLight;
        private RenderTexture previewTexture;
        private bool isEndoscopeMain;
        private bool stoppedAutoSearch;
        private float nextSearchTime;
        private Transform attachedTip;

        private bool effectsUiInitialized;
        private bool cachedHasScope;
        private bool cachedEffectsEnabled;
        private bool cachedIsEndoscopeMain;
        private float cachedTintStrength = -1f;
        private int cachedHazeAlphaQ = -1;
        private Color cachedHazeColor;

        private Canvas uiCanvas;
        private GameObject previewRoot;
        private RectTransform previewRect;
        private GameObject circleViewportGo;
        private Image previewMaskImage;
        private Mask previewMaskComponent;
        private Image previewTintOverlay;
        private Image previewHazeOverlay;
        private Image previewVignetteOverlay;
        private TMP_Text previewEffectBadge;
        private GameObject noScopeBadge;

        private GameObject fullscreenOverlayRoot;
        private Image fullscreenTintOverlay;
        private Image fullscreenHazeOverlay;
        private Image fullscreenVignetteOverlay;
        private TMP_Text fullscreenEffectBadge;
        private float hazeAlpha;
        private Color hazeColor = new Color(0.82f, 0.76f, 0.62f, 1f);
        private IrrigationParticleEffects cachedIrrigationFx;

        private Texture2D circleMaskTex;
        private Sprite circleMaskSprite;
        private Texture2D vignetteTex;
        private Sprite vignetteSprite;

        public static bool IsPointerBusyOnWindow { get; private set; }
        public RectTransform PreviewPanelRect => previewRect;
        public RectTransform DragStripRect { get; private set; }
        public RectTransform ResizeHandleRect { get; private set; }
        public int CurrentRenderTextureSize => previewTexture != null ? previewTexture.width : 0;

        public Camera EndoscopeCamera => endoscopeCamera;
        public bool IsEndoscopeMain => isEndoscopeMain;
        public bool EffectsEnabled => effectsEnabled;
        public bool HasAttachedTip => tip != null;

        private void Awake()
        {
            if (mainCamera == null)
            {
                mainCamera = Camera.main;
            }

            CreateProceduralOverlaySprites();
            CreateRenderTexture();
            CreateEndoscopeCameraAndLights();
            EnsurePreviewAndEffectUi();
            TryResolveScopeTipImmediate();
            SyncTipAttachment(force: true);
            ApplyCameraRouting();
            RefreshEffectsAndVisibilityUi();
        }

        private void Update()
        {
            if (tip == null && !stoppedAutoSearch && Time.unscaledTime >= nextSearchTime)
            {
                nextSearchTime = Time.unscaledTime + AutoAttachIntervalSeconds;
                TryResolveScopeTipImmediate();
            }

            if (tip != attachedTip)
            {
                SyncTipAttachment(force: false);
                ApplyCameraRouting();
                RefreshEffectsAndVisibilityUi();
            }

            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                if (tip != null && kb.tabKey.wasPressedThisFrame)
                {
                    SwapViews();
                }

                if (kb[toggleEffectsKey].wasPressedThisFrame)
                {
                    ToggleEffects();
                }
            }

            SyncIrrigationHazeAndEffects();
            RefreshEffectsAndVisibilityUi();
        }

        private void SyncIrrigationHazeAndEffects()
        {
            if (cachedIrrigationFx == null)
            {
                cachedIrrigationFx = tip != null
                    ? tip.GetComponentInParent<IrrigationParticleEffects>()
                    : FindFirstObjectByType<IrrigationParticleEffects>();
            }
            if (cachedIrrigationFx != null)
            {
                cachedIrrigationFx.SetEffectsVisible(effectsEnabled);
                hazeAlpha = Mathf.Clamp01(effectsEnabled ? cachedIrrigationFx.HazeAlpha : 0f);
                hazeColor = cachedIrrigationFx.HazeTint;
            }
        }

        private void OnValidate()
        {
            irrigationTintStrength = Mathf.Clamp(irrigationTintStrength, 0f, 0.3f);
            spotRangeMetres = Mathf.Max(0.005f, spotRangeMetres);
            spotAngleDeg = Mathf.Clamp(spotAngleDeg, 10f, 170f);
            if (Application.isPlaying)
            {
                ApplyCameraLocalOffsets();
                ApplyLightSettings();
                RefreshEffectsAndVisibilityUi();
            }
        }

        private void OnDisable()
        {
            IsPointerBusyOnWindow = false;
        }

        private void OnDestroy()
        {
            IsPointerBusyOnWindow = false;
            if (endoscopeCamera != null)
            {
                endoscopeCamera.targetTexture = null;
            }

            if (mainCamera != null && isEndoscopeMain)
            {
                mainCamera.targetTexture = null;
            }

            if (previewTexture != null)
            {
                previewTexture.Release();
                Destroy(previewTexture);
                previewTexture = null;
            }

            if (circleMaskSprite != null) Destroy(circleMaskSprite);
            if (circleMaskTex != null) Destroy(circleMaskTex);
            if (vignetteSprite != null) Destroy(vignetteSprite);
            if (vignetteTex != null) Destroy(vignetteTex);
        }

        private void OnDrawGizmos()
        {
            Transform targetTip = tip;
            if (targetTip == null)
            {
                ScopeController sc = FindFirstObjectByType<ScopeController>();
                if (sc != null)
                {
                    targetTip = sc.tip != null ? sc.tip : sc.transform.Find("Tip");
                }
            }

            if (targetTip == null)
            {
                return;
            }

            float len = Mathf.Max(0.003f, gizmoAxisLength);
            Vector3 origin = targetTip.position;

            Gizmos.color = Color.red;
            Gizmos.DrawLine(origin, origin + targetTip.right * len);

            Gizmos.color = Color.green;
            Gizmos.DrawLine(origin, origin + targetTip.up * len);

            Gizmos.color = Color.blue;
            Gizmos.DrawLine(origin, origin + targetTip.forward * len);

            Gizmos.color = Color.cyan;
            Gizmos.DrawWireSphere(targetTip.TransformPoint(localPositionOffset), len * 0.12f);
        }

        public void SetTip(Transform newTip)
        {
            tip = newTip;
            stoppedAutoSearch = newTip != null;
            SyncTipAttachment(force: true);
            ApplyCameraRouting();
            RefreshEffectsAndVisibilityUi();
        }

        public void SwapViews()
        {
            if (tip == null)
            {
                return;
            }

            isEndoscopeMain = !isEndoscopeMain;
            ApplyCameraRouting();
            RefreshEffectsAndVisibilityUi();
        }

        public void ToggleEffects()
        {
            effectsEnabled = !effectsEnabled;
            RefreshEffectsAndVisibilityUi();
        }

        public void SetLightEnabled(bool enabled)
        {
            lightEnabled = enabled;
            ApplyLightSettings();
        }

        public void ToggleLight()
        {
            SetLightEnabled(!lightEnabled);
        }

        public void SetLightBrightness(float normalized01)
        {
            lightBrightness = Mathf.Clamp01(normalized01);
            if (lightBrightness <= 0.005f) lightEnabled = false;
            else if (!lightEnabled) lightEnabled = true;
            ApplyLightSettings();
        }

        private void TryResolveScopeTipImmediate()
        {
            if (tip != null)
            {
                stoppedAutoSearch = true;
                return;
            }

            ScopeController sc = FindFirstObjectByType<ScopeController>();
            if (sc != null)
            {
                Transform foundTip = sc.tip != null ? sc.tip : sc.transform.Find("Tip");
                if (foundTip != null)
                {
                    tip = foundTip;
                    stoppedAutoSearch = true;
                }
            }
        }

        private void SyncTipAttachment(bool force)
        {
            if (!force && tip == attachedTip)
            {
                return;
            }

            attachedTip = tip;
            if (endoscopeCamera != null)
            {
                Transform parent = tip != null ? tip : transform;
                endoscopeCamera.transform.SetParent(parent, false);
                ApplyCameraLocalOffsets();
                endoscopeCamera.enabled = tip != null;
            }

            if (tip == null)
            {
                isEndoscopeMain = false;
            }

            ApplyLightSettings();
        }

        private void ApplyCameraLocalOffsets()
        {
            if (endoscopeCamera != null)
            {
                endoscopeCamera.transform.localPosition = localPositionOffset;
                endoscopeCamera.transform.localRotation = Quaternion.Euler(localEulerOffset);
            }
        }

        private void CreateRenderTexture()
        {
            int size = Mathf.Clamp(renderTextureSize, 64, 2048);
            previewTexture = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32)
            {
                name = "EndoscopePreviewRT"
            };
            previewTexture.Create();
        }

        private void CreateEndoscopeCameraAndLights()
        {
            Transform parent = tip != null ? tip : transform;
            var camGo = new GameObject("EndoscopeCamera");
            camGo.transform.SetParent(parent, false);
            camGo.transform.localPosition = localPositionOffset;
            camGo.transform.localRotation = Quaternion.Euler(localEulerOffset);

            endoscopeCamera = camGo.AddComponent<Camera>();
            endoscopeCamera.nearClipPlane = nearClip;
            endoscopeCamera.farClipPlane = farClip;
            endoscopeCamera.fieldOfView = fieldOfView;
            endoscopeCamera.depth = mainCamera != null ? mainCamera.depth - 1f : -1f;
            endoscopeCamera.clearFlags = CameraClearFlags.SolidColor;
            endoscopeCamera.backgroundColor = new Color(0.02f, 0.01f, 0.015f, 1f);
            endoscopeCamera.allowMSAA = false;
            endoUac = camGo.GetComponent<UniversalAdditionalCameraData>();
            if (endoUac == null) endoUac = camGo.AddComponent<UniversalAdditionalCameraData>();
            endoUac.renderPostProcessing = isEndoscopeMain;

            int lightMask = LayerMask.GetMask("Anatomy", "Stone", "Fragment");
            if (lightMask == 0)
            {
                lightMask = LayerMask.GetMask("Anatomy", "Stone");
            }
            if (lightMask == 0)
            {
                Debug.LogWarning(
                    "EndoscopeCameraRig: Layers 'Anatomy' and/or 'Stone' not found; falling back to Everything culling mask.");
                lightMask = ~0;
            }

            // Primary warm-white spot light mounted on the endoscope camera.
            var spotGo = new GameObject("TipSpotLight");
            spotGo.transform.SetParent(camGo.transform, false);
            tipSpotLight = spotGo.AddComponent<Light>();
            tipSpotLight.type = LightType.Spot;
            tipSpotLight.shadows = LightShadows.None;
            tipSpotLight.cullingMask = lightMask;

            // Very weak point light fill right around the tip.
            var fillGo = new GameObject("TipFillLight");
            fillGo.transform.SetParent(camGo.transform, false);
            tipFillLight = fillGo.AddComponent<Light>();
            tipFillLight.type = LightType.Point;
            tipFillLight.shadows = LightShadows.None;
            tipFillLight.cullingMask = lightMask;

            ApplyLightSettings();
        }

        private void ApplyLightSettings()
        {
            bool hasScope = tip != null;
            bool on = hasScope && lightEnabled && lightBrightness > 0.005f;
            float b = Mathf.Clamp01(lightBrightness);
            // Exponential perceptual curve mapped strictly above URP's 0.001 intensity cull floor for 1%..100%.
            float curve = on ? Mathf.Pow(b, 1.8f) : 0f;
            float spotScale = spotLightIntensity > 0f ? (spotLightIntensity / 0.0025f) : 1f;
            float fillScale = pointFillIntensity > 0f ? (pointFillIntensity / 0.0004f) : 1f;
            float standOff = Mathf.Max(0.05f, lightStandOffMetres);

            if (tipSpotLight != null)
            {
                tipSpotLight.transform.localPosition = new Vector3(0f, 0f, -standOff);
                tipSpotLight.enabled = on;
                tipSpotLight.range = Mathf.Max(0.08f, spotRangeMetres + standOff + 0.04f);
                float halfViewRad = Mathf.Clamp(fieldOfView * 0.5f, 15f, 65f) * Mathf.Deg2Rad;
                float effectiveAngle = Mathf.Clamp(Mathf.Atan(0.035f / standOff) * Mathf.Rad2Deg * 2f, 12f, 45f);
                if (spotAngleDeg < effectiveAngle) effectiveAngle = Mathf.Max(12f, spotAngleDeg);
                _ = halfViewRad;
                tipSpotLight.spotAngle = effectiveAngle;
                tipSpotLight.innerSpotAngle = effectiveAngle * 0.38f;
                tipSpotLight.intensity = on ? Mathf.Lerp(0.002f, 0.12f * spotScale, curve) : 0f;
                tipSpotLight.color = warmWhiteColor;
            }

            if (tipFillLight != null)
            {
                tipFillLight.transform.localPosition = new Vector3(0f, 0f, -standOff);
                tipFillLight.enabled = on;
                tipFillLight.range = Mathf.Max(0.08f, spotRangeMetres + standOff);
                tipFillLight.intensity = on ? Mathf.Lerp(0.0015f, 0.025f * fillScale, curve) : 0f;
                tipFillLight.color = warmWhiteColor;
            }
        }

        private void EnsurePreviewAndEffectUi()
        {
            if (previewImage != null)
            {
                previewRoot = previewImage.transform.parent != null && previewImage.transform.parent.name == "EndoscopePreviewPanel"
                    ? previewImage.transform.parent.gameObject
                    : previewImage.gameObject;
                uiCanvas = previewImage.GetComponentInParent<Canvas>();
                if (uiCanvas != null)
                {
                    ConfigureCanvasScaler(uiCanvas.gameObject);
                }
                return;
            }

            var canvasGo = new GameObject("EndoscopePreviewCanvas");
            canvasGo.transform.SetParent(transform, false);
            uiCanvas = canvasGo.AddComponent<Canvas>();
            uiCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            uiCanvas.sortingOrder = 50;
            ConfigureCanvasScaler(canvasGo);
            canvasGo.AddComponent<GraphicRaycaster>();

            // Full-screen simulated endoscope overlay (added BEFORE bottom-right PiP so PiP renders above it).
            CreateFullscreenEffectOverlay(canvasGo.transform);

            // Bottom-right movable & resizable square container holding the circular mask window.
            previewRoot = new GameObject("EndoscopePreviewPanel", typeof(RectTransform), typeof(Image));
            previewRoot.transform.SetParent(canvasGo.transform, false);
            previewRect = previewRoot.GetComponent<RectTransform>();
            previewRect.anchorMin = Vector2.zero;
            previewRect.anchorMax = Vector2.zero;
            previewRect.pivot = Vector2.zero;
            Image rootBg = previewRoot.GetComponent<Image>();
            rootBg.color = new Color(0.03f, 0.05f, 0.11f, 0.35f);
            rootBg.raycastTarget = true;
            var rootDrag = previewRoot.AddComponent<WindowPointerHandler>();
            rootDrag.Init(this, isResize: false, movePanel: true);

            // Inner masked circular viewport filling the square container cleanly
            circleViewportGo = new GameObject("CircleViewport", typeof(RectTransform), typeof(Image), typeof(Mask));
            circleViewportGo.transform.SetParent(previewRoot.transform, false);
            StretchRect(circleViewportGo.GetComponent<RectTransform>());

            previewMaskImage = circleViewportGo.GetComponent<Image>();
            previewMaskImage.sprite = circleMaskSprite;
            previewMaskImage.color = Color.white;
            previewMaskImage.raycastTarget = false;

            previewMaskComponent = circleViewportGo.GetComponent<Mask>();
            previewMaskComponent.showMaskGraphic = false;

            var feedGo = new GameObject("EndoscopeFeed", typeof(RectTransform), typeof(RawImage));
            feedGo.transform.SetParent(circleViewportGo.transform, false);
            StretchRect(feedGo.GetComponent<RectTransform>());
            previewImage = feedGo.GetComponent<RawImage>();
            previewImage.raycastTarget = false;

            var tintGo = new GameObject("SimulatedIrrigationTint", typeof(RectTransform), typeof(Image));
            tintGo.transform.SetParent(circleViewportGo.transform, false);
            StretchRect(tintGo.GetComponent<RectTransform>());
            previewTintOverlay = tintGo.GetComponent<Image>();
            previewTintOverlay.raycastTarget = false;

            var hazeGo = new GameObject("SimulatedFluidHaze", typeof(RectTransform), typeof(Image));
            hazeGo.transform.SetParent(circleViewportGo.transform, false);
            StretchRect(hazeGo.GetComponent<RectTransform>());
            previewHazeOverlay = hazeGo.GetComponent<Image>();
            previewHazeOverlay.raycastTarget = false;
            previewHazeOverlay.gameObject.SetActive(false);

            var vigGo = new GameObject("SimulatedVignette", typeof(RectTransform), typeof(Image));
            vigGo.transform.SetParent(circleViewportGo.transform, false);
            StretchRect(vigGo.GetComponent<RectTransform>());
            previewVignetteOverlay = vigGo.GetComponent<Image>();
            previewVignetteOverlay.sprite = vignetteSprite;
            previewVignetteOverlay.color = Color.white;
            previewVignetteOverlay.raycastTarget = false;

            previewEffectBadge = CreateUiText(
                circleViewportGo.transform,
                "SimulatedEffectBadge",
                PipEffectLabelText,
                16f,
                new Color(0.133f, 0.827f, 0.933f, 0.95f),
                TextAlignmentOptions.Center);
            RectTransform badgeRt = previewEffectBadge.GetComponent<RectTransform>();
            badgeRt.anchorMin = new Vector2(0.15f, 0.06f);
            badgeRt.anchorMax = new Vector2(0.85f, 0.18f);
            badgeRt.offsetMin = Vector2.zero;
            badgeRt.offsetMax = Vector2.zero;

            // Draggable top title strip
            var stripGo = new GameObject("TitleDragStrip", typeof(RectTransform), typeof(Image));
            stripGo.transform.SetParent(previewRoot.transform, false);
            DragStripRect = stripGo.GetComponent<RectTransform>();
            DragStripRect.anchorMin = new Vector2(0.12f, 1f);
            DragStripRect.anchorMax = new Vector2(0.88f, 1f);
            DragStripRect.pivot = new Vector2(0.5f, 1f);
            DragStripRect.sizeDelta = new Vector2(0f, 24f);
            DragStripRect.anchoredPosition = Vector2.zero;
            Image stripBg = stripGo.GetComponent<Image>();
            stripBg.color = new Color(0.05f, 0.09f, 0.18f, 0.82f);
            stripBg.raycastTarget = true;
            var dragH = stripGo.AddComponent<WindowPointerHandler>();
            dragH.Init(this, isResize: false, movePanel: true);

            TMP_Text stripTxt = CreateUiText(stripGo.transform, "StripLabel", "Endoscope [Tab]", 12f,
                new Color(0.133f, 0.827f, 0.933f, 1f), TextAlignmentOptions.Center);
            StretchRect(stripTxt.GetComponent<RectTransform>(), 2f);

            // Bottom-right square resize handle
            var resizeGo = new GameObject("ResizeHandle", typeof(RectTransform), typeof(Image));
            resizeGo.transform.SetParent(previewRoot.transform, false);
            ResizeHandleRect = resizeGo.GetComponent<RectTransform>();
            ResizeHandleRect.anchorMin = new Vector2(1f, 0f);
            ResizeHandleRect.anchorMax = new Vector2(1f, 0f);
            ResizeHandleRect.pivot = new Vector2(1f, 0f);
            ResizeHandleRect.sizeDelta = new Vector2(22f, 22f);
            ResizeHandleRect.anchoredPosition = Vector2.zero;
            Image resizeBg = resizeGo.GetComponent<Image>();
            resizeBg.color = new Color(0.133f, 0.827f, 0.933f, 0.85f);
            resizeBg.raycastTarget = true;
            var resH = resizeGo.AddComponent<WindowPointerHandler>();
            resH.Init(this, isResize: true, movePanel: true);

            RestoreOrDefaultWindowRect();

            // Small non-intrusive bottom-right status badge shown when no ScopeController is in scene.
            noScopeBadge = new GameObject("NoScopeBadge", typeof(RectTransform), typeof(Image));
            noScopeBadge.transform.SetParent(canvasGo.transform, false);
            RectTransform nsRt = noScopeBadge.GetComponent<RectTransform>();
            nsRt.anchorMin = new Vector2(1f, 0f);
            nsRt.anchorMax = new Vector2(1f, 0f);
            nsRt.pivot = new Vector2(1f, 0f);
            nsRt.sizeDelta = new Vector2(360f, 52f);
            nsRt.anchoredPosition = new Vector2(-panelMargin.x, panelMargin.y);
            Image nsBg = noScopeBadge.GetComponent<Image>();
            nsBg.color = new Color(0.039f, 0.067f, 0.157f, 0.90f);
            nsBg.raycastTarget = false;

            TMP_Text nsTxt = CreateUiText(
                noScopeBadge.transform,
                "NoScopeLabel",
                NoScopeStatusText,
                22f,
                new Color(0.133f, 0.827f, 0.933f, 1f),
                TextAlignmentOptions.Center);
            StretchRect(nsTxt.GetComponent<RectTransform>(), 8f);
        }

        private void CreateFullscreenEffectOverlay(Transform canvasTransform)
        {
            fullscreenOverlayRoot = new GameObject("FullscreenSimulatedEndoscopeOverlay", typeof(RectTransform));
            fullscreenOverlayRoot.transform.SetParent(canvasTransform, false);
            StretchRect(fullscreenOverlayRoot.GetComponent<RectTransform>());

            // Centered 1080x1080 square aperture + opaque black left/right sidewings so full-screen is circular at any aspect.
            var apertureGo = new GameObject("CircularAperture", typeof(RectTransform));
            apertureGo.transform.SetParent(fullscreenOverlayRoot.transform, false);
            RectTransform apRt = apertureGo.GetComponent<RectTransform>();
            apRt.anchorMin = new Vector2(0.5f, 0.5f);
            apRt.anchorMax = new Vector2(0.5f, 0.5f);
            apRt.pivot = new Vector2(0.5f, 0.5f);
            apRt.sizeDelta = new Vector2(1080f, 1080f);
            apRt.anchoredPosition = Vector2.zero;

            var tintGo = new GameObject("FullscreenIrrigationTint", typeof(RectTransform), typeof(Image));
            tintGo.transform.SetParent(apertureGo.transform, false);
            StretchRect(tintGo.GetComponent<RectTransform>());
            fullscreenTintOverlay = tintGo.GetComponent<Image>();
            fullscreenTintOverlay.sprite = circleMaskSprite;
            fullscreenTintOverlay.raycastTarget = false;

            var fsHazeGo = new GameObject("FullscreenFluidHaze", typeof(RectTransform), typeof(Image));
            fsHazeGo.transform.SetParent(apertureGo.transform, false);
            StretchRect(fsHazeGo.GetComponent<RectTransform>());
            fullscreenHazeOverlay = fsHazeGo.GetComponent<Image>();
            fullscreenHazeOverlay.sprite = circleMaskSprite;
            fullscreenHazeOverlay.raycastTarget = false;
            fullscreenHazeOverlay.gameObject.SetActive(false);

            var vigGo = new GameObject("FullscreenVignetteMask", typeof(RectTransform), typeof(Image));
            vigGo.transform.SetParent(apertureGo.transform, false);
            StretchRect(vigGo.GetComponent<RectTransform>());
            fullscreenVignetteOverlay = vigGo.GetComponent<Image>();
            fullscreenVignetteOverlay.sprite = vignetteSprite;
            fullscreenVignetteOverlay.color = Color.white;
            fullscreenVignetteOverlay.raycastTarget = false;

            CreateBlackWing(apertureGo.transform, "LeftBlackMask", new Vector2(-2400f, -600f), new Vector2(0f, 1680f));
            CreateBlackWing(apertureGo.transform, "RightBlackMask", new Vector2(1080f, -600f), new Vector2(3480f, 1680f));

            fullscreenEffectBadge = CreateUiText(
                fullscreenOverlayRoot.transform,
                "FullscreenSimulatedBadge",
                FullscreenEffectLabelText,
                24f,
                new Color(0.133f, 0.827f, 0.933f, 1f),
                TextAlignmentOptions.Center);
            RectTransform fbRt = fullscreenEffectBadge.GetComponent<RectTransform>();
            fbRt.anchorMin = new Vector2(0.32f, 0.02f);
            fbRt.anchorMax = new Vector2(0.68f, 0.07f);
            fbRt.offsetMin = Vector2.zero;
            fbRt.offsetMax = Vector2.zero;
        }

        private static void CreateBlackWing(Transform parent, string name, Vector2 minPos, Vector2 maxPos)
        {
            var wing = new GameObject(name, typeof(RectTransform), typeof(Image));
            wing.transform.SetParent(parent, false);
            RectTransform rt = wing.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = minPos;
            rt.offsetMax = maxPos;
            Image img = wing.GetComponent<Image>();
            img.color = Color.black;
            img.raycastTarget = false;
        }

        private static void ConfigureCanvasScaler(GameObject canvasGo)
        {
            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            if (scaler == null)
            {
                scaler = canvasGo.AddComponent<CanvasScaler>();
            }
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
        }

        private static TMP_Text CreateUiText(Transform parent, string name, string text, float fontSize, Color color, TextAlignmentOptions align)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            var tmp = go.GetComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.enableAutoSizing = false;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = color;
            tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static void StretchRect(RectTransform rt, float padding = 0f)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(padding, padding);
            rt.offsetMax = new Vector2(-padding, -padding);
        }

        private void CreateProceduralOverlaySprites()
        {
            const int size = 256;

            // 1. White circular mask sprite (transparent outside r=0.495)
            circleMaskTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            Color32[] maskPixels = new Color32[size * size];

            // 2. Soft dark vignette + opaque black outside circular bezel
            vignetteTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            Color32[] vigPixels = new Color32[size * size];

            float invSize = 1f / (size - 1);
            for (int y = 0; y < size; y++)
            {
                float ny = y * invSize - 0.5f;
                for (int x = 0; x < size; x++)
                {
                    float nx = x * invSize - 0.5f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);

                    // Circular cutout alpha (smooth 2-px antialiasing at r=0.485..0.495)
                    float maskAlpha = 1f - Mathf.SmoothStep(0.485f, 0.496f, r);
                    byte maskA = (byte)Mathf.RoundToInt(maskAlpha * 255f);
                    maskPixels[y * size + x] = new Color32(255, 255, 255, maskA);

                    // Soft dark vignette from r=0.28 to bezel r=0.49, solid black beyond r=0.492
                    float vigAlpha;
                    if (r >= 0.492f)
                    {
                        vigAlpha = 1f;
                    }
                    else
                    {
                        float t = Mathf.Clamp01((r - 0.28f) / (0.492f - 0.28f));
                        vigAlpha = Mathf.SmoothStep(0f, 0.90f, t);
                    }
                    byte vigA = (byte)Mathf.RoundToInt(vigAlpha * 255f);
                    vigPixels[y * size + x] = new Color32(0, 0, 0, vigA);
                }
            }

            circleMaskTex.SetPixels32(maskPixels);
            circleMaskTex.Apply(false, false);
            circleMaskSprite = Sprite.Create(circleMaskTex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);

            vignetteTex.SetPixels32(vigPixels);
            vignetteTex.Apply(false, false);
            vignetteSprite = Sprite.Create(vignetteTex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        }

        private void ApplyCameraRouting()
        {
            if (endoscopeCamera == null || previewTexture == null)
            {
                return;
            }

            if (tip == null)
            {
                if (mainCamera != null)
                {
                    mainCamera.targetTexture = null;
                }
                endoscopeCamera.targetTexture = null;
                endoscopeCamera.enabled = false;
                return;
            }

            endoscopeCamera.enabled = true;
            if (endoUac != null)
            {
                endoUac.renderPostProcessing = isEndoscopeMain;
            }
            if (isEndoscopeMain)
            {
                endoscopeCamera.targetTexture = null;
                if (mainCamera != null)
                {
                    mainCamera.targetTexture = previewTexture;
                }
            }
            else
            {
                if (mainCamera != null)
                {
                    mainCamera.targetTexture = null;
                }
                endoscopeCamera.targetTexture = previewTexture;
            }

            if (previewImage != null)
            {
                previewImage.texture = previewTexture;
            }
        }

        private void RefreshEffectsAndVisibilityUi()
        {
            bool hasScope = tip != null;
            int hazeQ = Mathf.RoundToInt(Mathf.Clamp01(hazeAlpha) * 200f);
            bool changed = !effectsUiInitialized
                || hasScope != cachedHasScope
                || effectsEnabled != cachedEffectsEnabled
                || isEndoscopeMain != cachedIsEndoscopeMain
                || !Mathf.Approximately(irrigationTintStrength, cachedTintStrength)
                || hazeQ != cachedHazeAlphaQ
                || hazeColor != cachedHazeColor;
            if (!changed) return;

            effectsUiInitialized = true;
            cachedHasScope = hasScope;
            cachedEffectsEnabled = effectsEnabled;
            cachedIsEndoscopeMain = isEndoscopeMain;
            cachedTintStrength = irrigationTintStrength;
            cachedHazeAlphaQ = hazeQ;
            cachedHazeColor = hazeColor;

            if (previewRoot != null)
            {
                previewRoot.SetActive(hasScope);
            }

            if (noScopeBadge != null)
            {
                noScopeBadge.SetActive(!hasScope);
            }

            bool applyPipEffects = hasScope && effectsEnabled && !isEndoscopeMain;
            if (previewMaskComponent != null)
            {
                previewMaskComponent.enabled = applyPipEffects;
            }
            if (previewMaskImage != null)
            {
                previewMaskImage.enabled = applyPipEffects;
            }
            if (previewTintOverlay != null)
            {
                previewTintOverlay.gameObject.SetActive(applyPipEffects && irrigationTintStrength > 0.001f);
                Color c = irrigationTintColor;
                c.a = Mathf.Clamp(irrigationTintStrength, 0f, 0.3f);
                previewTintOverlay.color = c;
            }
            if (previewVignetteOverlay != null)
            {
                previewVignetteOverlay.gameObject.SetActive(applyPipEffects);
            }
            if (previewEffectBadge != null)
            {
                previewEffectBadge.gameObject.SetActive(applyPipEffects);
            }

            bool applyFullscreenEffects = hasScope && effectsEnabled && isEndoscopeMain;
            if (fullscreenOverlayRoot != null)
            {
                fullscreenOverlayRoot.SetActive(applyFullscreenEffects);
            }
            if (fullscreenTintOverlay != null)
            {
                Color c = irrigationTintColor;
                c.a = Mathf.Clamp(irrigationTintStrength, 0f, 0.3f);
                fullscreenTintOverlay.color = c;
                fullscreenTintOverlay.gameObject.SetActive(applyFullscreenEffects && irrigationTintStrength > 0.001f);
            }

            Color hc = hazeColor;
            hc.a = Mathf.Clamp01(hazeAlpha);
            if (previewHazeOverlay != null)
            {
                previewHazeOverlay.color = hc;
                previewHazeOverlay.gameObject.SetActive(hasScope && !isEndoscopeMain && hc.a > 0.002f);
            }
            if (fullscreenHazeOverlay != null)
            {
                fullscreenHazeOverlay.color = hc;
                fullscreenHazeOverlay.gameObject.SetActive(hasScope && isEndoscopeMain && hc.a > 0.002f);
            }
        }

        public void SetHazeOverlay(float alpha, Color tint)
        {
            hazeAlpha = Mathf.Clamp01(alpha);
            hazeColor = tint;
            RefreshEffectsAndVisibilityUi();
        }

        private float GetCanvasScaleFactor()
        {
            if (uiCanvas != null && uiCanvas.scaleFactor > 0.01f) return uiCanvas.scaleFactor;
            float w = Mathf.Max(1f, Screen.width);
            float h = Mathf.Max(1f, Screen.height);
            return Mathf.Pow(w / 1920f, 0.5f) * Mathf.Pow(h / 1080f, 0.5f);
        }

        private void GetCanvasDimensions(out float canvasW, out float canvasH, out float minSize, out float maxSize)
        {
            float sf = Mathf.Max(0.25f, GetCanvasScaleFactor());
            canvasW = Screen.width / sf;
            canvasH = Screen.height / sf;
            minSize = Mathf.Min(MinWindowPx / sf, canvasH * 0.59f);
            maxSize = Mathf.Max(minSize, (MaxWindowHeightRatio * Screen.height) / sf);
            maxSize = Mathf.Min(maxSize, canvasW);
        }

        public void RestoreOrDefaultWindowRect()
        {
            GetCanvasDimensions(out float cw, out _, out _, out _);
            float defSize = Mathf.Max(panelSize.x, panelSize.y);
            if (defSize <= 1f) defSize = 320f;
            float defX = cw - panelMargin.x - defSize;
            float defY = panelMargin.y;

            if (PlayerPrefs.HasKey(PrefWinSize))
            {
                float x = PlayerPrefs.GetFloat(PrefWinX, defX);
                float y = PlayerPrefs.GetFloat(PrefWinY, defY);
                float sz = PlayerPrefs.GetFloat(PrefWinSize, defSize);
                SetWindowRect(x, y, sz, resizeRt: true, savePrefs: false);
            }
            else
            {
                SetWindowRect(defX, defY, defSize, resizeRt: true, savePrefs: false);
            }
        }

        public void ResetWindow()
        {
            PlayerPrefs.DeleteKey(PrefWinX);
            PlayerPrefs.DeleteKey(PrefWinY);
            PlayerPrefs.DeleteKey(PrefWinSize);
            PlayerPrefs.Save();
            GetCanvasDimensions(out float cw, out _, out _, out _);
            float defSize = Mathf.Max(panelSize.x, panelSize.y);
            if (defSize <= 1f) defSize = 320f;
            SetWindowRect(cw - panelMargin.x - defSize, panelMargin.y, defSize, resizeRt: true, savePrefs: false);
        }

        public void SetWindowRect(float x, float y, float size, bool resizeRt = true, bool savePrefs = true)
        {
            if (previewRect == null) return;
            GetCanvasDimensions(out float cw, out float ch, out float minS, out float maxS);
            float clampedSize = Mathf.Clamp(size, minS, maxS);
            float clampedX = Mathf.Clamp(x, 0f, Mathf.Max(0f, cw - clampedSize));
            float clampedY = Mathf.Clamp(y, 0f, Mathf.Max(0f, ch - clampedSize));

            previewRect.anchoredPosition = new Vector2(clampedX, clampedY);
            previewRect.sizeDelta = new Vector2(clampedSize, clampedSize);

            if (resizeRt)
            {
                ResizeRenderTextureToMatch(clampedSize);
            }
            if (savePrefs)
            {
                PlayerPrefs.SetFloat(PrefWinX, clampedX);
                PlayerPrefs.SetFloat(PrefWinY, clampedY);
                PlayerPrefs.SetFloat(PrefWinSize, clampedSize);
                PlayerPrefs.Save();
            }
        }

        public void BeginWindowDrag(bool resizing)
        {
            IsPointerBusyOnWindow = true;
        }

        public void DragWindowMove(Vector2 screenDelta)
        {
            if (previewRect == null) return;
            float sf = Mathf.Max(0.25f, GetCanvasScaleFactor());
            Vector2 deltaCanvas = screenDelta / sf;
            Vector2 pos = previewRect.anchoredPosition + deltaCanvas;
            SetWindowRect(pos.x, pos.y, previewRect.sizeDelta.x, resizeRt: false, savePrefs: false);
        }

        public void DragWindowResize(Vector2 screenDelta)
        {
            if (previewRect == null) return;
            float sf = Mathf.Max(0.25f, GetCanvasScaleFactor());
            Vector2 deltaCanvas = screenDelta / sf;
            float d = Mathf.Abs(deltaCanvas.x) >= Mathf.Abs(deltaCanvas.y) ? deltaCanvas.x : -deltaCanvas.y;

            GetCanvasDimensions(out float cw, out float ch, out float minS, out float maxS);
            float curX = previewRect.anchoredPosition.x;
            float curY = previewRect.anchoredPosition.y;
            float curSize = previewRect.sizeDelta.x;
            float curTop = curY + curSize;

            float maxByEdges = Mathf.Min(maxS, cw - curX, curTop);
            float newSize = Mathf.Clamp(curSize + d, minS, Mathf.Max(minS, maxByEdges));
            float newY = Mathf.Clamp(curTop - newSize, 0f, Mathf.Max(0f, ch - newSize));

            previewRect.anchoredPosition = new Vector2(curX, newY);
            previewRect.sizeDelta = new Vector2(newSize, newSize);
        }

        public void EndWindowDrag(bool wasResize)
        {
            IsPointerBusyOnWindow = false;
            if (previewRect != null)
            {
                SetWindowRect(
                    previewRect.anchoredPosition.x,
                    previewRect.anchoredPosition.y,
                    previewRect.sizeDelta.x,
                    resizeRt: wasResize,
                    savePrefs: true);
            }
        }

        private void ResizeRenderTextureToMatch(float canvasSize)
        {
            float sf = Mathf.Max(0.25f, GetCanvasScaleFactor());
            int targetPx = Mathf.Clamp(Mathf.RoundToInt(canvasSize * sf), 256, 1024);
            if (previewTexture != null && previewTexture.width == targetPx && previewTexture.height == targetPx)
            {
                return;
            }

            if (previewTexture != null)
            {
                if (endoscopeCamera != null && endoscopeCamera.targetTexture == previewTexture) endoscopeCamera.targetTexture = null;
                if (mainCamera != null && mainCamera.targetTexture == previewTexture) mainCamera.targetTexture = null;
                previewTexture.Release();
                Destroy(previewTexture);
                previewTexture = null;
            }

            renderTextureSize = targetPx;
            CreateRenderTexture();
            ApplyCameraRouting();
        }

        private sealed class WindowPointerHandler : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IBeginDragHandler, IDragHandler, IEndDragHandler
        {
            private EndoscopeCameraRig owner;
            private bool isResize;
            private bool active;

            public void Init(EndoscopeCameraRig rig, bool isResize, bool movePanel)
            {
                owner = rig;
                this.isResize = isResize;
                active = movePanel;
            }

            public void OnPointerDown(PointerEventData eventData)
            {
                if (!active || owner == null) return;
                owner.BeginWindowDrag(isResize);
            }

            public void OnPointerUp(PointerEventData eventData)
            {
                IsPointerBusyOnWindow = false;
            }

            public void OnBeginDrag(PointerEventData eventData)
            {
                if (!active || owner == null) return;
                owner.BeginWindowDrag(isResize);
            }

            public void OnDrag(PointerEventData eventData)
            {
                if (!active || owner == null) return;
                if (isResize) owner.DragWindowResize(eventData.delta);
                else owner.DragWindowMove(eventData.delta);
            }

            public void OnEndDrag(PointerEventData eventData)
            {
                if (!active || owner == null) return;
                owner.EndWindowDrag(isResize);
            }
        }
    }
}
