using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using SurgiTwin.Simulation.Instruments;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace SurgiTwin.Simulation.Laser
{
    /// <summary>
    /// Simulated laser machine + fibre, mounted on the scope.
    ///   L = READY / STANDBY      E / Q = extend / retract fibre (Shift = fine)
    ///   Left Mouse or F = fire (hold)
    /// Step 6 only DELIVERS pulses and logs them. Stone damage is added in the next steps.
    /// </summary>
    [RequireComponent(typeof(ScopeController))]
    public class LaserMachine : MonoBehaviour
    {
        [Header("References (filled automatically)")]
        public ScopeController scope;
        public LineRenderer fibreLine;
        public LineRenderer beamLine;

        [Header("Machine")]
        public List<LaserProfile> profiles = new List<LaserProfile>();
        public int profileIndex;
        public LaserSettings settings = new LaserSettings();

        [Header("Fibre / working channel")]
        public Vector3 channelOffset = new Vector3(0.0006f, -0.0006f, 0f);  // channel exit, local to Tip
        public float fibreMaxExtension = 0.012f;    // 12 mm beyond the tip
        public float fibreMinVisible = 0.002f;      // must stick out this far to be allowed to fire
        public float fibreSpeed = 0.008f;           // metres per second
        public float startExtension = 0f;
        [Tooltip("Laser only acts on a target closer than this (placeholder, not calibrated).")]
        public float effectiveRange = 0.002f;
        public LayerMask targetMask;

        [Header("Keys")]
        public Key readyKey = Key.L;
        public Key fireKey = Key.F;
        public Key extendKey = Key.E;
        public Key retractKey = Key.Q;

        [Header("Misc")]
        public bool inputEnabled = true;
        public bool fibreInChannel = true;      // false while the basket occupies the working channel
        public bool showPanel = true;
        public bool logToConsole = true;
        public int maxPulsesPerFrame = 100;

        // ---- events (used by stone damage, the event recorder and Member 3's UI) ----
        public event Action<LaserActivationRecord> ActivationStarted;
        public event Action<LaserActivationRecord> ActivationEnded;
        public event Action<LaserPulseBatch> PulsesDelivered;
        public event Action SettingsChanged;

        // ---- state ----
        public bool IsReady { get; private set; }
        public bool IsFiring { get; private set; }
        public float FibreExtension { get; private set; }
        public float FibreVisibleLength { get; private set; }
        public Vector3 FibreTipPosition { get; private set; }
        public Vector3 FibreDirection { get; private set; }
        public Collider TargetCollider { get; private set; }
        public float TargetDistance { get; private set; }
        public string BlockReason { get; private set; }
        public int TotalPulses { get; private set; }
        public float TotalEnergyJ { get; private set; }
        public float EnergyOnStoneJ { get; private set; }
        public float EnergyOnTissueJ { get; private set; }
        public float TotalActiveSeconds { get; private set; }
        public IReadOnlyList<LaserActivationRecord> ActivationLog { get { return log; } }

        public bool TargetInRange { get { return TargetCollider != null && TargetDistance <= effectiveRange; } }
        public LaserProfile Profile
        {
            get
            {
                if (profiles == null || profiles.Count == 0) return null;
                return profiles[Mathf.Clamp(profileIndex, 0, profiles.Count - 1)];
            }
        }

        readonly List<LaserActivationRecord> log = new List<LaserActivationRecord>();
        LaserActivationRecord current;
        float pulseAcc;
        int pulsesThisFrame;
        int stoneLayer = -1, anatomyLayer = -1, fragmentLayer = -1;
        int pendingProfile = -1;
        bool mouseFireAllowed;
        Rect panelRect;
        Material lineMat;

        // ------------------------------------------------------------------
        void Awake()
        {
            if (scope == null) scope = GetComponent<ScopeController>();
            stoneLayer = LayerMask.NameToLayer("Stone");
            anatomyLayer = LayerMask.NameToLayer("Anatomy");
            fragmentLayer = LayerMask.NameToLayer("Fragment");
            if (targetMask.value == 0) targetMask = LayerMask.GetMask("Anatomy", "Stone");

            EnsureProfiles();
            profileIndex = Mathf.Clamp(profileIndex, 0, profiles.Count - 1);
            if (settings.energyJ <= 0f) ApplyProfileDefaults();

            FibreExtension = Mathf.Clamp(startExtension, 0f, fibreMaxExtension);
            BlockReason = "";
            TargetDistance = float.PositiveInfinity;
            fibreLine = EnsureLine(fibreLine, "LaserFibre");
            beamLine = EnsureLine(beamLine, "LaserBeam");
        }

        void OnDisable()
        {
            if (IsFiring) EndActivation();
        }

        void OnDestroy()
        {
            if (lineMat != null) Destroy(lineMat);
        }

        void LateUpdate()
        {
            if (scope == null || scope.tip == null) return;

            if (pendingProfile >= 0) { SelectProfile(pendingProfile); pendingProfile = -1; }
            if (!fibreInChannel)
            {   // the basket is in the working channel: the fibre is withdrawn
                if (IsFiring) EndActivation();
                FibreVisibleLength = 0f;
                FibreTipPosition = scope.tip.TransformPoint(channelOffset);
                FibreDirection = scope.tip.forward;
                TargetCollider = null;
                TargetDistance = float.PositiveInfinity;
                BlockReason = "";
                pulsesThisFrame = 0;
                mouseFireAllowed = false;
                if (fibreLine != null) fibreLine.enabled = false;
                if (beamLine != null) beamLine.enabled = false;
                return;
            }

            float dt = Time.deltaTime;
            pulsesThisFrame = 0;

            bool wantFire = ReadInput(dt);
            UpdateFibreAndTarget();
            UpdateFiring(wantFire, dt);
            UpdateVisuals();
        }

        // ------------------------------------------------------------------
        // Input
        // ------------------------------------------------------------------
        bool ReadInput(float dt)
        {
            bool want = false;
            Keyboard kb = Keyboard.current;
            Mouse mouse = Mouse.current;

            if (!inputEnabled) { mouseFireAllowed = false; return false; }

            if (kb != null)
            {
                if (kb[readyKey].wasPressedThisFrame) SetReady(!IsReady);

                float ext = 0f;
                if (kb[extendKey].isPressed) ext += 1f;
                if (kb[retractKey].isPressed) ext -= 1f;
                if (ext != 0f)
                {
                    float mult = kb[scope.fineKey].isPressed ? 0.25f : 1f;
                    FibreExtension = Mathf.Clamp(FibreExtension + ext * fibreSpeed * mult * dt, 0f, fibreMaxExtension);
                }
                if (kb[fireKey].isPressed) want = true;
            }

            if (mouse != null)
            {
                // A click that starts on the settings panel must never fire the laser.
                if (mouse.leftButton.wasPressedThisFrame) mouseFireAllowed = !PointerOverPanel(mouse);
                if (!mouse.leftButton.isPressed) mouseFireAllowed = false;
                if (mouse.leftButton.isPressed && mouseFireAllowed) want = true;
            }
            return want;
        }

        bool PointerOverPanel(Mouse m)
        {
            if (!showPanel) return false;
            Vector2 p = m.position.ReadValue();
            return panelRect.Contains(new Vector2(p.x, Screen.height - p.y));
        }

        // ------------------------------------------------------------------
        // Fibre geometry and target
        // ------------------------------------------------------------------
        void UpdateFibreAndTarget()
        {
            Transform tip = scope.tip;
            Vector3 origin = tip.TransformPoint(channelOffset);
            Vector3 dir = tip.forward;

            float reach = FibreExtension + effectiveRange + 0.002f;
            RaycastHit hit;
            bool any = Physics.Raycast(origin, dir, out hit, reach, targetMask, QueryTriggerInteraction.Ignore);

            float visible = FibreExtension;
            TargetCollider = null;
            TargetDistance = float.PositiveInfinity;

            if (any)
            {
                TargetCollider = hit.collider;
                if (hit.distance < FibreExtension)
                {   // the fibre is pushing against something: it cannot go further
                    visible = Mathf.Max(0f, hit.distance - 0.00005f);
                    TargetDistance = 0f;
                    FibreExtension = visible;   // no "wind-up" while pushing
                }
                else
                {
                    TargetDistance = hit.distance - FibreExtension;
                }
            }

            FibreVisibleLength = visible;
            FibreDirection = dir;
            FibreTipPosition = origin + dir * visible;
        }

        // ------------------------------------------------------------------
        // Firing
        // ------------------------------------------------------------------
        void UpdateFiring(bool want, float dt)
        {
            BlockReason = "";
            if (want)
            {
                if (!IsReady) BlockReason = "Laser is in STANDBY - press L to make it READY";
                else if (!scope.isActive) BlockReason = "Instrument is not active";
                else if (FibreVisibleLength < fibreMinVisible)
                    BlockReason = "Fibre not visible - extend it with E (needs " + (fibreMinVisible * 1000f).ToString("F0") + " mm)";
            }

            bool fire = want && BlockReason.Length == 0;
            if (fire && !IsFiring) BeginActivation();
            else if (!fire && IsFiring) EndActivation();

            if (IsFiring)
            {
                TotalActiveSeconds += dt;
                EmitPulses(dt);
            }
        }

        void BeginActivation()
        {
            current = new LaserActivationRecord
            {
                index = log.Count + 1,
                startTime = Time.time,
                endTime = Time.time,
                profileName = Profile != null ? Profile.displayName : "none",
                energyPerPulseJ = settings.energyJ,
                frequencyHz = settings.frequencyHz,
                pulseDurationUs = settings.pulseDurationUs,
                fibreDiameterUm = settings.fibreDiameterUm,
                fibrePosStart = FibreTipPosition,
                fibrePosEnd = FibreTipPosition,
                firstTarget = ""
            };
            log.Add(current);
            pulseAcc = 1f;          // first pulse fires immediately
            IsFiring = true;

            var handler = ActivationStarted;
            if (handler != null) handler(current);
        }

        void EmitPulses(float dt)
        {
            pulseAcc += settings.frequencyHz * dt;
            int due = Mathf.FloorToInt(pulseAcc);
            pulseAcc -= due;
            int n = Mathf.Min(due, Mathf.Max(1, maxPulsesPerFrame));

            current.endTime = Time.time;
            current.fibrePosEnd = FibreTipPosition;
            if (n <= 0) return;

            bool inRange = TargetInRange;
            int layer = inRange ? TargetCollider.gameObject.layer : -1;
            bool onStone = inRange && (layer == stoneLayer || (fragmentLayer >= 0 && layer == fragmentLayer));
            bool onTissue = inRange && layer == anatomyLayer;

            float energy = n * settings.energyJ;
            pulsesThisFrame = n;

            current.pulseCount += n;
            current.totalEnergyJ += energy;
            if (onStone) current.energyOnStoneJ += energy;
            if (onTissue) current.energyOnTissueJ += energy;
            if (inRange && current.firstTarget.Length == 0) current.firstTarget = TargetCollider.name;

            TotalPulses += n;
            TotalEnergyJ += energy;
            if (onStone) EnergyOnStoneJ += energy;
            if (onTissue) EnergyOnTissueJ += energy;

            var batch = new LaserPulseBatch
            {
                time = Time.time,
                count = n,
                energyPerPulseJ = settings.energyJ,
                frequencyHz = settings.frequencyHz,
                pulseDurationUs = settings.pulseDurationUs,
                fibreDiameterUm = settings.fibreDiameterUm,
                fibreTip = FibreTipPosition,
                direction = FibreDirection,
                target = TargetCollider,
                distance = TargetDistance,
                inRange = inRange,
                onStone = onStone,
                onTissue = onTissue
            };
            var handler = PulsesDelivered;
            if (handler != null) handler(batch);
        }

        void EndActivation()
        {
            IsFiring = false;
            if (current == null) return;

            current.endTime = Time.time;
            current.fibrePosEnd = FibreTipPosition;
            LaserActivationRecord rec = current;
            current = null;

            if (logToConsole)
                Debug.Log(string.Format(
                    "Laser activation #{0}: {1:F2} s, {2} pulses, {3:F1} J total ({4:F1} J on stone, {5:F1} J on tissue), {6:F2} J x {7:F0} Hz, {8:F0} us, {9:F0} um fibre, target: {10}",
                    rec.index, rec.Duration, rec.pulseCount, rec.totalEnergyJ, rec.energyOnStoneJ, rec.energyOnTissueJ,
                    rec.energyPerPulseJ, rec.frequencyHz, rec.pulseDurationUs, rec.fibreDiameterUm,
                    rec.firstTarget.Length > 0 ? rec.firstTarget : "none"));

            var handler = ActivationEnded;
            if (handler != null) handler(rec);
        }

        // ------------------------------------------------------------------
        // Public API (Member 3's UI and later steps call these)
        // ------------------------------------------------------------------
        public bool SetReady(bool ready)
        {
            if (!ready && IsFiring) EndActivation();
            IsReady = ready;
            return true;
        }

        public bool SelectProfile(int index)
        {
            if (IsFiring || profiles.Count == 0) return false;
            profileIndex = Mathf.Clamp(index, 0, profiles.Count - 1);
            ApplyProfileDefaults();
            return true;
        }

        public bool SetEnergy(float joules)
        {
            LaserProfile p = Profile;
            if (IsFiring || p == null) return false;
            settings.energyJ = Mathf.Clamp(joules, p.minEnergyJ, p.maxEnergyJ);
            EnforcePowerLimit();
            Changed();
            return true;
        }

        public bool SetFrequency(float hz)
        {
            LaserProfile p = Profile;
            if (IsFiring || p == null) return false;
            float max = Mathf.Max(p.minFrequencyHz, LaserMath.MaxFrequencyHz(p, settings.energyJ));
            settings.frequencyHz = Mathf.Clamp(hz, p.minFrequencyHz, max);
            Changed();
            return true;
        }

        public bool SetPulseDurationUs(float us)
        {
            LaserProfile p = Profile;
            if (IsFiring || p == null) return false;
            settings.pulseDurationUs = Mathf.Clamp(us, p.minPulseDurationUs, p.maxPulseDurationUs);
            Changed();
            return true;
        }

        public bool SetFibreDiameterUm(float um)
        {
            LaserProfile p = Profile;
            if (IsFiring || p == null) return false;
            settings.fibreDiameterUm = LaserMath.NearestFibre(p, um);
            Changed();
            return true;
        }

        public void SetFibreExtension(float metres)
        {
            FibreExtension = Mathf.Clamp(metres, 0f, fibreMaxExtension);
        }

        public void ResetCounters()
        {
            TotalPulses = 0; TotalEnergyJ = 0f; EnergyOnStoneJ = 0f; EnergyOnTissueJ = 0f; TotalActiveSeconds = 0f;
            log.Clear();
        }

        void ApplyProfileDefaults()
        {
            LaserProfile p = Profile;
            if (p == null) return;
            settings.energyJ = Mathf.Clamp(p.defaultEnergyJ, p.minEnergyJ, p.maxEnergyJ);
            settings.pulseDurationUs = Mathf.Clamp(p.defaultPulseDurationUs, p.minPulseDurationUs, p.maxPulseDurationUs);
            settings.frequencyHz = Mathf.Clamp(p.defaultFrequencyHz, p.minFrequencyHz, p.maxFrequencyHz);
            EnforcePowerLimit();
            if (p.fibreDiametersUm != null && p.fibreDiametersUm.Length > 0)
                settings.fibreDiameterUm = p.fibreDiametersUm[Mathf.Clamp(p.defaultFibreIndex, 0, p.fibreDiametersUm.Length - 1)];
            Changed();
        }

        void EnforcePowerLimit()
        {
            LaserProfile p = Profile;
            if (p == null) return;
            float max = LaserMath.MaxFrequencyHz(p, settings.energyJ);
            if (settings.frequencyHz > max) settings.frequencyHz = Mathf.Max(p.minFrequencyHz, max);
        }

        void Changed()
        {
            var handler = SettingsChanged;
            if (handler != null) handler();
        }

        // ------------------------------------------------------------------
        // Visuals
        // ------------------------------------------------------------------
        void UpdateVisuals()
        {
            bool fibreShown = FibreVisibleLength > 0.0001f;
            Vector3 origin = scope.tip.TransformPoint(channelOffset);

            fibreLine.enabled = fibreShown;
            if (fibreShown)
            {
                fibreLine.SetPosition(0, origin);
                fibreLine.SetPosition(1, FibreTipPosition);
                float w = Mathf.Max(0.0002f, settings.fibreDiameterUm * 1e-6f);
                fibreLine.startWidth = w;
                fibreLine.endWidth = w;
                fibreLine.startColor = fibreLine.endColor = new Color(0.85f, 0.85f, 0.9f, 1f);
            }

            bool aiming = IsReady && fibreShown && !IsFiring;
            beamLine.enabled = aiming || (IsFiring && fibreShown);
            if (beamLine.enabled)
            {
                float len = TargetCollider != null ? Mathf.Min(TargetDistance, 0.004f) : 0.003f;
                len = Mathf.Max(len, 0.0003f);
                beamLine.SetPosition(0, FibreTipPosition);
                beamLine.SetPosition(1, FibreTipPosition + FibreDirection * len);

                if (IsFiring)
                {
                    Color c = pulsesThisFrame > 0 ? new Color(1f, 0.9f, 0.5f, 1f) : new Color(1f, 0.35f, 0.1f, 0.6f);
                    beamLine.startWidth = 0.0008f;
                    beamLine.endWidth = 0.0004f;
                    beamLine.startColor = beamLine.endColor = c;
                }
                else
                {
                    beamLine.startWidth = 0.00015f;
                    beamLine.endWidth = 0.00015f;
                    beamLine.startColor = beamLine.endColor = new Color(0.2f, 1f, 0.3f, 0.9f);   // green aiming beam
                }
            }
        }

        void EnsureProfiles()
        {
            profiles.RemoveAll(p => p == null);
            if (profiles.Count == 0)
            {
                profiles.Add(LaserProfile.CreateHolmium());
                profiles.Add(LaserProfile.CreateThulium());
            }
        }

        Material RuntimeLineMaterial()
        {
            if (lineMat == null)
            {
                Shader s = Shader.Find("Sprites/Default");
                if (s == null) s = Shader.Find("Universal Render Pipeline/Unlit");
                lineMat = new Material(s);
                lineMat.name = "LaserLine_Runtime";
            }
            return lineMat;
        }

        LineRenderer EnsureLine(LineRenderer existing, string childName)
        {
            LineRenderer lr = existing;
            if (lr == null)
            {
                Transform t = transform.Find(childName);
                GameObject go = t != null ? t.gameObject : new GameObject(childName);
                go.transform.SetParent(transform, false);
                lr = go.GetComponent<LineRenderer>();
                if (lr == null) lr = go.AddComponent<LineRenderer>();
            }
            lr.gameObject.layer = Mathf.Max(0, LayerMask.NameToLayer("Scope"));
            lr.useWorldSpace = true;
            lr.positionCount = 2;
            lr.numCapVertices = 4;
            lr.alignment = LineAlignment.View;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.sharedMaterial = RuntimeLineMaterial();
            lr.enabled = false;
            return lr;
        }

        // ------------------------------------------------------------------
        // Setup (editor): fills references and creates the two profile assets
        // ------------------------------------------------------------------
        [ContextMenu("Setup Laser")]
        public void Setup()
        {
            if (scope == null) scope = GetComponent<ScopeController>();
            if (targetMask.value == 0) targetMask = LayerMask.GetMask("Anatomy", "Stone");
#if UNITY_EDITOR
            profiles.RemoveAll(p => p == null);
            if (profiles.Count == 0)
            {
                profiles.Add(GetOrCreateProfile("LaserProfile_HoYAG", LaserProfile.CreateHolmium()));
                profiles.Add(GetOrCreateProfile("LaserProfile_Thulium", LaserProfile.CreateThulium()));
            }
            EditorUtility.SetDirty(this);
            if (!Application.isPlaying) EditorSceneManager.MarkSceneDirty(gameObject.scene);
            Debug.Log("Laser set up: " + profiles.Count + " profiles. Fibre and beam lines are created automatically when you press Play.");
#endif
        }

#if UNITY_EDITOR
        static LaserProfile GetOrCreateProfile(string assetName, LaserProfile template)
        {
            const string folder = "Assets/ScriptableObjects";
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets", "ScriptableObjects");
            string path = folder + "/" + assetName + ".asset";
            LaserProfile existing = AssetDatabase.LoadAssetAtPath<LaserProfile>(path);
            if (existing != null)
            {
                UnityEngine.Object.DestroyImmediate(template);
                return existing;
            }
            AssetDatabase.CreateAsset(template, path);
            AssetDatabase.SaveAssets();
            return template;
        }
#endif

        // ------------------------------------------------------------------
        // Settings panel (temporary IMGUI; Member 3 builds the real UI on top of the public API above)
        // ------------------------------------------------------------------
        void OnGUI()
        {
            if (!showPanel || !Application.isPlaying) return;

            float w = 350f;
            panelRect = new Rect(Screen.width - w - 10f, 10f, w, 470f);
            GUILayout.BeginArea(panelRect, GUI.skin.box);

            string state = IsFiring ? "FIRING" : (IsReady ? "READY" : "STANDBY");
            GUILayout.Label("LASER MACHINE - " + state + "  (simulated, uncalibrated)");

            LaserProfile pr = Profile;
            if (pr == null)
            {
                GUILayout.Label("No laser profile.");
                GUILayout.EndArea();
                return;
            }

            GUI.enabled = !IsFiring;

            GUILayout.BeginHorizontal();
            for (int i = 0; i < profiles.Count; i++)
            {
                if (profiles[i] == null) continue;
                bool sel = (i == profileIndex);
                if (GUILayout.Toggle(sel, profiles[i].displayName, "Button") && !sel) pendingProfile = i;
            }
            GUILayout.EndHorizontal();

            GUILayout.Label(string.Format("Pulse energy: {0:F2} J", settings.energyJ));
            float e = GUILayout.HorizontalSlider(settings.energyJ, pr.minEnergyJ, pr.maxEnergyJ);
            if (Mathf.Abs(e - settings.energyJ) > 1e-4f) SetEnergy(Mathf.Round(e * 20f) / 20f);

            float fmax = Mathf.Max(pr.minFrequencyHz + 0.01f, LaserMath.MaxFrequencyHz(pr, settings.energyJ));
            GUILayout.Label(string.Format("Frequency: {0:F0} Hz   (max {1:F0} Hz at this energy)", settings.frequencyHz, fmax));
            float f = GUILayout.HorizontalSlider(settings.frequencyHz, pr.minFrequencyHz, fmax);
            if (Mathf.Abs(f - settings.frequencyHz) > 0.5f) SetFrequency(Mathf.Round(f));

            GUILayout.Label(string.Format("Pulse duration: {0:F0} us", settings.pulseDurationUs));
            float d = GUILayout.HorizontalSlider(settings.pulseDurationUs, pr.minPulseDurationUs, pr.maxPulseDurationUs);
            if (Mathf.Abs(d - settings.pulseDurationUs) > 5f) SetPulseDurationUs(Mathf.Round(d / 10f) * 10f);

            GUILayout.Label("Fibre core diameter (um):");
            GUILayout.BeginHorizontal();
            if (pr.fibreDiametersUm != null)
            {
                for (int i = 0; i < pr.fibreDiametersUm.Length; i++)
                {
                    float fd = pr.fibreDiametersUm[i];
                    bool sel = Mathf.Approximately(fd, settings.fibreDiameterUm);
                    if (GUILayout.Toggle(sel, fd.ToString("F0"), "Button") && !sel) SetFibreDiameterUm(fd);
                }
            }
            GUILayout.EndHorizontal();

            GUI.enabled = true;

            GUILayout.Space(4f);
            GUILayout.Label(string.Format("Average power: {0:F1} W  (limit {1:F0} W)", settings.AveragePowerW, pr.maxAveragePowerW));
            GUILayout.Label(string.Format("Fibre: commanded {0:F1} mm, visible {1:F1} mm   (Q/E)", FibreExtension * 1000f, FibreVisibleLength * 1000f));

            string target = TargetCollider == null
                ? "none"
                : string.Format("{0}, gap {1:F1} mm, {2}", TargetCollider.name, TargetDistance * 1000f, TargetInRange ? "IN RANGE" : "out of range");
            GUILayout.Label("Target: " + target);

            GUILayout.Label(string.Format("Pulses: {0}    Active time: {1:F1} s    Activations: {2}", TotalPulses, TotalActiveSeconds, log.Count));
            GUILayout.Label(string.Format("Energy: {0:F1} J total   {1:F1} J on stone   {2:F1} J on tissue", TotalEnergyJ, EnergyOnStoneJ, EnergyOnTissueJ));
            GUILayout.Label("L ready/standby   Q/E fibre   LMB or F fire");
            GUILayout.Label(BlockReason.Length > 0 ? ">> " + BlockReason : " ");

            GUILayout.EndArea();
        }
    }
}