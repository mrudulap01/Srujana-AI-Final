using System;
using System.Collections.Generic;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Basket;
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
    /// Collapsible non-overlapping uGUI control & telemetry panel for LaserMachine,
    /// FragmentManager, BasketController, and ScopeController inside SurgicalEnvironment.
    /// Calls Member 4's public simulation APIs without modifying Assets/Scripts/Simulation.
    /// </summary>
    public class SimulationControlPanel : MonoBehaviour
    {
        [SerializeField] private PackageScopeAnatomy scopeAnatomy;
        [SerializeField] private GameObject panelRoot;
        [SerializeField] private Button toggleButton;
        [SerializeField] private TMP_Text toggleButtonText;
        [SerializeField] private RectTransform contentRoot;
        [SerializeField] private bool startExpanded = true;

        private static readonly Color ColorCard = new Color(0.067f, 0.110f, 0.239f, 0.94f);
        private static readonly Color ColorSection = new Color(0.090f, 0.145f, 0.300f, 0.95f);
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

        private LaserMachine boundLaser;
        private int lastProfileCount = -1;
        private int lastProfileIndex = -1;
        private int lastFibreCount = -1;

        // UI controls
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
        private TMP_Text laserBlockText;
        private TMP_Text stoneTelemetryText;
        private TMP_Text scopeBasketTelemetryText;
        private TMP_Text accessoriesTelemetryText;
        private Image gwBtnImage, sheathBtnImage, stentBtnImage, pumpBtnImage;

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
                toggleButtonText.text = expanded ? "Hide Sim Panel (P)" : "Laser & Sim Panel (P)";
            }
            if (expanded)
            {
                nextRefreshTime = 0f;
                RefreshUi();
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
            if (sc != null)
            {
                return sc.GetComponent<LaserMachine>();
            }
            return FindFirstObjectByType<LaserMachine>();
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

            // Clear any stale runtime children before building.
            for (int i = contentRoot.childCount - 1; i >= 0; i--)
            {
                Destroy(contentRoot.GetChild(i).gameObject);
            }

            // Header
            AddTextRow(contentRoot, "Header", "LASER & SIMULATION CONTROLS (UNCALIBRATED)", 16f, FontStyles.Bold, ColorCyan);

            // Section 1: Laser Machine
            RectTransform laserBox = AddSectionBox(contentRoot, "LaserSection");
            AddTextRow(laserBox, "LaserTitle", "1. Laser Machine", 15f, FontStyles.Bold, Color.white);

            (readyButton, readyButtonImage, readyButtonText) = AddButton(laserBox, "ReadyButton", "LASER: STANDBY (Click or L)", ColorSlate, 34f);
            readyButton.onClick.AddListener(() =>
            {
                LaserMachine l = ResolveLaser();
                if (l != null)
                {
                    l.SetReady(!l.IsReady);
                    RefreshUi();
                }
            });

            AddTextRow(laserBox, "ProfileLabel", "Laser Profile:", 13f, FontStyles.Normal, Color.white);
            profileButtonsRow = AddHorizontalRow(laserBox, "ProfileButtonsRow", 30f);

            (energyLabel, energySlider) = AddSliderRow(laserBox, "Energy", "Pulse energy: 0.80 J", 0.05f, 6f, val =>
            {
                if (suppressSliderCallbacks) return;
                LaserMachine l = ResolveLaser();
                if (l != null)
                {
                    l.SetEnergy(Mathf.Round(val * 20f) / 20f);
                    RefreshUi();
                }
            });

            (frequencyLabel, frequencySlider) = AddSliderRow(laserBox, "Frequency", "Frequency: 10 Hz", 1f, 80f, val =>
            {
                if (suppressSliderCallbacks) return;
                LaserMachine l = ResolveLaser();
                if (l != null)
                {
                    l.SetFrequency(Mathf.Round(val));
                    RefreshUi();
                }
            });

            (durationLabel, durationSlider) = AddSliderRow(laserBox, "Duration", "Pulse duration: 350 us", 150f, 1200f, val =>
            {
                if (suppressSliderCallbacks) return;
                LaserMachine l = ResolveLaser();
                if (l != null)
                {
                    l.SetPulseDurationUs(Mathf.Round(val / 10f) * 10f);
                    RefreshUi();
                }
            });

            AddTextRow(laserBox, "FibreLabel", "Fibre core diameter (um):", 13f, FontStyles.Normal, Color.white);
            fibreButtonsRow = AddHorizontalRow(laserBox, "FibreButtonsRow", 28f);

            laserTelemetryText = AddTextRow(laserBox, "LaserTelemetry", "Laser telemetry pending...", 13f, FontStyles.Normal, Color.white);
            laserBlockText = AddTextRow(laserBox, "LaserBlock", "", 13f, FontStyles.Bold, ColorAmber);

            // Section 2: Stone & Fragmentation
            RectTransform stoneBox = AddSectionBox(contentRoot, "StoneSection");
            AddTextRow(stoneBox, "StoneTitle", "2. Stone & Fragmentation", 15f, FontStyles.Bold, Color.white);
            stoneTelemetryText = AddTextRow(stoneBox, "StoneTelemetry", "Waiting for FragmentManager...", 13f, FontStyles.Normal, Color.white);

            // Section 3: Scope & Basket
            RectTransform basketBox = AddSectionBox(contentRoot, "BasketSection");
            AddTextRow(basketBox, "BasketTitle", "3. Scope & Retrieval Basket", 15f, FontStyles.Bold, Color.white);
            scopeBasketTelemetryText = AddTextRow(basketBox, "ScopeBasketTelemetry", "Waiting for Scope...", 13f, FontStyles.Normal, Color.white);

            // Section 4: Accessories & Irrigation
            RectTransform accBox = AddSectionBox(contentRoot, "AccessoriesSection");
            AddTextRow(accBox, "AccTitle", "4. Accessories & Irrigation (simulated)", 15f, FontStyles.Bold, Color.white);
            Transform accRow = AddHorizontalRow(accBox, "AccRow1", 28f);
            (Button gwBtn, Image gwImg, _) = AddButton(accRow, "GwBtn", "GW (K)", ColorSlate, 28f);
            gwBtnImage = gwImg;
            gwBtn.onClick.AddListener(() => { var k = ResolveScope()?.GetComponent<InstrumentKit>(); k?.guidewire?.ToggleMode(); RefreshUi(); });
            (Button shBtn, Image shImg, _) = AddButton(accRow, "ShBtn", "Sheath (H)", ColorSlate, 28f);
            sheathBtnImage = shImg;
            shBtn.onClick.AddListener(() => { var k = ResolveScope()?.GetComponent<InstrumentKit>(); k?.accessSheath?.Toggle(); RefreshUi(); });
            (Button stBtn, Image stImg, _) = AddButton(accRow, "StBtn", "Stent (J)", ColorSlate, 28f);
            stentBtnImage = stImg;
            stBtn.onClick.AddListener(() => { var k = ResolveScope()?.GetComponent<InstrumentKit>(); k?.djStent?.Toggle(); RefreshUi(); });

            Transform irrRow = AddHorizontalRow(accBox, "IrrRow", 28f);
            (Button pmpBtn, Image pmpImg, _) = AddButton(irrRow, "PumpBtn", "Pump (I)", ColorSlate, 28f);
            pumpBtnImage = pmpImg;
            pmpBtn.onClick.AddListener(() => { var k = ResolveScope()?.GetComponent<InstrumentKit>(); k?.irrigation?.TogglePump(); RefreshUi(); });
            (Button dnBtn, _, _) = AddButton(irrRow, "PresDnBtn", "- Pres [", ColorSlate, 28f);
            dnBtn.onClick.AddListener(() => { var k = ResolveScope()?.GetComponent<InstrumentKit>(); k?.irrigation?.StepPressure(-1); RefreshUi(); });
            (Button upBtn, _, _) = AddButton(irrRow, "PresUpBtn", "+ Pres ]", ColorSlate, 28f);
            upBtn.onClick.AddListener(() => { var k = ResolveScope()?.GetComponent<InstrumentKit>(); k?.irrigation?.StepPressure(+1); RefreshUi(); });
            accessoriesTelemetryText = AddTextRow(accBox, "AccTelemetry", "Accessories idle.", 13f, FontStyles.Normal, Color.white);
        }

        private void RefreshUi()
        {
            if (!builtUi) return;

            ScopeController sc = ResolveScope();
            LaserMachine laser = sc != null ? sc.GetComponent<LaserMachine>() : ResolveLaser();
            BasketController basket = sc != null ? sc.GetComponent<BasketController>() : null;
            FragmentManager fm = FragmentManager.Existing ?? FindFirstObjectByType<FragmentManager>();
            boundLaser = laser;

            if (sc == null || !sc.gameObject.activeInHierarchy)
            {
                if (readyButton != null) readyButton.interactable = false;
                if (readyButtonText != null) readyButtonText.text = "LASER: STANDBY (No lumen loaded)";
                if (readyButtonImage != null) readyButtonImage.color = ColorSlate;
                if (laserTelemetryText != null)
                {
                    laserTelemetryText.text = "Load a patient package with centerlines.json to enable active laser, fragmentation, and basket controls.";
                }
                if (laserBlockText != null) laserBlockText.text = "";
                if (stoneTelemetryText != null) stoneTelemetryText.text = "Fragments: 0 | Bodies: 0";
                if (scopeBasketTelemetryText != null) scopeBasketTelemetryText.text = "Scope: inactive";
                return;
            }

            if (laser != null)
            {
                readyButton.interactable = laser.fibreInChannel;
                string stateLabel = !laser.fibreInChannel
                    ? "LASER: STOWED (Basket in channel - B)"
                    : (laser.IsFiring ? "LASER: FIRING" : (laser.IsReady ? "LASER: READY (Click or L)" : "LASER: STANDBY (Click or L)"));
                readyButtonText.text = stateLabel;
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
                    : $"{laser.TargetCollider.name}, gap {laser.TargetDistance * 1000f:F1} mm, {(laser.TargetInRange ? "IN RANGE" : "out of range")}";

                laserTelemetryText.text =
                    $"Avg power: {laser.settings.AveragePowerW:F1} W (limit {limitW:F0} W)\n" +
                    $"Fibre: cmd {laser.FibreExtension * 1000f:F1} mm | vis {laser.FibreVisibleLength * 1000f:F1} mm  (Q/E)\n" +
                    $"Target: {target}\n" +
                    $"Pulses: {laser.TotalPulses} | Active: {laser.TotalActiveSeconds:F1} s | Act: {laser.ActivationLog.Count}\n" +
                    $"Energy: {laser.TotalEnergyJ:F1} J total ({laser.EnergyOnStoneJ:F1} J stone / {laser.EnergyOnTissueJ:F1} J tissue)";

                laserBlockText.text = string.IsNullOrEmpty(laser.BlockReason) ? "" : ">> " + laser.BlockReason;
                laserBlockText.gameObject.SetActive(!string.IsNullOrEmpty(laser.BlockReason));
            }

            if (fm != null)
            {
                int bodyCount = fm.Bodies != null ? fm.Bodies.Count : 0;
                stoneTelemetryText.text =
                    $"Fragments created: {fm.FragmentCount}   Live bodies: {bodyCount}\n" +
                    $"Initial: {fm.InitialVolumeMm3:F2} mm3   Residual: {fm.ResidualVolumeMm3:F2} mm3\n" +
                    $"Dust: {fm.DustVolumeMm3:F2} mm3   Retrieved: {fm.RetrievedVolumeMm3:F2} mm3";
            }
            else
            {
                stoneTelemetryText.text = "FragmentManager not present.";
            }

            string scopeLine =
                $"Path: {sc.ActivePathName} | Depth {sc.Depth * 100f:F1} / {sc.MaxDepth * 100f:F1} cm | Bend {sc.Articulation:F0} deg\n" +
                $"Contacts: {sc.ContactCount}{(sc.InContact ? " [TOUCHING]" : "")}";

            if (basket != null)
            {
                string basketLine = !basket.IsBasketActive
                    ? $"Basket: stowed (press B to swap) | Retrieved: {basket.RetrievedCount} pcs ({basket.RetrievedVolumeMm3:F2} mm3)"
                    : $"Basket: ACTIVE | Ext {basket.Extension * 1000f:F1} mm | Open {basket.Openness:F2} (limit {basket.OpenLimit:F2})\n" +
                      $"Inside cage: {basket.InsideCount} | Held: {basket.HeldCount} | Retrieved: {basket.RetrievedCount} pcs ({basket.RetrievedVolumeMm3:F2} mm3)\n" +
                      "B swap | E/Q extend | R open | F close & grip";
                scopeBasketTelemetryText.text = scopeLine + "\n" + basketLine;
            }
            else
            {
                scopeBasketTelemetryText.text = scopeLine;
            }

            InstrumentKit kit = sc.GetComponent<InstrumentKit>();
            if (accessoriesTelemetryText != null)
            {
                if (kit == null)
                {
                    accessoriesTelemetryText.text = "InstrumentKit not attached.";
                }
                else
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
                    float shCm = kit.accessSheath != null ? kit.accessSheath.PlacedDepthM * 100f : 0f;
                    float pres = kit.irrigation != null ? kit.irrigation.PumpPressureCmH2O : 0f;
                    FluidSimulationManager fluid = sc.GetComponent<FluidSimulationManager>();
                    string fluidLine = fluid == null ? ""
                        : $"\nFluid (sim): Pir {fluid.IntrarenalPressureMmHg:F1} mmHg{(fluid.IsPressureWarningActive ? " [HIGH P]" : "")} | Flow {fluid.OutflowMlMin:F1} mL/min | dT +{fluid.FluidTemperatureRiseK:F2} K{(fluid.IsTemperatureWarningActive ? " [HIGH T]" : "")} | Vis {fluid.OpticalVisibility * 100f:F0}%";
                    accessoriesTelemetryText.text =
                        $"Guidewire: {(gwOn ? $"{gwCm:F1} cm" : "out")}{(gwMode ? " [ACTIVE]" : "")} | Sheath: {(shOn ? $"{shCm:F1} cm" : "out")}\n" +
                        $"DJ Stent: {(stOn ? "PLACED" : "none")} | Pump: {(pOn ? "ON" : "OFF")} @ {pres:F0} cmH2O (simulated){fluidLine}";
                }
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
                    (Button btn, Image img, _) = AddButton(profileButtonsRow, $"Profile_{i}", pr.displayName, ColorSlate, 30f);
                    btn.onClick.AddListener(() =>
                    {
                        LaserMachine l = ResolveLaser();
                        if (l != null)
                        {
                            l.SelectProfile(idx);
                            RefreshUi();
                        }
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
                    (Button btn, Image img, _) = AddButton(fibreButtonsRow, $"Fibre_{um:F0}", $"{um:F0}", ColorSlate, 28f);
                    btn.onClick.AddListener(() =>
                    {
                        LaserMachine l = ResolveLaser();
                        if (l != null)
                        {
                            l.SetFibreDiameterUm(um);
                            RefreshUi();
                        }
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
                frequencyLabel.text = $"Frequency: {laser.settings.frequencyHz:F0} Hz (max {fmax:F0} Hz)";

                durationSlider.interactable = editable;
                durationSlider.minValue = pr.minPulseDurationUs;
                durationSlider.maxValue = pr.maxPulseDurationUs;
                durationSlider.SetValueWithoutNotify(laser.settings.pulseDurationUs);
                durationLabel.text = $"Pulse duration: {laser.settings.pulseDurationUs:F0} us";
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

        private RectTransform AddSectionBox(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = ColorSection;
            var vlg = go.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(10, 10, 8, 8);
            vlg.spacing = 6f;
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
            hlg.spacing = 6f;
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
            rt.offsetMin = new Vector2(6f, 2f);
            rt.offsetMax = new Vector2(-6f, -2f);
            var tmp = lblGo.GetComponent<TextMeshProUGUI>();
            tmp.text = caption;
            tmp.fontSize = 13f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = Color.white;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            return (btn, img, tmp);
        }

        private (TMP_Text label, Slider slider) AddSliderRow(Transform parent, string name, string caption, float min, float max, Action<float> onChanged)
        {
            TMP_Text lbl = AddTextRow(parent, name + "Label", caption, 13f, FontStyles.Normal, Color.white);

            var sliderGo = new GameObject(name + "Slider", typeof(RectTransform), typeof(Slider), typeof(LayoutElement));
            sliderGo.transform.SetParent(parent, false);
            sliderGo.GetComponent<LayoutElement>().preferredHeight = 20f;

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
            hRt.sizeDelta = new Vector2(16f, 16f);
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
