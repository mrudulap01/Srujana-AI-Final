using System;
using System.Collections.Generic;
using SurgiTwin.CameraControl;
using SurgiTwin.Integration;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Events;
using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.UI;
using SurgiTwin.Visualization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace SurgiTwin.Surgical
{
    /// <summary>
    /// L1 Hamburger Drawer + Accordion Controller + 2.5s Fading Toast System.
    /// Closed by default: leaves only 3D view, Endoscope window, 44px Hamburger button,
    /// faint bottom disclaimer, and temporary toasts.
    /// Open state slides in a resizable left drawer (0.15s) with one open accordion at a time,
    /// plus Dark/Light theme switching in Light & View.
    /// Never steals keyboard focus (Navigation = None) and guards left-mouse against laser firing.
    /// </summary>
    public class SimulationControlPanel : MonoBehaviour
    {
        public enum AccordionSection
        {
            None = -1,
            Instruments = 0,
            LightAndView = 1,
            Structures = 2,
            Session = 3
        }

        [Header("Scene Wiring")]
        [SerializeField] private PackageScopeAnatomy scopeAnatomy;
        [SerializeField] private GameObject panelRoot;
        [SerializeField] private Button toggleButton;
        [SerializeField] private TMP_Text toggleButtonText;
        [SerializeField] private RectTransform contentRoot;
        [SerializeField] private bool startExpanded = false;

        [Header("L1 Drawer & Overlay Elements")]
        [SerializeField] private RectTransform drawerRect;
        [SerializeField] private CanvasGroup drawerCanvasGroup;
        [SerializeField] private RectTransform bar1Rect;
        [SerializeField] private RectTransform bar2Rect;
        [SerializeField] private RectTransform bar3Rect;
        [SerializeField] private CanvasGroup toastGroup;
        [SerializeField] private TMP_Text toastText;
        [SerializeField] private TMP_Text headerStatusText;
        [SerializeField] private TMP_Text headerSyntheticText;
        [SerializeField] private TMP_Text headerPlaceholderText;
        [SerializeField] private Button sessionEndButton;
        [SerializeField] private Button sessionBackButton;
        [SerializeField] private TMP_Text sessionReportOutputText;
        [SerializeField] private RectTransform structuresListHost;

        public const float DrawerWidthRef = 380f;
        public const float MinDrawerWidth = 320f;
        public const float MaxDrawerWidth = 620f;
        public const float SlideDurationS = 0.15f;
        public const float ToastDurationS = 2.5f;

        private const string PrefDrawerWidth = "SurgiTwin_DrawerWidth";
        private const string PrefLightTheme = "SurgiTwin_LightTheme";

        // Dark palette
        private static readonly Color DarkDrawerBg = new Color(0.039f, 0.067f, 0.157f, 0.96f);
        private static readonly Color DarkHeaderBg = new Color(0.055f, 0.095f, 0.215f, 1f);
        private static readonly Color DarkSectionBg = new Color(0.082f, 0.130f, 0.270f, 0.96f);
        private static readonly Color DarkAccHeader = new Color(0.118f, 0.184f, 0.365f, 1f);
        private static readonly Color DarkAccActive = new Color(0.122f, 0.435f, 0.922f, 1f);
        private static readonly Color DarkSlate = new Color(0.160f, 0.220f, 0.400f, 1f);
        private static readonly Color DarkTrack = new Color(0.18f, 0.24f, 0.38f, 1f);
        private static readonly Color DarkToastBg = new Color(0.05f, 0.09f, 0.19f, 0.90f);
        private static readonly Color DarkCanvasBg = new Color(0.078f, 0.094f, 0.129f, 1f);
        private static readonly Color DarkSubHeading = new Color(0.133f, 0.827f, 0.933f, 1f);

        // Light palette
        private static readonly Color LightDrawerBg = new Color(0.945f, 0.960f, 0.985f, 0.97f);
        private static readonly Color LightHeaderBg = new Color(0.875f, 0.905f, 0.950f, 1f);
        private static readonly Color LightSectionBg = new Color(0.980f, 0.988f, 1.000f, 0.98f);
        private static readonly Color LightAccHeader = new Color(0.835f, 0.875f, 0.940f, 1f);
        private static readonly Color LightAccActive = new Color(0.122f, 0.435f, 0.922f, 1f);
        private static readonly Color LightSlate = new Color(0.790f, 0.835f, 0.910f, 1f);
        private static readonly Color LightTrack = new Color(0.76f, 0.81f, 0.89f, 1f);
        private static readonly Color LightToastBg = new Color(0.96f, 0.97f, 0.99f, 0.95f);
        private static readonly Color LightCanvasBg = new Color(0.865f, 0.890f, 0.930f, 1f);
        private static readonly Color LightSubHeading = new Color(0.055f, 0.360f, 0.720f, 1f);
        private static readonly Color LightTextPrimary = new Color(0.08f, 0.12f, 0.22f, 1f);

        private static readonly Color ColorAlertBg = new Color(0.320f, 0.140f, 0.060f, 0.96f);
        private static readonly Color ColorBlue = new Color(0.122f, 0.435f, 0.922f, 1f);
        private static readonly Color ColorCyan = new Color(0.133f, 0.827f, 0.933f, 1f);
        private static readonly Color ColorGreen = new Color(0.090f, 0.560f, 0.320f, 1f);
        private static readonly Color ColorRed = new Color(0.760f, 0.180f, 0.180f, 1f);
        private static readonly Color ColorAmber = new Color(0.980f, 0.750f, 0.220f, 1f);

        private Color CurSlate => isLightTheme ? LightSlate : DarkSlate;
        private Color CurAccHeader => isLightTheme ? LightAccHeader : DarkAccHeader;
        private Color CurTextPrimary => isLightTheme ? LightTextPrimary : Color.white;
        private Color CurSubHeading => isLightTheme ? LightSubHeading : DarkSubHeading;

        public static bool IsPointerBusyOnPanel { get; private set; }

        private bool isExpanded;
        private float slideT;
        private float currentDrawerWidth = DrawerWidthRef;
        private bool isLightTheme;
        private bool builtUi;
        private bool suppressSliderCallbacks;
        private bool mouseStartedOverUi;
        private bool pausedLaserInput;
        private float nextRefreshTime;
        private float toastTimer;
        private AccordionSection openAccordion = AccordionSection.Instruments;

        private LaserMachine boundLaser;
        private int lastProfileCount = -1;
        private int lastProfileIndex = -1;
        private int lastFibreCount = -1;

        // Cached state for automatic fading toasts even when drawer is closed
        private bool initializedToastState;
        private bool prevLaserReady;
        private bool prevBasketActive;
        private bool prevGwMode;
        private bool prevSheathPlaced;
        private bool prevStentPlaced;
        private bool prevPumpOn;
        private float prevPumpPressure = -1f;
        private bool prevPressWarn;
        private bool prevTempWarn;
        private bool prevOversizeLock;
        private string prevLaserBlock = "";
        private string prevBasketMsg = "";

        // Guidewire hold button state
        private int gwHoldDir;

        // Active structure list controller
        private StructureListPanel activeStructureList;

        // Exposed kidney opacity (also used by L5 realism material)
        private float kidneyOpacity = 0.40f;
        public float KidneyOpacity => kidneyOpacity;
        public float DrawerWidth => currentDrawerWidth;
        public bool IsLightTheme => isLightTheme;
        public bool IsDrawerOpen => isExpanded;
        public AccordionSection CurrentAccordion => openAccordion;

        // Accordion containers & headers
        private readonly Dictionary<AccordionSection, (Image headerImg, RectTransform body, TMP_Text arrow, TMP_Text title)> accordions =
            new Dictionary<AccordionSection, (Image, RectTransform, TMP_Text, TMP_Text)>();

        // Theme-tracked UI widgets
        private readonly List<Image> sectionBoxImages = new List<Image>();
        private readonly List<Image> sliderTrackImages = new List<Image>();
        private readonly List<Image> sliderHandleImages = new List<Image>();
        private readonly List<TMP_Text> primaryLabels = new List<TMP_Text>();
        private readonly List<TMP_Text> subHeadingLabels = new List<TMP_Text>();
        private readonly List<(Button btn, Image img, TMP_Text lbl)> allButtons = new List<(Button, Image, TMP_Text)>();
        private Image resizeGripImg;
        private Image resizeHitImg;

        // Alert inside drawer
        private RectTransform alertBox;
        private TMP_Text alertText;
        private Button alertUnblockBtn;
        private TMP_Text alertUnblockLabel;

        // Controls inside Instruments
        private TMP_Text scopeStatusText;
        private Image trunkBtnImg, upperBtnImg, midBtnImg, lowBtnImg;
        private Button readyButton;
        private Image readyButtonImage;
        private TMP_Text readyButtonText;
        private Transform profileButtonsRow;
        private readonly List<(Button btn, Image img, TMP_Text lbl, int index)> profileButtons = new List<(Button, Image, TMP_Text, int)>();
        private TMP_Text energyLabel, frequencyLabel, durationLabel;
        private Slider energySlider, frequencySlider, durationSlider;
        private Transform fibreButtonsRow;
        private readonly List<(Button btn, Image img, TMP_Text lbl, float diameterUm)> fibreButtons = new List<(Button, Image, TMP_Text, float)>();
        private TMP_Text laserTelemetryText;
        private Image channelSwapBtnImg;
        private TMP_Text channelSwapBtnLabel;
        private Button releaseHeldBtn;
        private TMP_Text basketTelemetryText;
        private TMP_Text stoneTelemetryText;
        private Image gwBtnImage, sheathBtnImage, stentBtnImage, pumpBtnImage;
        private TMP_Text accessoriesTelemetryText;

        // Controls inside Light & View
        private Image lightToggleImg, fxToggleImg, themeToggleImg;
        private TMP_Text lightToggleLabel, brightnessLabel, fxToggleLabel, opacityLabel, themeToggleLabel;
        private Slider brightnessSlider, opacitySlider;

        private Sprite whiteSprite;
        private ScopeController cachedScope;
        private EndoscopeCameraRig cachedRig;
        private OrbitCameraController cachedOrbit;
        private float nextCacheResolveTime;
        private float nextToastPollTime;

        public event Action<float> KidneyOpacityChanged;

        public void ConfigureReferences(
            PackageScopeAnatomy anatomy,
            GameObject panelGo,
            Button toggleBtn,
            TMP_Text toggleBtnText,
            RectTransform scrollContent)
        {
            scopeAnatomy = anatomy;
            panelRoot = panelGo;
            drawerRect = panelGo != null ? panelGo.GetComponent<RectTransform>() : null;
            drawerCanvasGroup = panelGo != null ? panelGo.GetComponent<CanvasGroup>() : null;
            toggleButton = toggleBtn;
            toggleButtonText = toggleBtnText;
            contentRoot = scrollContent;
        }

        public void ConfigureDrawerExtras(
            RectTransform b1, RectTransform b2, RectTransform b3,
            CanvasGroup toastCg, TMP_Text toastTmp,
            TMP_Text hdrStatus, TMP_Text hdrSynth, TMP_Text hdrPlaceholder)
        {
            bar1Rect = b1;
            bar2Rect = b2;
            bar3Rect = b3;
            toastGroup = toastCg;
            toastText = toastTmp;
            headerStatusText = hdrStatus;
            headerSyntheticText = hdrSynth;
            headerPlaceholderText = hdrPlaceholder;
        }

        public Button SessionEndButton => sessionEndButton;
        public Button SessionBackButton => sessionBackButton;
        public TMP_Text HeaderStatusText => headerStatusText;
        public TMP_Text HeaderSyntheticText => headerSyntheticText;
        public TMP_Text HeaderPlaceholderText => headerPlaceholderText;
        public TMP_Text SessionReportOutputText => sessionReportOutputText;
        public RectTransform StructuresListHost => structuresListHost;

        private void Awake()
        {
            IsPointerBusyOnPanel = false;
            if (scopeAnatomy == null) scopeAnatomy = FindFirstObjectByType<PackageScopeAnatomy>();
            currentDrawerWidth = PlayerPrefs.HasKey(PrefDrawerWidth)
                ? PlayerPrefs.GetFloat(PrefDrawerWidth, DrawerWidthRef)
                : DrawerWidthRef;
            isLightTheme = PlayerPrefs.GetInt(PrefLightTheme, 0) == 1;

            EnsureWhiteSprite();
            EnsureUiBuilt();
            EnsureDrawerResizeHandle();
            SetDrawerWidth(currentDrawerWidth, savePrefs: false);
            BindSceneIntegrations();
            ApplyTheme(isLightTheme);

            // Force closed by default (L1 spec)
            isExpanded = startExpanded;
            slideT = isExpanded ? 1f : 0f;
            ApplyDrawerSlide(immediate: true);
            UpdateHamburgerIcon();

            if (toastGroup != null)
            {
                toastGroup.alpha = 0f;
                toastGroup.gameObject.SetActive(false);
            }
        }

        private void BindSceneIntegrations()
        {
            SessionHud sh = FindFirstObjectByType<SessionHud>();
            if (sh != null)
            {
                sh.BindUiTargets(headerStatusText, null, sessionReportOutputText, sessionEndButton, sessionBackButton);
            }

            if (structuresListHost != null)
            {
                StructureListPanel existing = FindFirstObjectByType<StructureListPanel>(FindObjectsInactive.Include);
                StructureRegistry reg = (existing != null && existing.Registry != null)
                    ? existing.Registry
                    : FindFirstObjectByType<StructureRegistry>(FindObjectsInactive.Include);
                StructureSelector sel = (existing != null && existing.Selector != null)
                    ? existing.Selector
                    : FindFirstObjectByType<StructureSelector>(FindObjectsInactive.Include);

                // Ensure StructureListPanel runs on an ALWAYS-ACTIVE object inside the drawer (legacy StructurePanel is inactive!)
                if (existing != null && existing.gameObject.activeInHierarchy)
                {
                    activeStructureList = existing;
                }
                else
                {
                    activeStructureList = structuresListHost.GetComponent<StructureListPanel>();
                    if (activeStructureList == null)
                    {
                        activeStructureList = structuresListHost.gameObject.AddComponent<StructureListPanel>();
                    }
                }
                activeStructureList.Configure(reg, sel, structuresListHost, isLightTheme);
            }

            SyntheticDataBanner sdb = FindFirstObjectByType<SyntheticDataBanner>(FindObjectsInactive.Include);
            if (sdb != null && headerSyntheticText != null)
            {
                sdb.BindBannerText(headerSyntheticText);
            }
        }

        private void OnDisable()
        {
            IsPointerBusyOnPanel = false;
        }

        private void OnDestroy()
        {
            IsPointerBusyOnPanel = false;
            if (pausedLaserInput && boundLaser != null)
            {
                boundLaser.inputEnabled = true;
                pausedLaserInput = false;
            }
        }

        private void Update()
        {
            EventSystem es = EventSystem.current;
            if (es != null && es.sendNavigationEvents) es.sendNavigationEvents = false;

            Keyboard kb = Keyboard.current;
            if (kb != null && kb[Key.P].wasPressedThisFrame)
            {
                SetExpanded(!isExpanded);
            }

            HandlePointerVsLaserFireGuard();
            HandleGuidewireHoldStep();
            AnimateDrawerSlide();
            AnimateToast();
            if (Time.unscaledTime >= nextToastPollTime)
            {
                nextToastPollTime = Time.unscaledTime + 0.10f;
                PollSimulationStateForToasts();
            }

            if (isExpanded && Time.unscaledTime >= nextRefreshTime)
            {
                nextRefreshTime = Time.unscaledTime + 0.12f;
                RefreshUi();
            }
        }

        public void ToggleExpanded()
        {
            SetExpanded(!isExpanded);
            ClearUiSelection();
        }

        public void SetExpanded(bool expanded)
        {
            if (isExpanded == expanded) return;
            isExpanded = expanded;
            if (isExpanded && panelRoot != null && !panelRoot.activeSelf)
            {
                panelRoot.SetActive(true);
            }
            UpdateHamburgerIcon();
            if (isExpanded)
            {
                nextRefreshTime = 0f;
                if (openAccordion == AccordionSection.Structures) activeStructureList?.RebuildRowsPublic();
                RefreshUi();
            }
        }

        public void SetLightTheme(bool light)
        {
            isLightTheme = light;
            PlayerPrefs.SetInt(PrefLightTheme, isLightTheme ? 1 : 0);
            PlayerPrefs.Save();
            ApplyTheme(isLightTheme);
            RefreshUi();
        }

        public void ToggleTheme()
        {
            SetLightTheme(!isLightTheme);
            ShowToast(isLightTheme ? "Light Mode ON" : "Dark Mode ON");
            ClearUiSelection();
        }

        public void SetDrawerWidth(float widthPx, bool savePrefs = true)
        {
            float scale = 1f;
            Canvas c = drawerRect != null ? drawerRect.GetComponentInParent<Canvas>() : null;
            if (c != null && c.scaleFactor > 0.01f) scale = c.scaleFactor;
            float screenCap = Screen.width > 0 ? (Screen.width / scale) * 0.45f : MaxDrawerWidth;
            float maxW = Mathf.Clamp(screenCap, MinDrawerWidth + 20f, MaxDrawerWidth);
            currentDrawerWidth = Mathf.Clamp(widthPx, MinDrawerWidth, maxW);

            if (drawerRect != null)
            {
                drawerRect.sizeDelta = new Vector2(currentDrawerWidth, 0f);
                ApplyDrawerSlide(immediate: true);
                if (contentRoot != null) LayoutRebuilder.ForceRebuildLayoutImmediate(contentRoot);
            }

            if (savePrefs)
            {
                PlayerPrefs.SetFloat(PrefDrawerWidth, currentDrawerWidth);
                PlayerPrefs.Save();
            }
        }

        public void ResetDrawerWidth()
        {
            SetDrawerWidth(DrawerWidthRef, savePrefs: true);
        }

        private void ApplyTheme(bool light)
        {
            Camera mainCam = Camera.main;
            if (mainCam != null && !(ResolveRig()?.IsEndoscopeMain ?? false))
            {
                mainCam.backgroundColor = light ? LightCanvasBg : DarkCanvasBg;
            }

            if (drawerRect != null)
            {
                var bg = drawerRect.GetComponent<Image>();
                if (bg != null) bg.color = light ? LightDrawerBg : DarkDrawerBg;

                Transform hdr = drawerRect.Find("DrawerHeader");
                if (hdr != null)
                {
                    var hBg = hdr.GetComponent<Image>();
                    if (hBg != null) hBg.color = light ? LightHeaderBg : DarkHeaderBg;

                    Transform dt = hdr.Find("DrawerTitle");
                    if (dt != null && dt.TryGetComponent<TMP_Text>(out var dTmp))
                    {
                        dTmp.color = CurTextPrimary;
                    }
                }
            }

            if (headerStatusText != null) headerStatusText.color = light ? LightSubHeading : DarkSubHeading;
            if (headerPlaceholderText != null) headerPlaceholderText.color = light ? new Color(0.20f, 0.28f, 0.42f, 1f) : new Color(0.65f, 0.92f, 1f, 1f);
            if (headerSyntheticText != null) headerSyntheticText.color = light ? new Color(0.65f, 0.32f, 0.02f, 1f) : new Color(1f, 0.80f, 0.28f, 1f);

            if (toastGroup != null)
            {
                if (toastGroup.TryGetComponent<Image>(out var tBg)) tBg.color = light ? LightToastBg : DarkToastBg;
                if (toastText != null) toastText.color = light ? LightSubHeading : DarkSubHeading;
            }

            if (toggleButton != null)
            {
                ColorBlock cb = toggleButton.colors;
                cb.normalColor = light ? new Color(0.84f, 0.88f, 0.94f, 0.95f) : new Color(0.086f, 0.141f, 0.290f, 0.92f);
                cb.selectedColor = cb.normalColor;
                toggleButton.colors = cb;
            }
            Color barCol = light ? LightTextPrimary : Color.white;
            if (bar1Rect != null && bar1Rect.TryGetComponent<Image>(out var b1i)) b1i.color = barCol;
            if (bar2Rect != null && bar2Rect.TryGetComponent<Image>(out var b2i)) b2i.color = barCol;
            if (bar3Rect != null && bar3Rect.TryGetComponent<Image>(out var b3i)) b3i.color = barCol;

            if (resizeGripImg != null)
            {
                resizeGripImg.color = light ? new Color(0.28f, 0.36f, 0.50f, 0.55f) : new Color(0.55f, 0.72f, 0.95f, 0.45f);
            }

            Canvas c = drawerRect != null ? drawerRect.GetComponentInParent<Canvas>() : null;
            if (c != null)
            {
                Transform fdisc = c.transform.Find("FaintResearchDisclaimer");
                if (fdisc != null && fdisc.TryGetComponent<TMP_Text>(out var fTmp))
                {
                    fTmp.color = light ? new Color(0.08f, 0.12f, 0.22f, 0.62f) : new Color(1f, 1f, 1f, 0.45f);
                }
            }

            for (int i = 0; i < sectionBoxImages.Count; i++)
            {
                if (sectionBoxImages[i] != null && sectionBoxImages[i].gameObject.name != "AlertBox")
                {
                    sectionBoxImages[i].color = light ? LightSectionBg : DarkSectionBg;
                }
            }
            for (int i = 0; i < sliderTrackImages.Count; i++)
            {
                if (sliderTrackImages[i] != null) sliderTrackImages[i].color = light ? LightTrack : DarkTrack;
            }
            for (int i = 0; i < sliderHandleImages.Count; i++)
            {
                if (sliderHandleImages[i] != null) sliderHandleImages[i].color = light ? ColorBlue : Color.white;
            }
            for (int i = 0; i < primaryLabels.Count; i++)
            {
                if (primaryLabels[i] != null) primaryLabels[i].color = CurTextPrimary;
            }
            for (int i = 0; i < subHeadingLabels.Count; i++)
            {
                if (subHeadingLabels[i] != null) subHeadingLabels[i].color = CurSubHeading;
            }
            foreach (var kv in accordions)
            {
                bool isOpen = kv.Key == openAccordion;
                if (kv.Value.headerImg != null) kv.Value.headerImg.color = isOpen ? ColorBlue : CurAccHeader;
                if (kv.Value.title != null) kv.Value.title.color = isOpen ? Color.white : CurTextPrimary;
                if (kv.Value.arrow != null) kv.Value.arrow.color = isOpen ? Color.white : CurSubHeading;
            }
            for (int i = 0; i < allButtons.Count; i++)
            {
                var entry = allButtons[i];
                if (entry.img == null || entry.lbl == null) continue;
                bool isInactiveSlate = entry.img.color == DarkSlate || entry.img.color == LightSlate;
                if (isInactiveSlate) entry.img.color = CurSlate;
                UpdateButtonLabelContrast(entry.img, entry.lbl);
            }
            for (int i = 0; i < profileButtons.Count; i++)
            {
                var p = profileButtons[i];
                if (p.img != null && p.lbl != null) UpdateButtonLabelContrast(p.img, p.lbl);
            }
            for (int i = 0; i < fibreButtons.Count; i++)
            {
                var f = fibreButtons[i];
                if (f.img != null && f.lbl != null) UpdateButtonLabelContrast(f.img, f.lbl);
            }

            activeStructureList?.SetLightTheme(light);
        }

        private void UpdateButtonLabelContrast(Image bgImg, TMP_Text lbl)
        {
            if (bgImg == null || lbl == null) return;
            bool isLightCard = isLightTheme && (bgImg.color == LightSlate || bgImg.color == LightAccHeader);
            lbl.color = isLightCard ? LightTextPrimary : Color.white;
        }

        private void EnsureDrawerResizeHandle()
        {
            if (drawerRect == null) return;
            Transform existing = drawerRect.Find("DrawerResizeHandle");
            GameObject handleGo;
            if (existing != null)
            {
                handleGo = existing.gameObject;
            }
            else
            {
                handleGo = new GameObject("DrawerResizeHandle", typeof(RectTransform), typeof(Image));
                handleGo.transform.SetParent(drawerRect, false);
            }
            var hRt = handleGo.GetComponent<RectTransform>();
            hRt.anchorMin = new Vector2(1f, 0f);
            hRt.anchorMax = new Vector2(1f, 1f);
            hRt.pivot = new Vector2(1f, 0.5f);
            hRt.sizeDelta = new Vector2(12f, 0f);
            hRt.anchoredPosition = Vector2.zero;

            resizeHitImg = handleGo.GetComponent<Image>();
            resizeHitImg.color = new Color(1f, 1f, 1f, 0.01f); // invisible generous hit zone on edge
            resizeHitImg.raycastTarget = true;

            Transform gripTr = handleGo.transform.Find("GripBar");
            GameObject gripGo;
            if (gripTr != null) gripGo = gripTr.gameObject;
            else
            {
                gripGo = new GameObject("GripBar", typeof(RectTransform), typeof(Image));
                gripGo.transform.SetParent(handleGo.transform, false);
            }
            var gRt = gripGo.GetComponent<RectTransform>();
            gRt.anchorMin = new Vector2(0.5f, 0.5f);
            gRt.anchorMax = new Vector2(0.5f, 0.5f);
            gRt.pivot = new Vector2(0.5f, 0.5f);
            gRt.sizeDelta = new Vector2(3f, 64f);
            gRt.anchoredPosition = Vector2.zero;
            resizeGripImg = gripGo.GetComponent<Image>();
            resizeGripImg.raycastTarget = false;

            var dragger = handleGo.GetComponent<DrawerResizeDragHandler>() ?? handleGo.AddComponent<DrawerResizeDragHandler>();
            dragger.Init(this);
            handleGo.transform.SetAsLastSibling();
        }

        public void ShowToast(string message)
        {
            if (string.IsNullOrWhiteSpace(message) || toastGroup == null || toastText == null) return;
            toastText.text = message;
            toastTimer = ToastDurationS;
            toastGroup.alpha = 1f;
            toastGroup.gameObject.SetActive(true);
        }

        public void OpenAccordion(AccordionSection section)
        {
            openAccordion = (openAccordion == section) ? AccordionSection.None : section;
            foreach (var kv in accordions)
            {
                bool open = kv.Key == openAccordion;
                if (kv.Value.body != null) kv.Value.body.gameObject.SetActive(open);
                if (kv.Value.headerImg != null) kv.Value.headerImg.color = open ? ColorBlue : CurAccHeader;
                if (kv.Value.title != null) kv.Value.title.color = open ? Color.white : CurTextPrimary;
                if (kv.Value.arrow != null)
                {
                    kv.Value.arrow.text = open ? "v" : ">";
                    kv.Value.arrow.color = open ? Color.white : CurSubHeading;
                }
            }
            if (openAccordion == AccordionSection.Structures)
            {
                activeStructureList?.RebuildRowsPublic();
            }
            if (contentRoot != null) LayoutRebuilder.ForceRebuildLayoutImmediate(contentRoot);
            ClearUiSelection();
            RefreshUi();
        }

        public void SetKidneyOpacity(float alpha)
        {
            kidneyOpacity = Mathf.Clamp(alpha, 0.10f, 1.00f);
            if (opacitySlider != null)
            {
                suppressSliderCallbacks = true;
                opacitySlider.SetValueWithoutNotify(kidneyOpacity);
                suppressSliderCallbacks = false;
            }
            if (opacityLabel != null)
            {
                opacityLabel.text = $"Kidney Opacity: {kidneyOpacity * 100f:F0}%";
            }
            ApplyKidneyOpacityToLoadedMeshes(kidneyOpacity);
            KidneyOpacityChanged?.Invoke(kidneyOpacity);
        }

        private void ApplyKidneyOpacityToLoadedMeshes(float alpha)
        {
            var pkgLoader = FindFirstObjectByType<PatientModelPackageLoader>();
            if (pkgLoader == null || pkgLoader.LoadedStructureRoots == null) return;

            foreach (var kv in pkgLoader.LoadedStructureRoots)
            {
                if (kv.Value == null) continue;
                string id = kv.Key != null ? kv.Key.ToLowerInvariant() : string.Empty;
                if (!id.Contains("kidney")) continue;

                foreach (Renderer r in kv.Value.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    foreach (Material mat in r.materials)
                    {
                        if (mat == null) continue;
                        if (mat.HasProperty("_BaseColor"))
                        {
                            Color c = mat.GetColor("_BaseColor");
                            c.a = alpha;
                            mat.SetColor("_BaseColor", c);
                        }
                        if (mat.HasProperty("_Color"))
                        {
                            Color c = mat.color;
                            c.a = alpha;
                            mat.color = c;
                        }
                        if (mat.HasProperty("_Opacity"))
                        {
                            mat.SetFloat("_Opacity", alpha);
                        }
                    }
                }
            }
        }

        private void AnimateDrawerSlide()
        {
            float target = isExpanded ? 1f : 0f;
            if (Mathf.Approximately(slideT, target)) return;

            float step = Time.unscaledDeltaTime / Mathf.Max(0.01f, SlideDurationS);
            slideT = Mathf.MoveTowards(slideT, target, step);
            ApplyDrawerSlide(immediate: false);
        }

        private void ApplyDrawerSlide(bool immediate)
        {
            if (drawerRect == null) return;
            float w = currentDrawerWidth + 8f;
            float eased = Mathf.SmoothStep(0f, 1f, slideT);
            float x = Mathf.Lerp(-w, 0f, eased);
            Vector2 pos = drawerRect.anchoredPosition;
            drawerRect.anchoredPosition = new Vector2(x, pos.y);

            if (drawerCanvasGroup != null)
            {
                drawerCanvasGroup.interactable = isExpanded;
                drawerCanvasGroup.blocksRaycasts = slideT > 0.05f;
                drawerCanvasGroup.alpha = Mathf.Clamp01(eased + 0.05f);
            }
            if (!isExpanded && slideT <= 0.001f && panelRoot != null && panelRoot.activeSelf)
            {
                panelRoot.SetActive(false);
            }
            else if ((isExpanded || slideT > 0.001f) && panelRoot != null && !panelRoot.activeSelf)
            {
                panelRoot.SetActive(true);
            }
        }

        private void UpdateHamburgerIcon()
        {
            if (bar1Rect == null || bar2Rect == null || bar3Rect == null)
            {
                if (toggleButtonText != null) toggleButtonText.text = isExpanded ? "X" : "=";
                return;
            }

            if (isExpanded)
            {
                bar1Rect.anchoredPosition = Vector2.zero;
                bar1Rect.localRotation = Quaternion.Euler(0f, 0f, 45f);
                bar2Rect.gameObject.SetActive(false);
                bar3Rect.anchoredPosition = Vector2.zero;
                bar3Rect.localRotation = Quaternion.Euler(0f, 0f, -45f);
            }
            else
            {
                bar1Rect.anchoredPosition = new Vector2(0f, 7f);
                bar1Rect.localRotation = Quaternion.identity;
                bar2Rect.gameObject.SetActive(true);
                bar2Rect.anchoredPosition = Vector2.zero;
                bar2Rect.localRotation = Quaternion.identity;
                bar3Rect.anchoredPosition = new Vector2(0f, -7f);
                bar3Rect.localRotation = Quaternion.identity;
            }
        }

        private void AnimateToast()
        {
            if (toastTimer <= 0f || toastGroup == null) return;
            toastTimer -= Time.unscaledDeltaTime;
            if (toastTimer <= 0f)
            {
                toastTimer = 0f;
                toastGroup.alpha = 0f;
                toastGroup.gameObject.SetActive(false);
                return;
            }
            float fadeOut = toastTimer < 0.55f ? Mathf.Clamp01(toastTimer / 0.55f) : 1f;
            toastGroup.alpha = fadeOut;
        }

        private void PollSimulationStateForToasts()
        {
            ScopeController sc = ResolveScope();
            if (sc == null || !sc.gameObject.activeInHierarchy) return;

            LaserMachine laser = sc.GetComponent<LaserMachine>();
            BasketController basket = sc.GetComponent<BasketController>();
            InstrumentKit kit = sc.GetComponent<InstrumentKit>();
            FluidSimulationManager fluid = sc.GetComponent<FluidSimulationManager>();

            bool lReady = laser != null && laser.IsReady;
            bool bActive = basket != null && basket.IsBasketActive;
            bool gwMode = kit != null && kit.guidewire != null && kit.guidewire.IsModeActive;
            bool shPlaced = kit != null && kit.accessSheath != null && kit.accessSheath.IsPlaced;
            bool stPlaced = kit != null && kit.djStent != null && kit.djStent.IsPlaced;
            bool pumpOn = kit != null && kit.irrigation != null && kit.irrigation.IsPumpOn;
            float pumpP = kit != null && kit.irrigation != null ? kit.irrigation.PumpPressureCmH2O : 0f;
            bool pWarn = fluid != null && fluid.IsPressureWarningActive;
            bool tWarn = fluid != null && fluid.IsTemperatureWarningActive;
            bool ovLock = basket != null && basket.HasOversizedHeld;
            string blk = laser != null ? (laser.BlockReason ?? "") : "";
            string bMsg = basket != null ? (basket.LastStatusMessage ?? "") : "";

            if (!initializedToastState)
            {
                initializedToastState = true;
                prevLaserReady = lReady;
                prevBasketActive = bActive;
                prevGwMode = gwMode;
                prevSheathPlaced = shPlaced;
                prevStentPlaced = stPlaced;
                prevPumpOn = pumpOn;
                prevPumpPressure = pumpP;
                prevPressWarn = pWarn;
                prevTempWarn = tWarn;
                prevOversizeLock = ovLock;
                prevLaserBlock = blk;
                prevBasketMsg = bMsg;
                return;
            }

            if (lReady != prevLaserReady) { prevLaserReady = lReady; ShowToast(lReady ? "Laser: READY (simulated)" : "Laser: STANDBY"); }
            if (bActive != prevBasketActive) { prevBasketActive = bActive; ShowToast(bActive ? "Tool: Retrieval Basket" : "Tool: Laser Fibre"); }
            if (gwMode != prevGwMode) { prevGwMode = gwMode; ShowToast(gwMode ? "Guidewire Mode ACTIVE (W/S moves wire)" : "Scope Control Restored"); }
            if (shPlaced != prevSheathPlaced) { prevSheathPlaced = shPlaced; ShowToast(shPlaced ? "Access Sheath Placed" : "Access Sheath Removed"); }
            if (stPlaced != prevStentPlaced) { prevStentPlaced = stPlaced; ShowToast(stPlaced ? "DJ Stent Placed (simulated)" : "DJ Stent Removed"); }
            if (pumpOn != prevPumpOn) { prevPumpOn = pumpOn; ShowToast(pumpOn ? $"Irrigation Pump ON ({pumpP:F0} cmH2O sim)" : "Irrigation Pump OFF"); }
            else if (pumpOn && !Mathf.Approximately(pumpP, prevPumpPressure)) { prevPumpPressure = pumpP; ShowToast($"Irrigation Pressure: {pumpP:F0} cmH2O (sim)"); }
            else prevPumpPressure = pumpP;

            if (pWarn && !prevPressWarn) ShowToast("Warning: High simulated intrarenal pressure!");
            prevPressWarn = pWarn;
            if (tWarn && !prevTempWarn) ShowToast("Warning: High simulated fluid temperature rise!");
            prevTempWarn = tWarn;
            if (ovLock && !prevOversizeLock) ShowToast($"Piece > {basket.maxExtractableSizeM * 1000f:F1}mm at exit: press R to release/drop out");
            prevOversizeLock = ovLock;

            if (!string.IsNullOrEmpty(blk) && blk != prevLaserBlock) ShowToast(blk);
            prevLaserBlock = blk;

            if (!string.IsNullOrEmpty(bMsg) && bMsg != prevBasketMsg) ShowToast(bMsg);
            prevBasketMsg = bMsg;
        }

        private void HandleGuidewireHoldStep()
        {
            if (gwHoldDir == 0) return;
            var gw = ResolveScope()?.GetComponent<InstrumentKit>()?.guidewire;
            if (gw == null) return;
            gw.SetDepth(gw.Depth + gwHoldDir * gw.settings.guidewireAdvanceSpeed * Time.unscaledDeltaTime);
        }

        private void HandlePointerVsLaserFireGuard()
        {
            LaserMachine laser = ResolveLaser();
            Mouse mouse = Mouse.current;
            if (laser == null || mouse == null)
            {
                if (pausedLaserInput && laser != null)
                {
                    laser.inputEnabled = true;
                    pausedLaserInput = false;
                }
                return;
            }

            bool overUi = EndoscopeCameraRig.IsPointerBusyOnWindow ||
                          IsPointerBusyOnPanel ||
                          (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject());
            if (mouse.leftButton.wasPressedThisFrame && overUi)
            {
                mouseStartedOverUi = true;
            }

            if (mouseStartedOverUi && mouse.leftButton.isPressed)
            {
                if (laser.inputEnabled)
                {
                    laser.inputEnabled = false;
                    pausedLaserInput = true;
                }
            }
            else
            {
                mouseStartedOverUi = false;
                if (pausedLaserInput)
                {
                    laser.inputEnabled = true;
                    pausedLaserInput = false;
                }
            }
        }

        private static void ClearUiSelection()
        {
            if (EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(null);
            }
        }

        private static void DisableNavigation(Selectable s)
        {
            if (s == null) return;
            Navigation nav = s.navigation;
            nav.mode = Navigation.Mode.None;
            s.navigation = nav;
        }

        private ScopeController ResolveScope()
        {
            if (scopeAnatomy != null && scopeAnatomy.BuiltScope != null)
            {
                cachedScope = scopeAnatomy.BuiltScope;
                return cachedScope;
            }
            if (cachedScope != null) return cachedScope;
            if (Time.unscaledTime >= nextCacheResolveTime)
            {
                nextCacheResolveTime = Time.unscaledTime + 0.4f;
                cachedScope = FindFirstObjectByType<ScopeController>();
            }
            return cachedScope;
        }

        private LaserMachine ResolveLaser()
        {
            ScopeController sc = ResolveScope();
            return sc != null ? sc.GetComponent<LaserMachine>() : null;
        }

        private EndoscopeCameraRig ResolveRig()
        {
            if (cachedRig == null && Time.unscaledTime >= nextCacheResolveTime)
            {
                cachedRig = FindFirstObjectByType<EndoscopeCameraRig>();
            }
            return cachedRig;
        }

        private OrbitCameraController ResolveOrbit()
        {
            if (cachedOrbit == null && Time.unscaledTime >= nextCacheResolveTime)
            {
                cachedOrbit = FindFirstObjectByType<OrbitCameraController>();
            }
            return cachedOrbit;
        }

        private void EnsureUiBuilt()
        {
            if (toggleButton != null)
            {
                DisableNavigation(toggleButton);
                toggleButton.onClick.RemoveListener(ToggleExpanded);
                toggleButton.onClick.AddListener(ToggleExpanded);
            }

            if (builtUi || contentRoot == null) return;
            builtUi = true;

            for (int i = contentRoot.childCount - 1; i >= 0; i--)
            {
                Destroy(contentRoot.GetChild(i).gameObject);
            }
            accordions.Clear();
            sectionBoxImages.Clear();
            sliderTrackImages.Clear();
            sliderHandleImages.Clear();
            primaryLabels.Clear();
            subHeadingLabels.Clear();
            allButtons.Clear();

            // Alert banner inside drawer
            alertBox = AddSectionBox(contentRoot, "AlertBox", ColorAlertBg);
            alertText = AddTextRow(alertBox, "AlertText", "", 12f, FontStyles.Bold, ColorAmber, trackTheme: false);
            (alertUnblockBtn, _, alertUnblockLabel) = AddButton(alertBox, "UnblockBtn", "Fix Lock", ColorAmber, 26f);
            alertBox.gameObject.SetActive(false);

            // 1. Instruments Accordion
            RectTransform instBody = AddAccordionSection(AccordionSection.Instruments, "1. Instruments");
            BuildInstrumentsAccordion(instBody);

            // 2. Light & View Accordion
            RectTransform viewBody = AddAccordionSection(AccordionSection.LightAndView, "2. Light & View");
            BuildLightAndViewAccordion(viewBody);

            // 3. Structures Accordion
            RectTransform structBody = AddAccordionSection(AccordionSection.Structures, "3. Structures");
            BuildStructuresAccordion(structBody);

            // 4. Session Accordion
            RectTransform sessBody = AddAccordionSection(AccordionSection.Session, "4. Session");
            BuildSessionAccordion(sessBody);

            alertUnblockBtn.onClick.AddListener(HandleAlertAction);

            openAccordion = AccordionSection.None;
            OpenAccordion(AccordionSection.Instruments);
        }

        private void BuildInstrumentsAccordion(RectTransform parent)
        {
            // Scope & paths 0-3
            AddSubHeading(parent, "ScopeSub", "Scope & Calyx Paths (0-3)");
            scopeStatusText = AddTextRow(parent, "ScopeStatus", "Depth: --", 12f, FontStyles.Normal, CurTextPrimary);
            Transform pathRow = AddHorizontalRow(parent, "PathRow", 26f);
            (_, trunkBtnImg, _) = AddPathBtn(pathRow, "Trunk 0", -1);
            (_, upperBtnImg, _) = AddPathBtn(pathRow, "Upper 1", 0);
            (_, midBtnImg, _) = AddPathBtn(pathRow, "Med 2", 1);
            (_, lowBtnImg, _) = AddPathBtn(pathRow, "Low 3", 2);

            Transform chRow = AddHorizontalRow(parent, "SwapRow", 26f);
            (Button swapBtn, Image swapImg, TMP_Text swapLbl) = AddButton(chRow, "SwapBtn", "Tool: Laser (B)", ColorBlue, 26f);
            channelSwapBtnImg = swapImg;
            channelSwapBtnLabel = swapLbl;
            swapBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<BasketController>()?.SwapChannel(); ClearUiSelection(); RefreshUi(); });

            // Laser section
            AddSubHeading(parent, "LaserSub", "Laser (UNCALIBRATED placeholder)");
            (readyButton, readyButtonImage, readyButtonText) = AddButton(parent, "ReadyBtn", "LASER: STANDBY (L)", CurSlate, 28f);
            readyButton.onClick.AddListener(() => { var l = ResolveLaser(); if (l != null) l.SetReady(!l.IsReady); ClearUiSelection(); RefreshUi(); });

            profileButtonsRow = AddHorizontalRow(parent, "ProfileRow", 24f);
            (energyLabel, energySlider) = AddSliderRow(parent, "Energy", "Energy: 0.80 J", 0.05f, 6f, val =>
            {
                if (suppressSliderCallbacks) return;
                var l = ResolveLaser(); if (l != null) { l.SetEnergy(Mathf.Round(val * 20f) / 20f); RefreshUi(); }
            });
            (frequencyLabel, frequencySlider) = AddSliderRow(parent, "Frequency", "Freq: 10 Hz", 1f, 80f, val =>
            {
                if (suppressSliderCallbacks) return;
                var l = ResolveLaser(); if (l != null) { l.SetFrequency(Mathf.Round(val)); RefreshUi(); }
            });
            (durationLabel, durationSlider) = AddSliderRow(parent, "Duration", "Pulse: 350 us", 150f, 1200f, val =>
            {
                if (suppressSliderCallbacks) return;
                var l = ResolveLaser(); if (l != null) { l.SetPulseDurationUs(Mathf.Round(val / 10f) * 10f); RefreshUi(); }
            });
            fibreButtonsRow = AddHorizontalRow(parent, "FibreRow", 24f);
            laserTelemetryText = AddTextRow(parent, "LaserTel", "Target: none", 11.5f, FontStyles.Normal, CurTextPrimary);

            // Basket section
            AddSubHeading(parent, "BasketSub", "Basket & Stone");
            (releaseHeldBtn, _, _) = AddButton(parent, "ReleaseHeldBtn", "Release Held Pieces (R)", ColorRed, 26f);
            releaseHeldBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<BasketController>()?.ReleaseAllHeld(); ClearUiSelection(); RefreshUi(); });
            basketTelemetryText = AddTextRow(parent, "BasketTel", "Basket: stowed", 11.5f, FontStyles.Normal, CurTextPrimary);
            stoneTelemetryText = AddTextRow(parent, "StoneTel", "Stones: --", 11.5f, FontStyles.Normal, CurTextPrimary);

            // Tools: guidewire (with advance/withdraw), sheath, stent
            AddSubHeading(parent, "ToolsSub", "Guidewire, Sheath & Stent");
            Transform accRow = AddHorizontalRow(parent, "AccRow", 26f);
            (Button gwBtn, Image gwImg, _) = AddButton(accRow, "GwBtn", "Wire (K)", CurSlate, 26f);
            gwBtnImage = gwImg;
            gwBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.guidewire?.ToggleMode(); ClearUiSelection(); RefreshUi(); });
            (Button shBtn, Image shImg, _) = AddButton(accRow, "ShBtn", "Sheath (H)", CurSlate, 26f);
            sheathBtnImage = shImg;
            shBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.accessSheath?.Toggle(); ClearUiSelection(); RefreshUi(); });
            (Button stBtn, Image stImg, _) = AddButton(accRow, "StBtn", "Stent (J)", CurSlate, 26f);
            stentBtnImage = stImg;
            stBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.djStent?.Toggle(); ClearUiSelection(); RefreshUi(); });

            Transform gwMoveRow = AddHorizontalRow(parent, "GwMoveRow", 24f);
            (Button gwAdvBtn, _, _) = AddButton(gwMoveRow, "GwAdvBtn", "GW + Adv", CurSlate, 24f);
            AttachHoldListener(gwAdvBtn.gameObject, () => gwHoldDir = +1, () => gwHoldDir = 0, () =>
            {
                var gw = ResolveScope()?.GetComponent<InstrumentKit>()?.guidewire;
                if (gw != null) gw.SetDepth(gw.Depth + 0.005f);
                ClearUiSelection();
            });
            (Button gwRetBtn, _, _) = AddButton(gwMoveRow, "GwRetBtn", "GW - Withdr", CurSlate, 24f);
            AttachHoldListener(gwRetBtn.gameObject, () => gwHoldDir = -1, () => gwHoldDir = 0, () =>
            {
                var gw = ResolveScope()?.GetComponent<InstrumentKit>()?.guidewire;
                if (gw != null) gw.SetDepth(gw.Depth - 0.005f);
                ClearUiSelection();
            });

            // Irrigation section
            AddSubHeading(parent, "IrrSub", "Irrigation (simulated)");
            Transform irrRow = AddHorizontalRow(parent, "IrrRow", 26f);
            (Button pmpBtn, Image pmpImg, _) = AddButton(irrRow, "PumpBtn", "Pump (I)", CurSlate, 26f);
            pumpBtnImage = pmpImg;
            pmpBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.irrigation?.TogglePump(); ClearUiSelection(); RefreshUi(); });
            (Button dnBtn, _, _) = AddButton(irrRow, "PresDnBtn", "- Pres [", CurSlate, 26f);
            dnBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.irrigation?.StepPressure(-1); ClearUiSelection(); RefreshUi(); });
            (Button upBtn, _, _) = AddButton(irrRow, "PresUpBtn", "+ Pres ]", CurSlate, 26f);
            upBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.irrigation?.StepPressure(+1); ClearUiSelection(); RefreshUi(); });
            accessoriesTelemetryText = AddTextRow(parent, "IrrTel", "Flow 0.0 mL/min (simulated)", 11.5f, FontStyles.Normal, CurTextPrimary);
        }

        private void BuildLightAndViewAccordion(RectTransform parent)
        {
            Transform themeRow = AddHorizontalRow(parent, "ThemeRow", 26f);
            (Button thBtn, Image thImg, TMP_Text thLbl) = AddButton(themeRow, "ThemeBtn", isLightTheme ? "Theme: LIGHT" : "Theme: DARK", CurSlate, 26f);
            themeToggleImg = thImg;
            themeToggleLabel = thLbl;
            thBtn.onClick.AddListener(ToggleTheme);
            (Button rpBtn, _, _) = AddButton(themeRow, "ResetPanelBtn", "Reset Panel Width", CurSlate, 26f);
            rpBtn.onClick.AddListener(() => { ResetDrawerWidth(); ClearUiSelection(); ShowToast("Panel width reset"); });

            Transform lightRow = AddHorizontalRow(parent, "LightRow", 26f);
            (Button ltBtn, Image ltImg, TMP_Text ltLbl) = AddButton(lightRow, "LightToggleBtn", "Light: ON", ColorGreen, 26f);
            lightToggleImg = ltImg;
            lightToggleLabel = ltLbl;
            ltBtn.onClick.AddListener(() => { ResolveRig()?.ToggleLight(); ClearUiSelection(); RefreshUi(); });

            (Button fxBtn, Image fxImg, TMP_Text fxLbl) = AddButton(lightRow, "FxBtn", "FX: ON (G)", CurSlate, 26f);
            fxToggleImg = fxImg;
            fxToggleLabel = fxLbl;
            fxBtn.onClick.AddListener(() => { ResolveRig()?.ToggleEffects(); ClearUiSelection(); RefreshUi(); });

            (brightnessLabel, brightnessSlider) = AddSliderRow(parent, "Brightness", "Light Brightness: 45%", 0f, 1f, val =>
            {
                if (suppressSliderCallbacks) return;
                ResolveRig()?.SetLightBrightness(val);
                RefreshUi();
            });

            (opacityLabel, opacitySlider) = AddSliderRow(parent, "KidneyOpacity", "Kidney Opacity: 40%", 0.10f, 1f, val =>
            {
                if (suppressSliderCallbacks) return;
                SetKidneyOpacity(val);
            });
            opacitySlider.SetValueWithoutNotify(kidneyOpacity);

            Transform zoomRow = AddHorizontalRow(parent, "ZoomRow", 26f);
            (Button zIn, _, _) = AddButton(zoomRow, "ZoomInBtn", "Zoom +", CurSlate, 26f);
            zIn.onClick.AddListener(() => { ResolveOrbit()?.ZoomBy(+1.5f); ClearUiSelection(); });
            (Button zOut, _, _) = AddButton(zoomRow, "ZoomOutBtn", "Zoom -", CurSlate, 26f);
            zOut.onClick.AddListener(() => { ResolveOrbit()?.ZoomBy(-1.5f); ClearUiSelection(); });

            Transform viewRow1 = AddHorizontalRow(parent, "ViewRow1", 26f);
            (Button fitBtn, _, _) = AddButton(viewRow1, "FitAllBtn", "Fit All", ColorBlue, 26f);
            fitBtn.onClick.AddListener(() => { FitAllBounds(); ClearUiSelection(); });
            (Button rstBtn, _, _) = AddButton(viewRow1, "ResetViewBtn", "Reset View", CurSlate, 26f);
            rstBtn.onClick.AddListener(() => { ResolveOrbit()?.ResetView(); ClearUiSelection(); });

            Transform viewRow2 = AddHorizontalRow(parent, "ViewRow2", 26f);
            (Button focBtn, _, _) = AddButton(viewRow2, "FocusSelBtn", "Focus Selected", CurSlate, 26f);
            focBtn.onClick.AddListener(() => { FindFirstObjectByType<StructureSelector>()?.FocusSelected(); ClearUiSelection(); });
            (Button shwBtn, _, _) = AddButton(viewRow2, "ShowAllBtn", "Show All", CurSlate, 26f);
            shwBtn.onClick.AddListener(() => { activeStructureList?.ShowAllStructures(); ClearUiSelection(); });

            Transform winRow = AddHorizontalRow(parent, "WinRow", 26f);
            (Button pipBtn, _, _) = AddButton(winRow, "SwapPipBtn", "Swap PIP (Tab)", CurSlate, 26f);
            pipBtn.onClick.AddListener(() => { ResolveRig()?.SwapViews(); ClearUiSelection(); });
            (Button rWinBtn, _, _) = AddButton(winRow, "ResetWinBtn", "Reset Camera Window", CurSlate, 26f);
            rWinBtn.onClick.AddListener(() => { ResolveRig()?.ResetWindow(); ClearUiSelection(); ShowToast("Camera window reset"); });
        }

        private void BuildStructuresAccordion(RectTransform parent)
        {
            var hostGo = new GameObject("StructuresContentHost", typeof(RectTransform), typeof(VerticalLayoutGroup));
            hostGo.transform.SetParent(parent, false);
            structuresListHost = hostGo.GetComponent<RectTransform>();
            var vlg = hostGo.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = 4f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
        }

        private void BuildSessionAccordion(RectTransform parent)
        {
            (sessionEndButton, _, _) = AddButton(parent, "EndSessionBtn", "End session and generate report", ColorBlue, 30f);
            (sessionBackButton, _, _) = AddButton(parent, "BackToPatientsBtn", "Back to patient list", CurSlate, 28f);
            (Button saveRecBtn, _, _) = AddButton(parent, "SaveReplayBtn", "Save Local Replay (F9)", CurSlate, 26f);
            saveRecBtn.onClick.AddListener(() =>
            {
                var rec = FindFirstObjectByType<SessionRecorder>();
                string path = rec != null ? rec.Save() : null;
                ShowToast(string.IsNullOrEmpty(path) ? "No SessionRecorder in scene" : "Saved local JSON replay");
                ClearUiSelection();
            });
            sessionReportOutputText = AddTextRow(parent, "ReportOutput", "", 11.5f, FontStyles.Normal, CurTextPrimary);
        }

        private void FitAllBounds()
        {
            var orbit = ResolveOrbit();
            if (orbit == null) return;
            bool any = false;
            Bounds combined = default;
            foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (r == null || !r.enabled) continue;
                if (r.GetComponentInParent<Canvas>() != null) continue;
                if (!any) { combined = r.bounds; any = true; }
                else combined.Encapsulate(r.bounds);
            }
            if (any && combined.size.sqrMagnitude > 1e-6f) orbit.FocusOn(combined);
        }

        private RectTransform AddAccordionSection(AccordionSection section, string title)
        {
            RectTransform wrapper = AddSectionBox(contentRoot, "Acc_" + section, isLightTheme ? LightSectionBg : DarkSectionBg);
            var hGo = new GameObject("Header", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            hGo.transform.SetParent(wrapper, false);
            var hImg = hGo.GetComponent<Image>();
            hImg.color = CurAccHeader;
            var hBtn = hGo.GetComponent<Button>();
            hBtn.targetGraphic = hImg;
            DisableNavigation(hBtn);
            hGo.GetComponent<LayoutElement>().preferredHeight = 30f;

            var lbl = AddTextRow(hGo.transform, "Title", title, 14f, FontStyles.Bold, CurTextPrimary, trackTheme: false);
            var lRt = lbl.GetComponent<RectTransform>();
            lRt.anchorMin = Vector2.zero; lRt.anchorMax = Vector2.one;
            lRt.offsetMin = new Vector2(8f, 2f); lRt.offsetMax = new Vector2(-24f, -2f);
            lbl.alignment = TextAlignmentOptions.MidlineLeft;

            var arr = AddTextRow(hGo.transform, "Arrow", ">", 14f, FontStyles.Bold, CurSubHeading, trackTheme: false);
            var aRt = arr.GetComponent<RectTransform>();
            aRt.anchorMin = new Vector2(1f, 0f); aRt.anchorMax = Vector2.one;
            aRt.offsetMin = new Vector2(-22f, 2f); aRt.offsetMax = new Vector2(-6f, -2f);
            arr.alignment = TextAlignmentOptions.Center;

            var bodyGo = new GameObject("Body", typeof(RectTransform), typeof(VerticalLayoutGroup));
            bodyGo.transform.SetParent(wrapper, false);
            var bVlg = bodyGo.GetComponent<VerticalLayoutGroup>();
            bVlg.spacing = 6f;
            bVlg.padding = new RectOffset(4, 4, 6, 4);
            bVlg.childControlWidth = true;
            bVlg.childControlHeight = true;
            bVlg.childForceExpandWidth = true;
            bVlg.childForceExpandHeight = false;

            hBtn.onClick.AddListener(() => OpenAccordion(section));
            accordions[section] = (hImg, bodyGo.GetComponent<RectTransform>(), arr, lbl);
            return bodyGo.GetComponent<RectTransform>();
        }

        private (Button btn, Image img, TMP_Text lbl) AddPathBtn(Transform row, string caption, int branchIndex)
        {
            var tuple = AddButton(row, "Path_" + branchIndex, caption, CurSlate, 26f);
            tuple.btn.onClick.AddListener(() => { ResolveScope()?.TrySelectPath(branchIndex); ClearUiSelection(); RefreshUi(); });
            return tuple;
        }

        private void HandleAlertAction()
        {
            ScopeController sc = ResolveScope();
            if (sc == null) return;
            var kit = sc.GetComponent<InstrumentKit>();
            var basket = sc.GetComponent<BasketController>();
            if (kit != null && kit.guidewire != null && kit.guidewire.IsModeActive) kit.guidewire.SetMode(false);
            else if (basket != null && basket.HeldCount > 0) basket.ReleaseAllHeld();
            else if (!sc.inputEnabled) sc.inputEnabled = true;
            ClearUiSelection();
            RefreshUi();
        }

        private void RefreshUi()
        {
            if (!builtUi) return;
            var sessionHud = FindFirstObjectByType<SessionHud>();
            sessionHud?.RefreshStatusChip();

            ScopeController sc = ResolveScope();
            LaserMachine laser = sc != null ? sc.GetComponent<LaserMachine>() : ResolveLaser();
            BasketController basket = sc != null ? sc.GetComponent<BasketController>() : null;
            InstrumentKit kit = sc != null ? sc.GetComponent<InstrumentKit>() : null;
            FluidSimulationManager fluid = sc != null ? sc.GetComponent<FluidSimulationManager>() : null;
            FragmentManager fm = FragmentManager.Existing ?? FindFirstObjectByType<FragmentManager>();
            EndoscopeCameraRig rig = ResolveRig();
            boundLaser = laser;

            if (themeToggleImg != null && themeToggleLabel != null)
            {
                themeToggleImg.color = isLightTheme ? ColorBlue : CurSlate;
                themeToggleLabel.text = isLightTheme ? "Theme: LIGHT" : "Theme: DARK";
                UpdateButtonLabelContrast(themeToggleImg, themeToggleLabel);
            }

            if (rig != null)
            {
                if (lightToggleImg != null && lightToggleLabel != null)
                {
                    lightToggleImg.color = rig.LightEnabled ? ColorGreen : CurSlate;
                    lightToggleLabel.text = rig.LightEnabled ? "Light: ON" : "Light: OFF";
                    UpdateButtonLabelContrast(lightToggleImg, lightToggleLabel);
                }
                if (fxToggleImg != null && fxToggleLabel != null)
                {
                    fxToggleImg.color = rig.EffectsEnabled ? ColorBlue : CurSlate;
                    fxToggleLabel.text = rig.EffectsEnabled ? "FX: ON (G)" : "FX: OFF (G)";
                    UpdateButtonLabelContrast(fxToggleImg, fxToggleLabel);
                }
                if (brightnessSlider != null)
                {
                    suppressSliderCallbacks = true;
                    brightnessSlider.SetValueWithoutNotify(rig.LightBrightness);
                    suppressSliderCallbacks = false;
                    if (brightnessLabel != null) brightnessLabel.text = $"Light Brightness: {rig.LightBrightness * 100f:F0}%";
                }
            }

            if (sc == null || !sc.gameObject.activeInHierarchy)
            {
                if (readyButton != null) readyButton.interactable = false;
                if (readyButtonText != null) readyButtonText.text = "LASER: STANDBY (No lumen)";
                if (alertBox != null) alertBox.gameObject.SetActive(false);
                if (scopeStatusText != null) scopeStatusText.text = "Scope: inactive";
                return;
            }

            string alertMsg = null;
            string alertBtnTxt = null;
            if (kit != null && kit.guidewire != null && kit.guidewire.IsModeActive)
            {
                alertMsg = "GUIDEWIRE MODE ACTIVE: W/S moves wire instead of scope.";
                alertBtnTxt = "Exit GW -> Return to Scope (K)";
            }
            else if (basket != null && basket.HasOversizedHeld)
            {
                alertMsg = $"AT EXIT LIMIT: Piece {basket.LargestHeldSizeM * 1000f:F1}mm > {basket.maxExtractableSizeM * 1000f:F1}mm cap.";
                alertBtnTxt = "Release at Exit (Drop Out) (R)";
            }
            else if (!sc.inputEnabled)
            {
                alertMsg = "Scope input paused.";
                alertBtnTxt = "Restore Scope Input";
            }

            if (alertBox != null)
            {
                alertBox.gameObject.SetActive(!string.IsNullOrEmpty(alertMsg));
                if (alertText != null && alertMsg != null) alertText.text = alertMsg;
                if (alertUnblockBtn != null)
                {
                    alertUnblockBtn.gameObject.SetActive(!string.IsNullOrEmpty(alertBtnTxt));
                    if (alertUnblockLabel != null && alertBtnTxt != null) alertUnblockLabel.text = alertBtnTxt;
                }
            }

            if (scopeStatusText != null)
            {
                scopeStatusText.text = $"Path: {sc.ActivePathName} | Depth {sc.Depth * 100f:F1}/{sc.MaxDepth * 100f:F1} cm | Bend {sc.Articulation:F0}/{sc.EffectiveMaxArticulation:F0} deg (sim){(sc.InContact ? " [CONTACT]" : "")}";
            }

            int ab = sc.ActiveBranch;
            SetSlateOrBlue(trunkBtnImg, ab < 0);
            SetSlateOrBlue(upperBtnImg, ab == 0);
            SetSlateOrBlue(midBtnImg, ab == 1);
            SetSlateOrBlue(lowBtnImg, ab == 2);

            if (channelSwapBtnImg != null && basket != null)
            {
                channelSwapBtnImg.color = basket.IsBasketActive ? ColorGreen : ColorBlue;
                if (channelSwapBtnLabel != null) channelSwapBtnLabel.text = basket.IsBasketActive ? "Tool: BASKET (B)" : "Tool: LASER (B)";
            }

            if (laser != null)
            {
                readyButton.interactable = laser.fibreInChannel;
                readyButtonText.text = !laser.fibreInChannel
                    ? "LASER: STOWED (B loads)"
                    : (laser.IsFiring ? "LASER: FIRING" : (laser.IsReady ? "LASER: READY (L)" : "LASER: STANDBY (L)"));
                readyButtonImage.color = !laser.fibreInChannel ? CurSlate : (laser.IsFiring ? ColorRed : (laser.IsReady ? ColorGreen : CurSlate));
                UpdateButtonLabelContrast(readyButtonImage, readyButtonText);

                RebuildProfileButtonsIfNeeded(laser);
                RebuildFibreButtonsIfNeeded(laser);
                UpdateSlidersFromLaser(laser);

                string target = laser.TargetCollider == null
                    ? "none"
                    : $"{laser.TargetCollider.name} ({laser.TargetDistance * 1000f:F1}mm)";
                laserTelemetryText.text = $"Target: {target} | Pulses: {laser.TotalPulses} | Stone E: {laser.EnergyOnStoneJ:F1} J";
            }

            if (fm != null && stoneTelemetryText != null)
            {
                stoneTelemetryText.text = $"Frags: {fm.FragmentCount} | Init {fm.InitialVolumeMm3:F1} | Resid {fm.ResidualVolumeMm3:F1} | Dust {fm.DustVolumeMm3:F1} | Retr {fm.RetrievedVolumeMm3:F1} mm3";
            }

            if (basket != null && basketTelemetryText != null)
            {
                if (releaseHeldBtn != null) releaseHeldBtn.interactable = basket.HeldCount > 0;
                string diag = string.IsNullOrEmpty(basket.NearestDiagnostic) ? "none" : basket.NearestDiagnostic.Replace("\n", " ");
                basketTelemetryText.text = $"Ext {basket.Extension * 1000f:F1}mm | Open {basket.Openness:F2}/{basket.OpenLimit:F2} | Held {basket.HeldCount} | Retr {basket.RetrievedCount}\nNearest: {diag}";
            }

            if (kit != null && accessoriesTelemetryText != null)
            {
                bool gwOn = kit.guidewire != null && kit.guidewire.IsPlaced;
                bool gwMode = kit.guidewire != null && kit.guidewire.IsModeActive;
                bool shOn = kit.accessSheath != null && kit.accessSheath.IsPlaced;
                bool stOn = kit.djStent != null && kit.djStent.IsPlaced;
                bool pOn = kit.irrigation != null && kit.irrigation.IsPumpOn;
                if (gwBtnImage != null) gwBtnImage.color = gwMode ? ColorGreen : (gwOn ? ColorBlue : CurSlate);
                if (sheathBtnImage != null) sheathBtnImage.color = shOn ? ColorBlue : CurSlate;
                if (stentBtnImage != null) stentBtnImage.color = stOn ? ColorBlue : CurSlate;
                if (pumpBtnImage != null) pumpBtnImage.color = pOn ? ColorGreen : CurSlate;

                float gwCm = kit.guidewire != null ? kit.guidewire.Depth * 100f : 0f;
                float pres = kit.irrigation != null ? kit.irrigation.PumpPressureCmH2O : 0f;
                float flow = fluid != null ? fluid.OutflowMlMin : 0f;
                string fluidLine = fluid == null
                    ? "Flow 0.0 mL/min (simulated)"
                    : $"Pir {fluid.IntrarenalPressureMmHg:F1} mmHg | Flow {flow:F1} mL/min (simulated) | dT +{fluid.FluidTemperatureRiseK:F1}K | Vis {fluid.OpticalVisibility * 100f:F0}%";
                accessoriesTelemetryText.text = $"GW {(gwOn ? $"{gwCm:F1}cm" : "out")} | Pump {(pOn ? $"{pres:F0}cmH2O" : "OFF")}\n{fluidLine}";
            }

            for (int i = 0; i < allButtons.Count; i++)
            {
                var b = allButtons[i];
                if (b.img != null && b.lbl != null) UpdateButtonLabelContrast(b.img, b.lbl);
            }
        }

        private void SetSlateOrBlue(Image img, bool active)
        {
            if (img != null) img.color = active ? ColorBlue : CurSlate;
        }

        private void RebuildProfileButtonsIfNeeded(LaserMachine laser)
        {
            int count = laser.profiles != null ? laser.profiles.Count : 0;
            if (count != lastProfileCount)
            {
                lastProfileCount = count;
                profileButtons.Clear();
                for (int i = profileButtonsRow.childCount - 1; i >= 0; i--) Destroy(profileButtonsRow.GetChild(i).gameObject);

                for (int i = 0; i < count; i++)
                {
                    LaserProfile pr = laser.profiles[i];
                    if (pr == null) continue;
                    int idx = i;
                    (Button btn, Image img, TMP_Text lbl) = AddButton(profileButtonsRow, $"Profile_{i}", pr.displayName, CurSlate, 24f, trackInGlobalButtons: false);
                    btn.onClick.AddListener(() => { ResolveLaser()?.SelectProfile(idx); ClearUiSelection(); RefreshUi(); });
                    profileButtons.Add((btn, img, lbl, idx));
                }
            }

            lastProfileIndex = laser.profileIndex;
            foreach (var entry in profileButtons)
            {
                entry.btn.interactable = !laser.IsFiring;
                entry.img.color = entry.index == lastProfileIndex ? ColorBlue : CurSlate;
                UpdateButtonLabelContrast(entry.img, entry.lbl);
            }
        }

        private void RebuildFibreButtonsIfNeeded(LaserMachine laser)
        {
            LaserProfile pr = laser.Profile;
            float[] diams = pr != null ? pr.fibreDiametersUm : null;
            int count = diams != null ? diams.Length : 0;
            if (count != lastFibreCount || laser.profileIndex != lastProfileIndex)
            {
                lastFibreCount = count;
                fibreButtons.Clear();
                for (int i = fibreButtonsRow.childCount - 1; i >= 0; i--) Destroy(fibreButtonsRow.GetChild(i).gameObject);
                for (int i = 0; i < count; i++)
                {
                    float um = diams[i];
                    (Button btn, Image img, TMP_Text lbl) = AddButton(fibreButtonsRow, $"Fibre_{um:F0}", $"{um:F0}um", CurSlate, 24f, trackInGlobalButtons: false);
                    btn.onClick.AddListener(() => { ResolveLaser()?.SetFibreDiameterUm(um); ClearUiSelection(); RefreshUi(); });
                    fibreButtons.Add((btn, img, lbl, um));
                }
            }

            foreach (var entry in fibreButtons)
            {
                entry.btn.interactable = !laser.IsFiring;
                entry.img.color = Mathf.Approximately(entry.diameterUm, laser.settings.fibreDiameterUm) ? ColorBlue : CurSlate;
                UpdateButtonLabelContrast(entry.img, entry.lbl);
            }
        }

        private void UpdateSlidersFromLaser(LaserMachine laser)
        {
            LaserProfile pr = laser.Profile;
            if (pr == null) return;

            suppressSliderCallbacks = true;
            try
            {
                bool editable = !laser.IsFiring;
                energySlider.interactable = editable;
                energySlider.minValue = pr.minEnergyJ;
                energySlider.maxValue = pr.maxEnergyJ;
                energySlider.SetValueWithoutNotify(laser.settings.energyJ);
                energyLabel.text = $"Energy: {laser.settings.energyJ:F2} J";

                float fmax = Mathf.Max(pr.minFrequencyHz + 0.01f, LaserMath.MaxFrequencyHz(pr, laser.settings.energyJ));
                frequencySlider.interactable = editable;
                frequencySlider.minValue = pr.minFrequencyHz;
                frequencySlider.maxValue = fmax;
                frequencySlider.SetValueWithoutNotify(Mathf.Clamp(laser.settings.frequencyHz, pr.minFrequencyHz, fmax));
                frequencyLabel.text = $"Freq: {laser.settings.frequencyHz:F0} Hz (max {fmax:F0})";

                durationSlider.interactable = editable;
                durationSlider.minValue = pr.minPulseDurationUs;
                durationSlider.maxValue = pr.maxPulseDurationUs;
                durationSlider.SetValueWithoutNotify(laser.settings.pulseDurationUs);
                durationLabel.text = $"Pulse: {laser.settings.pulseDurationUs:F0} us";
            }
            finally { suppressSliderCallbacks = false; }
        }

        private void EnsureWhiteSprite()
        {
            if (whiteSprite != null) return;
            Texture2D tex = Texture2D.whiteTexture;
            whiteSprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
        }

        private RectTransform AddSectionBox(Transform parent, string name, Color bgColor)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = bgColor;
            sectionBoxImages.Add(img);
            var vlg = go.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(6, 6, 5, 5);
            vlg.spacing = 4f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
            return go.GetComponent<RectTransform>();
        }

        private TMP_Text AddSubHeading(Transform parent, string name, string text)
        {
            var tmp = AddTextRow(parent, name, text, 13f, FontStyles.Bold, CurSubHeading, trackTheme: false);
            subHeadingLabels.Add(tmp);
            return tmp;
        }

        private TMP_Text AddTextRow(Transform parent, string name, string text, float fontSize, FontStyles style, Color color, bool trackTheme = true)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            var tmp = go.GetComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.raycastTarget = false;
            if (trackTheme) primaryLabels.Add(tmp);
            return tmp;
        }

        private Transform AddHorizontalRow(Transform parent, string name, float height)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var hlg = go.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = 4f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = true;
            go.GetComponent<LayoutElement>().preferredHeight = height;
            return go.transform;
        }

        private (Button btn, Image img, TMP_Text label) AddButton(
            Transform parent,
            string name,
            string caption,
            Color bgColor,
            float height,
            bool trackInGlobalButtons = true)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = bgColor;
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            DisableNavigation(btn);
            go.GetComponent<LayoutElement>().preferredHeight = height;

            var lblGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            lblGo.transform.SetParent(go.transform, false);
            var rt = lblGo.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(4f, 1f); rt.offsetMax = new Vector2(-4f, -1f);
            var tmp = lblGo.GetComponent<TextMeshProUGUI>();
            tmp.text = caption;
            tmp.fontSize = 12f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = Color.white;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            if (trackInGlobalButtons) allButtons.Add((btn, img, tmp));
            return (btn, img, tmp);
        }

        private (TMP_Text label, Slider slider) AddSliderRow(Transform parent, string name, string caption, float min, float max, Action<float> onChanged)
        {
            TMP_Text lbl = AddTextRow(parent, name + "Label", caption, 11.5f, FontStyles.Normal, CurTextPrimary);
            var lblLe = lbl.gameObject.AddComponent<LayoutElement>();
            lblLe.minHeight = 16f;
            lblLe.preferredHeight = 16f;

            var sliderGo = new GameObject(name + "Slider", typeof(RectTransform), typeof(Slider), typeof(LayoutElement));
            sliderGo.transform.SetParent(parent, false);
            var sLe = sliderGo.GetComponent<LayoutElement>();
            sLe.minHeight = 20f;
            sLe.preferredHeight = 20f;

            var bgGo = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bgGo.transform.SetParent(sliderGo.transform, false);
            var bgRt = bgGo.GetComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.35f); bgRt.anchorMax = new Vector2(1f, 0.65f);
            bgRt.offsetMin = Vector2.zero; bgRt.offsetMax = Vector2.zero;
            var bgImg = bgGo.GetComponent<Image>();
            bgImg.color = isLightTheme ? LightTrack : DarkTrack;
            sliderTrackImages.Add(bgImg);

            var fillAreaGo = new GameObject("Fill Area", typeof(RectTransform));
            fillAreaGo.transform.SetParent(sliderGo.transform, false);
            var faRt = fillAreaGo.GetComponent<RectTransform>();
            faRt.anchorMin = new Vector2(0f, 0.35f); faRt.anchorMax = new Vector2(1f, 0.65f);
            faRt.offsetMin = new Vector2(6f, 0f); faRt.offsetMax = new Vector2(-6f, 0f);

            var fillGo = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fillGo.transform.SetParent(fillAreaGo.transform, false);
            var fillRt = fillGo.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero; fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = Vector2.zero; fillRt.offsetMax = Vector2.zero;
            fillGo.GetComponent<Image>().color = ColorCyan;

            var handleAreaGo = new GameObject("Handle Slide Area", typeof(RectTransform));
            handleAreaGo.transform.SetParent(sliderGo.transform, false);
            var haRt = handleAreaGo.GetComponent<RectTransform>();
            haRt.anchorMin = Vector2.zero; haRt.anchorMax = Vector2.one;
            haRt.offsetMin = new Vector2(7f, 3f); haRt.offsetMax = new Vector2(-7f, -3f);

            var handleGo = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handleGo.transform.SetParent(handleAreaGo.transform, false);
            var hRt = handleGo.GetComponent<RectTransform>();
            hRt.anchorMin = new Vector2(0.5f, 0f);
            hRt.anchorMax = new Vector2(0.5f, 1f);
            // sizeDelta.y = 0 keeps handle strictly inside Handle Slide Area (never overlapping the label above)
            hRt.sizeDelta = new Vector2(12f, 0f);
            var hImg = handleGo.GetComponent<Image>();
            hImg.sprite = whiteSprite;
            hImg.color = isLightTheme ? ColorBlue : Color.white;
            sliderHandleImages.Add(hImg);

            var slider = sliderGo.GetComponent<Slider>();
            DisableNavigation(slider);
            slider.fillRect = fillRt;
            slider.handleRect = hRt;
            slider.targetGraphic = hImg;
            slider.direction = Slider.Direction.LeftToRight;
            slider.minValue = min;
            slider.maxValue = max;
            slider.onValueChanged.AddListener(v => onChanged?.Invoke(v));

            return (lbl, slider);
        }

        private static void AttachHoldListener(GameObject go, Action onDown, Action onUp, Action onClick)
        {
            var h = go.AddComponent<HoldButtonHandler>();
            h.Init(onDown, onUp, onClick);
        }

        private sealed class HoldButtonHandler : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler, IPointerClickHandler
        {
            private Action downCb, upCb, clickCb;
            public void Init(Action d, Action u, Action c) { downCb = d; upCb = u; clickCb = c; }
            public void OnPointerDown(PointerEventData e) => downCb?.Invoke();
            public void OnPointerUp(PointerEventData e) => upCb?.Invoke();
            public void OnPointerExit(PointerEventData e) => upCb?.Invoke();
            public void OnPointerClick(PointerEventData e) => clickCb?.Invoke();
        }

        private sealed class DrawerResizeDragHandler : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IBeginDragHandler, IDragHandler, IEndDragHandler
        {
            private SimulationControlPanel panel;
            public void Init(SimulationControlPanel owner) => panel = owner;

            public void OnPointerDown(PointerEventData eventData)
            {
                IsPointerBusyOnPanel = true;
            }

            public void OnPointerUp(PointerEventData eventData)
            {
                IsPointerBusyOnPanel = false;
            }

            public void OnBeginDrag(PointerEventData eventData)
            {
                IsPointerBusyOnPanel = true;
            }

            public void OnDrag(PointerEventData eventData)
            {
                if (panel == null) return;
                float scale = 1f;
                Canvas c = panel.drawerRect != null ? panel.drawerRect.GetComponentInParent<Canvas>() : null;
                if (c != null && c.scaleFactor > 0.01f) scale = c.scaleFactor;
                float dx = eventData.delta.x / scale;
                panel.SetDrawerWidth(panel.currentDrawerWidth + dx, savePrefs: false);
            }

            public void OnEndDrag(PointerEventData eventData)
            {
                IsPointerBusyOnPanel = false;
                if (panel != null) panel.SetDrawerWidth(panel.currentDrawerWidth, savePrefs: true);
            }
        }
    }
}
