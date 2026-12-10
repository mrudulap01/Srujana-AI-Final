using System;
using System.Collections.Generic;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Events;
using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace SurgiTwin.Surgical
{
    /// <summary>
    /// Docked workstation uGUI control & telemetry panel for LaserMachine, BasketController,
    /// Scope navigation, InstrumentKit accessories, Fluid simulation, and Endoscope lighting.
    /// Calls Member 4's public simulation APIs without modifying Assets/Scripts/Simulation.
    /// </summary>
    public class SimulationControlPanel : MonoBehaviour
    {
        public enum PanelTab
        {
            All = 0,
            Tools = 1,
            Laser = 2,
            BasketAndLight = 3
        }

        [SerializeField] private PackageScopeAnatomy scopeAnatomy;
        [SerializeField] private GameObject panelRoot;
        [SerializeField] private Button toggleButton;
        [SerializeField] private TMP_Text toggleButtonText;
        [SerializeField] private RectTransform contentRoot;
        [SerializeField] private bool startExpanded = true;

        private static readonly Color ColorSection = new Color(0.090f, 0.145f, 0.300f, 0.95f);
        private static readonly Color ColorAlertBg = new Color(0.320f, 0.140f, 0.060f, 0.96f);
        private static readonly Color ColorBlue = new Color(0.122f, 0.435f, 0.922f, 1f);
        private static readonly Color ColorSlate = new Color(0.160f, 0.220f, 0.400f, 1f);
        private static readonly Color ColorCyan = new Color(0.133f, 0.827f, 0.933f, 1f);
        private static readonly Color ColorGreen = new Color(0.090f, 0.560f, 0.320f, 1f);
        private static readonly Color ColorRed = new Color(0.760f, 0.180f, 0.180f, 1f);
        private static readonly Color ColorAmber = new Color(0.980f, 0.750f, 0.220f, 1f);

        private bool isExpanded;
        private bool builtUi;
        private bool suppressSliderCallbacks;
        private bool mouseStartedOverUi;
        private bool pausedLaserInput;
        private float nextRefreshTime;
        private PanelTab activeTab = PanelTab.All;

        private LaserMachine boundLaser;
        private int lastProfileCount = -1;
        private int lastProfileIndex = -1;
        private int lastFibreCount = -1;

        // Tab & section boxes
        private readonly List<(Button btn, Image img, PanelTab tab)> tabButtons = new List<(Button, Image, PanelTab)>();
        private RectTransform alertBox;
        private TMP_Text alertText;
        private Button alertUnblockBtn;
        private TMP_Text alertUnblockLabel;

        private RectTransform scopeToolsBox;
        private RectTransform laserBox;
        private RectTransform basketBox;
        private RectTransform lightBox;
        private RectTransform stoneBox;

        // Laser controls
        private Button readyButton;
        private TMP_Text readyButtonText;
        private Image readyButtonImage;
        private Transform profileButtonsRow;
        private readonly List<(Button btn, Image img, int index)> profileButtons = new List<(Button, Image, int)>();
        private TMP_Text energyLabel;
        private Slider energySlider;
        private TMP_Text frequencyLabel;
        private Slider frequencySlider;
        private TMP_Text durationLabel;
        private Slider durationSlider;
        private Transform fibreButtonsRow;
        private readonly List<(Button btn, Image img, float diameterUm)> fibreButtons = new List<(Button, Image, float)>();
        private TMP_Text laserTelemetryText;

        // Stone & Basket
        private TMP_Text stoneTelemetryText;
        private TMP_Text scopeBasketTelemetryText;
        private Image channelSwapBtnImg;
        private TMP_Text channelSwapBtnLabel;
        private Button releaseHeldBtn;

        // Scope & Accessories
        private TMP_Text accessoriesTelemetryText;
        private Image gwBtnImage, sheathBtnImage, stentBtnImage, pumpBtnImage;
        private Image trunkBtnImg, upperBtnImg, midBtnImg, lowBtnImg;

        // Optics & Light
        private Image lightToggleImg, fxToggleImg;
        private TMP_Text lightToggleLabel, brightnessLabel, fxToggleLabel;
        private Slider brightnessSlider;

        private Sprite whiteSprite;

        public void ConfigureReferences(
            PackageScopeAnatomy anatomy,
            GameObject panelGo,
            Button toggleBtn,
            TMP_Text toggleBtnText,
            RectTransform scrollContent)
        {
            scopeAnatomy = anatomy;
            panelRoot = panelGo;
            toggleButton = toggleBtn;
            toggleButtonText = toggleBtnText;
            contentRoot = scrollContent;
        }

        private void Awake()
        {
            if (scopeAnatomy == null)
            {
                scopeAnatomy = FindFirstObjectByType<PackageScopeAnatomy>();
            }
            EnsureWhiteSprite();
            EnsureUiBuilt();
            SetExpanded(startExpanded);
        }

        private void OnDestroy()
        {
            if (pausedLaserInput && boundLaser != null)
            {
                boundLaser.inputEnabled = true;
                pausedLaserInput = false;
            }
        }

        private void Update()
        {
            EventSystem es = EventSystem.current;
            if (es != null && es.sendNavigationEvents)
            {
                es.sendNavigationEvents = false;
            }

            Keyboard kb = Keyboard.current;
            if (kb != null && kb[Key.P].wasPressedThisFrame)
            {
                SetExpanded(!isExpanded);
            }

            HandlePointerVsLaserFireGuard();

            if (!isExpanded || Time.unscaledTime < nextRefreshTime)
            {
                return;
            }
            nextRefreshTime = Time.unscaledTime + 0.12f;
            RefreshUi();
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

            bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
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

        public void ToggleExpanded()
        {
            SetExpanded(!isExpanded);
            ClearUiSelection();
        }

        public void SetExpanded(bool expanded)
        {
            isExpanded = expanded;
            if (panelRoot != null)
            {
                panelRoot.SetActive(expanded);
            }
            if (toggleButtonText != null)
            {
                toggleButtonText.text = expanded ? "Hide Controls (P)" : "Show Controls (P)";
            }
            if (expanded)
            {
                nextRefreshTime = 0f;
                RefreshUi();
            }
        }

        private static void ClearUiSelection()
        {
            if (EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(null);
            }
        }

        private ScopeController ResolveScope()
        {
            if (scopeAnatomy != null && scopeAnatomy.BuiltScope != null)
            {
                return scopeAnatomy.BuiltScope;
            }
            return FindFirstObjectByType<ScopeController>();
        }

        private LaserMachine ResolveLaser()
        {
            ScopeController sc = ResolveScope();
            return sc != null ? sc.GetComponent<LaserMachine>() : FindFirstObjectByType<LaserMachine>();
        }

        private EndoscopeCameraRig ResolveRig()
        {
            return FindFirstObjectByType<EndoscopeCameraRig>();
        }

        private void SetTab(PanelTab tab)
        {
            activeTab = tab;
            foreach (var entry in tabButtons)
            {
                entry.img.color = entry.tab == activeTab ? ColorBlue : ColorSlate;
            }

            bool all = activeTab == PanelTab.All;
            if (scopeToolsBox != null) scopeToolsBox.gameObject.SetActive(all || activeTab == PanelTab.Tools);
            if (laserBox != null) laserBox.gameObject.SetActive(all || activeTab == PanelTab.Laser);
            if (stoneBox != null) stoneBox.gameObject.SetActive(all || activeTab == PanelTab.Laser || activeTab == PanelTab.BasketAndLight);
            if (basketBox != null) basketBox.gameObject.SetActive(all || activeTab == PanelTab.BasketAndLight);
            if (lightBox != null) lightBox.gameObject.SetActive(all || activeTab == PanelTab.BasketAndLight);
            RefreshUi();
        }

        private void EnsureUiBuilt()
        {
            if (toggleButton != null)
            {
                toggleButton.onClick.RemoveListener(ToggleExpanded);
                toggleButton.onClick.AddListener(ToggleExpanded);
            }

            if (builtUi || contentRoot == null)
            {
                return;
            }
            builtUi = true;

            for (int i = contentRoot.childCount - 1; i >= 0; i--)
            {
                Destroy(contentRoot.GetChild(i).gameObject);
            }

            // Header + quick mode filter tabs
            AddTextRow(contentRoot, "Header", "WORKSTATION CONTROLS (SIMULATED / UNCALIBRATED)", 14f, FontStyles.Bold, ColorCyan);
            Transform tabRow = AddHorizontalRow(contentRoot, "TabRow", 26f);
            AddTabButton(tabRow, "TabAll", "All", PanelTab.All);
            AddTabButton(tabRow, "TabTools", "Tools", PanelTab.Tools);
            AddTabButton(tabRow, "TabLaser", "Laser", PanelTab.Laser);
            AddTabButton(tabRow, "TabBasket", "Basket & Light", PanelTab.BasketAndLight);

            // Live status / unlock alert banner (hidden when clear)
            alertBox = AddSectionBox(contentRoot, "AlertBox", ColorAlertBg);
            alertText = AddTextRow(alertBox, "AlertText", "", 13f, FontStyles.Bold, ColorAmber);
            (alertUnblockBtn, _, alertUnblockLabel) = AddButton(alertBox, "UnblockBtn", "Fix Lock", ColorAmber, 28f);
            alertUnblockBtn.onClick.AddListener(HandleAlertAction);
            alertBox.gameObject.SetActive(false);

            // Endoscope Lighting & Camera Controls (first so easy to dim light!)
            lightBox = AddSectionBox(contentRoot, "OpticsSection", ColorSection);
            AddTextRow(lightBox, "LightTitle", "Endoscope Optics & Light", 14f, FontStyles.Bold, Color.white);
            Transform lightBtnRow = AddHorizontalRow(lightBox, "LightBtnRow", 28f);
            (Button ltBtn, Image ltImg, TMP_Text ltLbl) = AddButton(lightBtnRow, "LightToggleBtn", "Light: ON", ColorGreen, 28f);
            lightToggleImg = ltImg;
            lightToggleLabel = ltLbl;
            ltBtn.onClick.AddListener(() => { ResolveRig()?.ToggleLight(); ClearUiSelection(); RefreshUi(); });

            (Button pipBtn, _, _) = AddButton(lightBtnRow, "SwapPipBtn", "Swap PIP (Tab)", ColorBlue, 28f);
            pipBtn.onClick.AddListener(() => { ResolveRig()?.SwapViews(); ClearUiSelection(); RefreshUi(); });

            (Button fxBtn, Image fxImg, TMP_Text fxLbl) = AddButton(lightBtnRow, "FxBtn", "FX: ON (G)", ColorSlate, 28f);
            fxToggleImg = fxImg;
            fxToggleLabel = fxLbl;
            fxBtn.onClick.AddListener(() => { ResolveRig()?.ToggleEffects(); ClearUiSelection(); RefreshUi(); });

            (brightnessLabel, brightnessSlider) = AddSliderRow(lightBox, "LightBrightness", "Light Brightness: 28%", 0f, 1f, val =>
            {
                if (suppressSliderCallbacks) return;
                EndoscopeCameraRig r = ResolveRig();
                if (r != null)
                {
                    r.SetLightBrightness(val);
                    RefreshUi();
                }
            });

            // Scope Navigation & RIRS Instruments
            scopeToolsBox = AddSectionBox(contentRoot, "ToolsSection", ColorSection);
            AddTextRow(scopeToolsBox, "ToolsTitle", "Scope Paths & Instruments", 14f, FontStyles.Bold, Color.white);
            Transform pathRow = AddHorizontalRow(scopeToolsBox, "PathRow", 26f);
            (_, trunkBtnImg, _) = AddPathBtn(pathRow, "Trunk (0)", -1);
            (_, upperBtnImg, _) = AddPathBtn(pathRow, "Upper (1)", 0);
            (_, midBtnImg, _) = AddPathBtn(pathRow, "Med (2)", 1);
            (_, lowBtnImg, _) = AddPathBtn(pathRow, "Low (3)", 2);

            Transform chRow = AddHorizontalRow(scopeToolsBox, "ChannelRow", 28f);
            (Button swapBtn, Image swapImg, TMP_Text swapLbl) = AddButton(chRow, "SwapChannelBtn", "Tool: Laser (B swaps)", ColorBlue, 28f);
            channelSwapBtnImg = swapImg;
            channelSwapBtnLabel = swapLbl;
            swapBtn.onClick.AddListener(() =>
            {
                ScopeController sc = ResolveScope();
                sc?.GetComponent<BasketController>()?.SwapChannel();
                ClearUiSelection();
                RefreshUi();
            });
            (Button saveBtn, _, _) = AddButton(chRow, "SaveReplayBtn", "Save Log (F9)", ColorSlate, 28f);
            saveBtn.onClick.AddListener(() =>
            {
                SessionRecorder rec = FindFirstObjectByType<SessionRecorder>();
                rec?.Save();
                ClearUiSelection();
            });

            Transform accRow = AddHorizontalRow(scopeToolsBox, "AccRow", 26f);
            (Button gwBtn, Image gwImg, _) = AddButton(accRow, "GwBtn", "Wire (K)", ColorSlate, 26f);
            gwBtnImage = gwImg;
            gwBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.guidewire?.ToggleMode(); ClearUiSelection(); RefreshUi(); });
            (Button shBtn, Image shImg, _) = AddButton(accRow, "ShBtn", "Sheath (H)", ColorSlate, 26f);
            sheathBtnImage = shImg;
            shBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.accessSheath?.Toggle(); ClearUiSelection(); RefreshUi(); });
            (Button stBtn, Image stImg, _) = AddButton(accRow, "StBtn", "Stent (J)", ColorSlate, 26f);
            stentBtnImage = stImg;
            stBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.djStent?.Toggle(); ClearUiSelection(); RefreshUi(); });

            Transform irrRow = AddHorizontalRow(scopeToolsBox, "IrrRow", 26f);
            (Button pmpBtn, Image pmpImg, _) = AddButton(irrRow, "PumpBtn", "Pump (I)", ColorSlate, 26f);
            pumpBtnImage = pmpImg;
            pmpBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.irrigation?.TogglePump(); ClearUiSelection(); RefreshUi(); });
            (Button dnBtn, _, _) = AddButton(irrRow, "PresDnBtn", "- Pres [", ColorSlate, 26f);
            dnBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.irrigation?.StepPressure(-1); ClearUiSelection(); RefreshUi(); });
            (Button upBtn, _, _) = AddButton(irrRow, "PresUpBtn", "+ Pres ]", ColorSlate, 26f);
            upBtn.onClick.AddListener(() => { ResolveScope()?.GetComponent<InstrumentKit>()?.irrigation?.StepPressure(+1); ClearUiSelection(); RefreshUi(); });
            accessoriesTelemetryText = AddTextRow(scopeToolsBox, "AccTelemetry", "Accessories idle.", 12f, FontStyles.Normal, Color.white);

            // Basket Section
            basketBox = AddSectionBox(contentRoot, "BasketSection", ColorSection);
            AddTextRow(basketBox, "BasketTitle", "Retrieval Basket (Swap with B)", 14f, FontStyles.Bold, Color.white);
            Transform bRow = AddHorizontalRow(basketBox, "BasketActionRow", 28f);
            (Button relBtn, _, _) = AddButton(bRow, "ReleaseHeldBtn", "Release Held (R)", ColorRed, 28f);
            releaseHeldBtn = relBtn;
            relBtn.onClick.AddListener(() =>
            {
                ResolveScope()?.GetComponent<BasketController>()?.ReleaseAllHeld();
                ClearUiSelection();
                RefreshUi();
            });
            (Button extBBtn, _, _) = AddButton(bRow, "BasketSwapBtn", "Swap Laser/Basket (B)", ColorSlate, 28f);
            extBBtn.onClick.AddListener(() =>
            {
                ResolveScope()?.GetComponent<BasketController>()?.SwapChannel();
                ClearUiSelection();
                RefreshUi();
            });
            scopeBasketTelemetryText = AddTextRow(basketBox, "ScopeBasketTelemetry", "Waiting for Scope...", 12f, FontStyles.Normal, Color.white);

            // Laser Machine Section
            laserBox = AddSectionBox(contentRoot, "LaserSection", ColorSection);
            AddTextRow(laserBox, "LaserTitle", "Laser Lithotripsy", 14f, FontStyles.Bold, Color.white);

            (readyButton, readyButtonImage, readyButtonText) = AddButton(laserBox, "ReadyButton", "LASER: STANDBY (Click or L)", ColorSlate, 30f);
            readyButton.onClick.AddListener(() =>
            {
                LaserMachine l = ResolveLaser();
                if (l != null)
                {
                    l.SetReady(!l.IsReady);
                    ClearUiSelection();
                    RefreshUi();
                }
            });

            profileButtonsRow = AddHorizontalRow(laserBox, "ProfileButtonsRow", 26f);
            (energyLabel, energySlider) = AddSliderRow(laserBox, "Energy", "Pulse energy: 0.80 J", 0.05f, 6f, val =>
            {
                if (suppressSliderCallbacks) return;
                LaserMachine l = ResolveLaser();
                if (l != null) { l.SetEnergy(Mathf.Round(val * 20f) / 20f); RefreshUi(); }
            });
            (frequencyLabel, frequencySlider) = AddSliderRow(laserBox, "Frequency", "Frequency: 10 Hz", 1f, 80f, val =>
            {
                if (suppressSliderCallbacks) return;
                LaserMachine l = ResolveLaser();
                if (l != null) { l.SetFrequency(Mathf.Round(val)); RefreshUi(); }
            });
            (durationLabel, durationSlider) = AddSliderRow(laserBox, "Duration", "Pulse duration: 350 us", 150f, 1200f, val =>
            {
                if (suppressSliderCallbacks) return;
                LaserMachine l = ResolveLaser();
                if (l != null) { l.SetPulseDurationUs(Mathf.Round(val / 10f) * 10f); RefreshUi(); }
            });
            fibreButtonsRow = AddHorizontalRow(laserBox, "FibreButtonsRow", 26f);
            laserTelemetryText = AddTextRow(laserBox, "LaserTelemetry", "Laser telemetry pending...", 12f, FontStyles.Normal, Color.white);

            // Stone & Fragmentation Section
            stoneBox = AddSectionBox(contentRoot, "StoneSection", ColorSection);
            AddTextRow(stoneBox, "StoneTitle", "Stone Accounting (Simulated)", 14f, FontStyles.Bold, Color.white);
            stoneTelemetryText = AddTextRow(stoneBox, "StoneTelemetry", "Waiting for FragmentManager...", 12f, FontStyles.Normal, Color.white);

            SetTab(PanelTab.All);
        }

        private void AddTabButton(Transform row, string name, string caption, PanelTab tab)
        {
            (Button btn, Image img, _) = AddButton(row, name, caption, ColorSlate, 26f);
            btn.onClick.AddListener(() => { SetTab(tab); ClearUiSelection(); });
            tabButtons.Add((btn, img, tab));
        }

        private (Button btn, Image img, TMP_Text lbl) AddPathBtn(Transform row, string caption, int branchIndex)
        {
            var tuple = AddButton(row, "Path_" + branchIndex, caption, ColorSlate, 26f);
            tuple.btn.onClick.AddListener(() =>
            {
                ResolveScope()?.TrySelectPath(branchIndex);
                ClearUiSelection();
                RefreshUi();
            });
            return tuple;
        }

        private void HandleAlertAction()
        {
            ScopeController sc = ResolveScope();
            if (sc == null) return;
            InstrumentKit kit = sc.GetComponent<InstrumentKit>();
            BasketController basket = sc.GetComponent<BasketController>();
            if (kit != null && kit.guidewire != null && kit.guidewire.IsModeActive)
            {
                kit.guidewire.SetMode(false);
            }
            else if (basket != null && basket.HeldCount > 0)
            {
                basket.ReleaseAllHeld();
            }
            else if (!sc.inputEnabled)
            {
                sc.inputEnabled = true;
            }
            ClearUiSelection();
            RefreshUi();
        }

        private void RefreshUi()
        {
            if (!builtUi) return;

            ScopeController sc = ResolveScope();
            LaserMachine laser = sc != null ? sc.GetComponent<LaserMachine>() : ResolveLaser();
            BasketController basket = sc != null ? sc.GetComponent<BasketController>() : null;
            InstrumentKit kit = sc != null ? sc.GetComponent<InstrumentKit>() : null;
            FluidSimulationManager fluid = sc != null ? sc.GetComponent<FluidSimulationManager>() : null;
            FragmentManager fm = FragmentManager.Existing ?? FindFirstObjectByType<FragmentManager>();
            EndoscopeCameraRig rig = ResolveRig();
            boundLaser = laser;

            if (rig != null)
            {
                if (lightToggleImg != null) lightToggleImg.color = rig.LightEnabled ? ColorGreen : ColorSlate;
                if (lightToggleLabel != null) lightToggleLabel.text = rig.LightEnabled ? "Light: ON" : "Light: OFF";
                if (fxToggleImg != null) fxToggleImg.color = rig.EffectsEnabled ? ColorBlue : ColorSlate;
                if (fxToggleLabel != null) fxToggleLabel.text = rig.EffectsEnabled ? "FX: ON (G)" : "FX: OFF (G)";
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
                if (stoneTelemetryText != null) stoneTelemetryText.text = "Load a study with centerlines.json to simulate.";
                if (scopeBasketTelemetryText != null) scopeBasketTelemetryText.text = "Scope: inactive";
                return;
            }

            // Update alert banner cleanly so the user never feels mysteriously "stuck"
            string alertMsg = null;
            string alertBtnTxt = null;
            if (kit != null && kit.guidewire != null && kit.guidewire.IsModeActive)
            {
                alertMsg = "GUIDEWIRE MODE ACTIVE: W/S moves the guidewire instead of the scope.";
                alertBtnTxt = "Exit GW -> Return to Scope (K)";
            }
            else if (basket != null && basket.HasOversizedHeld)
            {
                alertMsg = $"WITHDRAWAL LOCKED: Gripped piece ({basket.LargestHeldSizeM * 1000f:F1} mm) > sheath cap ({basket.maxExtractableSizeM * 1000f:F1} mm). Release & laser smaller, or deploy Access Sheath (H).";
                alertBtnTxt = "Release Held Pieces (R)";
            }
            else if (!sc.inputEnabled)
            {
                alertMsg = "Scope keyboard input is currently paused.";
                alertBtnTxt = "Restore Scope Input";
            }
            else if (sc.InContact)
            {
                alertMsg = "Scope tip touching wall/stone: press C to straighten tip or adjust arrows/S.";
            }
            else if (laser != null && !string.IsNullOrEmpty(laser.BlockReason))
            {
                alertMsg = "Laser: " + laser.BlockReason;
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

            // Path highlight
            int ab = sc.ActiveBranch;
            if (trunkBtnImg != null) trunkBtnImg.color = ab < 0 ? ColorBlue : ColorSlate;
            if (upperBtnImg != null) upperBtnImg.color = ab == 0 ? ColorBlue : ColorSlate;
            if (midBtnImg != null) midBtnImg.color = ab == 1 ? ColorBlue : ColorSlate;
            if (lowBtnImg != null) lowBtnImg.color = ab == 2 ? ColorBlue : ColorSlate;

            if (channelSwapBtnImg != null && basket != null)
            {
                channelSwapBtnImg.color = basket.IsBasketActive ? ColorGreen : ColorBlue;
                if (channelSwapBtnLabel != null)
                {
                    channelSwapBtnLabel.text = basket.IsBasketActive ? "Tool: BASKET (B -> Laser)" : "Tool: LASER (B -> Basket)";
                }
            }

            if (laser != null)
            {
                readyButton.interactable = laser.fibreInChannel;
                readyButtonText.text = !laser.fibreInChannel
                    ? "LASER: STOWED (Press B to load fibre)"
                    : (laser.IsFiring ? "LASER: FIRING" : (laser.IsReady ? "LASER: READY (F or Click to fire | L off)" : "LASER: STANDBY (Click or L to arm)"));
                readyButtonImage.color = !laser.fibreInChannel
                    ? ColorSlate
                    : (laser.IsFiring ? ColorRed : (laser.IsReady ? ColorGreen : ColorSlate));

                RebuildProfileButtonsIfNeeded(laser);
                RebuildFibreButtonsIfNeeded(laser);
                UpdateSlidersFromLaser(laser);

                LaserProfile pr = laser.Profile;
                float limitW = pr != null ? pr.maxAveragePowerW : 0f;
                string target = laser.TargetCollider == null
                    ? "none"
                    : $"{laser.TargetCollider.name} ({laser.TargetDistance * 1000f:F1} mm, {(laser.TargetInRange ? "IN RANGE" : "too far >2mm")})";

                laserTelemetryText.text =
                    $"Power: {laser.settings.AveragePowerW:F1}W (cap {limitW:F0}W) | Fibre: {laser.FibreVisibleLength * 1000f:F1}mm (E/Q)\n" +
                    $"Target: {target}\n" +
                    $"Pulses: {laser.TotalPulses} | Stone: {laser.EnergyOnStoneJ:F1}J / {laser.TotalEnergyJ:F1}J";
            }

            if (fm != null)
            {
                stoneTelemetryText.text =
                    $"Fragments: {fm.FragmentCount} (Bodies {fm.Bodies.Count}) | Init {fm.InitialVolumeMm3:F1}mm3\n" +
                    $"Resid: {fm.ResidualVolumeMm3:F1} | Dust: {fm.DustVolumeMm3:F1} | Retr: {fm.RetrievedVolumeMm3:F1} mm3";
            }

            if (basket != null)
            {
                if (releaseHeldBtn != null) releaseHeldBtn.interactable = basket.HeldCount > 0;
                string diag = string.IsNullOrEmpty(basket.NearestDiagnostic) ? "none nearby" : basket.NearestDiagnostic.Replace("\n", " ");
                scopeBasketTelemetryText.text =
                    $"Channel: {(basket.IsBasketActive ? "BASKET" : "Laser")} | Max extract: {basket.maxExtractableSizeM * 1000f:F1} mm\n" +
                    $"Ext {basket.Extension * 1000f:F1}mm | Open {basket.Openness:F2}/{basket.OpenLimit:F2} | In: {basket.InsideCount} | Held: {basket.HeldCount} | Retr: {basket.RetrievedCount}\n" +
                    $"Nearest: {diag}";
            }

            if (kit != null && accessoriesTelemetryText != null)
            {
                bool gwOn = kit.guidewire != null && kit.guidewire.IsPlaced;
                bool gwMode = kit.guidewire != null && kit.guidewire.IsModeActive;
                bool shOn = kit.accessSheath != null && kit.accessSheath.IsPlaced;
                bool stOn = kit.djStent != null && kit.djStent.IsPlaced;
                bool pOn = kit.irrigation != null && kit.irrigation.IsPumpOn;
                if (gwBtnImage != null) gwBtnImage.color = gwMode ? ColorGreen : (gwOn ? ColorBlue : ColorSlate);
                if (sheathBtnImage != null) sheathBtnImage.color = shOn ? ColorBlue : ColorSlate;
                if (stentBtnImage != null) stentBtnImage.color = stOn ? ColorBlue : ColorSlate;
                if (pumpBtnImage != null) pumpBtnImage.color = pOn ? ColorGreen : ColorSlate;

                float gwCm = kit.guidewire != null ? kit.guidewire.Depth * 100f : 0f;
                float pres = kit.irrigation != null ? kit.irrigation.PumpPressureCmH2O : 0f;
                string fluidLine = fluid == null ? ""
                    : $" | Sim Pir {fluid.IntrarenalPressureMmHg:F1}mmHg, Flow {fluid.OutflowMlMin:F1}mL/m, dT +{fluid.FluidTemperatureRiseK:F1}K, Vis {fluid.OpticalVisibility * 100f:F0}%";
                accessoriesTelemetryText.text =
                    $"Depth {sc.Depth * 100f:F1}/{sc.MaxDepth * 100f:F1}cm | GW {(gwOn ? $"{gwCm:F1}cm" : "out")} | Pump {(pOn ? $"{pres:F0}cmH2O" : "OFF")}{fluidLine}";
            }
        }

        private void RebuildProfileButtonsIfNeeded(LaserMachine laser)
        {
            int count = laser.profiles != null ? laser.profiles.Count : 0;
            if (count != lastProfileCount)
            {
                lastProfileCount = count;
                profileButtons.Clear();
                for (int i = profileButtonsRow.childCount - 1; i >= 0; i--)
                {
                    Destroy(profileButtonsRow.GetChild(i).gameObject);
                }

                for (int i = 0; i < count; i++)
                {
                    LaserProfile pr = laser.profiles[i];
                    if (pr == null) continue;
                    int idx = i;
                    (Button btn, Image img, _) = AddButton(profileButtonsRow, $"Profile_{i}", pr.displayName, ColorSlate, 26f);
                    btn.onClick.AddListener(() =>
                    {
                        LaserMachine l = ResolveLaser();
                        if (l != null) { l.SelectProfile(idx); ClearUiSelection(); RefreshUi(); }
                    });
                    profileButtons.Add((btn, img, idx));
                }
            }

            lastProfileIndex = laser.profileIndex;
            foreach (var entry in profileButtons)
            {
                entry.btn.interactable = !laser.IsFiring;
                entry.img.color = entry.index == lastProfileIndex ? ColorBlue : ColorSlate;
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
                for (int i = fibreButtonsRow.childCount - 1; i >= 0; i--)
                {
                    Destroy(fibreButtonsRow.GetChild(i).gameObject);
                }
                for (int i = 0; i < count; i++)
                {
                    float um = diams[i];
                    (Button btn, Image img, _) = AddButton(fibreButtonsRow, $"Fibre_{um:F0}", $"{um:F0} um", ColorSlate, 26f);
                    btn.onClick.AddListener(() =>
                    {
                        LaserMachine l = ResolveLaser();
                        if (l != null) { l.SetFibreDiameterUm(um); ClearUiSelection(); RefreshUi(); }
                    });
                    fibreButtons.Add((btn, img, um));
                }
            }

            foreach (var entry in fibreButtons)
            {
                entry.btn.interactable = !laser.IsFiring;
                entry.img.color = Mathf.Approximately(entry.diameterUm, laser.settings.fibreDiameterUm) ? ColorBlue : ColorSlate;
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
                energyLabel.text = $"Pulse energy: {laser.settings.energyJ:F2} J";

                float fmax = Mathf.Max(pr.minFrequencyHz + 0.01f, LaserMath.MaxFrequencyHz(pr, laser.settings.energyJ));
                frequencySlider.interactable = editable;
                frequencySlider.minValue = pr.minFrequencyHz;
                frequencySlider.maxValue = fmax;
                frequencySlider.SetValueWithoutNotify(Mathf.Clamp(laser.settings.frequencyHz, pr.minFrequencyHz, fmax));
                frequencyLabel.text = $"Frequency: {laser.settings.frequencyHz:F0} Hz (max {fmax:F0})";

                durationSlider.interactable = editable;
                durationSlider.minValue = pr.minPulseDurationUs;
                durationSlider.maxValue = pr.maxPulseDurationUs;
                durationSlider.SetValueWithoutNotify(laser.settings.pulseDurationUs);
                durationLabel.text = $"Duration: {laser.settings.pulseDurationUs:F0} us";
            }
            finally
            {
                suppressSliderCallbacks = false;
            }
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
            go.GetComponent<Image>().color = bgColor;
            var vlg = go.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(8, 8, 6, 6);
            vlg.spacing = 5f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
            return go.GetComponent<RectTransform>();
        }

        private TMP_Text AddTextRow(Transform parent, string name, string text, float fontSize, FontStyles style, Color color)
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

        private (Button btn, Image img, TMP_Text label) AddButton(Transform parent, string name, string caption, Color bgColor, float height)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = bgColor;
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            go.GetComponent<LayoutElement>().preferredHeight = height;

            var lblGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            lblGo.transform.SetParent(go.transform, false);
            var rt = lblGo.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(4f, 1f);
            rt.offsetMax = new Vector2(-4f, -1f);
            var tmp = lblGo.GetComponent<TextMeshProUGUI>();
            tmp.text = caption;
            tmp.fontSize = 12f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = Color.white;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            return (btn, img, tmp);
        }

        private (TMP_Text label, Slider slider) AddSliderRow(Transform parent, string name, string caption, float min, float max, Action<float> onChanged)
        {
            TMP_Text lbl = AddTextRow(parent, name + "Label", caption, 12f, FontStyles.Normal, Color.white);

            var sliderGo = new GameObject(name + "Slider", typeof(RectTransform), typeof(Slider), typeof(LayoutElement));
            sliderGo.transform.SetParent(parent, false);
            sliderGo.GetComponent<LayoutElement>().preferredHeight = 18f;

            var bgGo = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bgGo.transform.SetParent(sliderGo.transform, false);
            var bgRt = bgGo.GetComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.35f);
            bgRt.anchorMax = new Vector2(1f, 0.65f);
            bgRt.offsetMin = Vector2.zero;
            bgRt.offsetMax = Vector2.zero;
            bgGo.GetComponent<Image>().color = new Color(0.18f, 0.24f, 0.38f, 1f);

            var fillAreaGo = new GameObject("Fill Area", typeof(RectTransform));
            fillAreaGo.transform.SetParent(sliderGo.transform, false);
            var faRt = fillAreaGo.GetComponent<RectTransform>();
            faRt.anchorMin = new Vector2(0f, 0.35f);
            faRt.anchorMax = new Vector2(1f, 0.65f);
            faRt.offsetMin = new Vector2(4f, 0f);
            faRt.offsetMax = new Vector2(-4f, 0f);

            var fillGo = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fillGo.transform.SetParent(fillAreaGo.transform, false);
            var fillRt = fillGo.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;
            fillGo.GetComponent<Image>().color = ColorCyan;

            var handleAreaGo = new GameObject("Handle Slide Area", typeof(RectTransform));
            handleAreaGo.transform.SetParent(sliderGo.transform, false);
            var haRt = handleAreaGo.GetComponent<RectTransform>();
            haRt.anchorMin = Vector2.zero;
            haRt.anchorMax = Vector2.one;
            haRt.offsetMin = new Vector2(8f, 0f);
            haRt.offsetMax = new Vector2(-8f, 0f);

            var handleGo = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handleGo.transform.SetParent(handleAreaGo.transform, false);
            var hRt = handleGo.GetComponent<RectTransform>();
            hRt.sizeDelta = new Vector2(14f, 14f);
            var hImg = handleGo.GetComponent<Image>();
            hImg.sprite = whiteSprite;
            hImg.color = Color.white;

            var slider = sliderGo.GetComponent<Slider>();
            slider.fillRect = fillRt;
            slider.handleRect = hRt;
            slider.targetGraphic = hImg;
            slider.direction = Slider.Direction.LeftToRight;
            slider.minValue = min;
            slider.maxValue = max;
            slider.onValueChanged.AddListener(v => onChanged?.Invoke(v));

            return (lbl, slider);
        }
    }
}
