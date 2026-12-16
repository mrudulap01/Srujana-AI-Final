using System;
using UnityEngine;
using UnityEngine.InputSystem;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Core;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Simulation.Navigation;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace SurgiTwin.Simulation.Instruments
{
    /// <summary>Information about one wall/stone contact (sent through ScopeController.WallContact).</summary>
    public struct ScopeContact
    {
        public Vector3 point;
        public float depth;
        public float articulation;
        public string pathName;
        public string colliderName;
    }

    /// <summary>
    /// Flexible ureteroscope, version 3: follows the centerline (main path or a calyx branch),
    /// the last part bends, and collisions with anatomy/stone block illegal moves.
    ///   W / S = advance / withdraw      A / D = roll      Up / Down = bend tip
    ///   C = straighten tip              Shift = fine      Space = stop moving
    ///   0 = main path                   1 / 2 / 3 = enter Upper / Middle / Lower calyx (tip must be in the pelvis)
    /// Child "Tip" always sits exactly at the scope tip (Member 3 attaches the camera to it).
    /// </summary>
    public class ScopeController : MonoBehaviour, IInstrumentStateProvider
    {
        [Header("References (filled by 'Setup Scope')")]
        public CenterlinePath path;             // the ACTIVE path (main path or a branch)
        public PathNetwork network;
        public Transform tip;
        public ScopeShaftMesh shaft;

        [Header("Motion")]
        public float advanceSpeed = 0.05f;      // metres per second (5 cm/s)
        public float rollSpeed = 90f;           // degrees per second
        public float acceleration = 0.4f;       // metres per second squared
        [Range(0.05f, 1f)] public float fineMultiplier = 0.2f;
        public float startDepth = 0f;           // 0 = at the ureter opening
        public float minDepth = -0.05f;         // how far it can be pulled back outside the body
        public float depthBeyondEnd = 0.010f;   // main path only: how far past the path end (into the pelvis)
        public float branchEndMargin = 0.003f;  // branches: stop this far before the closed calyx tip
        public float junctionTolerance = 0.012f;// how close to the pelvis centre the tip must be to change path

        [Header("Tip articulation")]
        public float bendLength = 0.025f;       // length of the bending section (2.5 cm)
        public float maxArticulation = 180f;    // degrees, each direction
        public float articulationSpeed = 60f;   // degrees per second
        public bool limitDeflectionByChannel = true;
        public ChannelDeflectionSettings deflectionSettings = new ChannelDeflectionSettings();

        [Serializable]
        public class ChannelDeflectionSettings
        {
            [Tooltip("Small laser fibre reference diameter in um (UNCALIBRATED placeholder).")]
            public float smallFibreDiameterUm = 273f;
            [Tooltip("Max tip bend reduction in degrees for small fibre (UNCALIBRATED placeholder).")]
            public float smallFibrePenaltyDeg = 10f;
            [Tooltip("Large laser fibre reference diameter in um (UNCALIBRATED placeholder).")]
            public float largeFibreDiameterUm = 550f;
            [Tooltip("Max tip bend reduction in degrees for large fibre (UNCALIBRATED placeholder).")]
            public float largeFibrePenaltyDeg = 30f;
            [Tooltip("Max tip bend reduction in degrees while basket occupies channel (UNCALIBRATED placeholder).")]
            public float basketPenaltyDeg = 20f;
            [Tooltip("Floor for clamped maximum articulation in degrees (UNCALIBRATED placeholder).")]
            public float minEffectiveMaxArticulationDeg = 30f;
        }

        [Header("Collision")]
        public bool collisionEnabled = true;
        public LayerMask collisionMask;         // filled automatically with Anatomy + Stone
        [Range(0.3f, 1.5f)] public float collisionRadiusScale = 1f;
        public float shaftCheckLength = 0.06f;  // also check this much of the straight shaft behind the bend
        public float shaftCheckSpacing = 0.01f;
        public bool logContacts = true;

        [Header("Keys (configurable)")]
        public Key advanceKey = Key.W;
        public Key retractKey = Key.S;
        public Key rollLeftKey = Key.A;
        public Key rollRightKey = Key.D;
        public Key bendUpKey = Key.UpArrow;
        public Key bendDownKey = Key.DownArrow;
        public Key straightenKey = Key.C;
        public Key stopKey = Key.Space;
        public Key fineKey = Key.LeftShift;
        public Key trunkKey = Key.Digit0;
        public Key[] branchKeys = new Key[] { Key.Digit1, Key.Digit2, Key.Digit3 };

        [Header("Misc")]
        public bool inputEnabled = true;
        public bool isActive = true;
        public bool showDebugHud = true;

        /// <summary>Fired once each time the scope newly touches the anatomy or the stone.</summary>
        public event System.Action<ScopeContact> WallContact;

        public InstrumentState State { get; private set; }
        public ScopeContact LastContact { get; private set; }
        public int ContactCount { get { return contactCount; } }
        public bool InContact { get { return inContact; } }
        public int ActiveBranch { get { return activeBranch; } }
        public float Depth { get { return depth; } }
        public float Articulation { get { return articulation; } }
        public float EffectiveMaxArticulation { get { return ComputeEffectiveMaxArticulation(); } }
        public float MaxDepth
        {
            get
            {
                if (path == null) return 0f;
                return activeBranch >= 0 ? Mathf.Max(0f, path.Length - branchEndMargin)
                                         : path.Length + depthBeyondEnd;
            }
        }

        float BendLen { get { return Mathf.Max(0.005f, bendLength); } }

        float depth, speed, rollDeg, articulation;
        int activeBranch = -1;
        bool poseValid, inContact;
        int contactCount;
        int steps;
        Vector3[] bendPos;
        Quaternion[] bendRot;
        string statusMsg = "";
        float statusUntil;
        float nextContactLogTime;
        LaserMachine cachedLaser;
        BasketController cachedBasket;
        bool channelRefsResolved;

        void Awake()
        {
            if (tip == null || shaft == null || path == null) Setup();
            if (network == null) network = FindFirstObjectByType<PathNetwork>();
            if (network != null && network.trunk != null) path = network.trunk;
            activeBranch = -1;
            if (collisionMask.value == 0) collisionMask = LayerMask.GetMask("Anatomy", "Stone");
            depth = startDepth;
        }

        void Start()
        {
            if (path != null && path.IsValid)
            {
                depth = Mathf.Clamp(depth, minDepth, MaxDepth);
                poseValid = false;
                CommitPose(depth, articulation, rollDeg);
            }
        }

        void Update()
        {
            if (path == null || !path.IsValid || tip == null || shaft == null) return;

            float dt = Time.deltaTime;
            float move = 0f, roll = 0f, bend = 0f;
            bool stop = false, fine = false, straighten = false;

            Keyboard kb = Keyboard.current;
            if (inputEnabled && kb != null)
            {
                if (kb[trunkKey].wasPressedThisFrame) TrySelectPath(-1);
                for (int i = 0; i < branchKeys.Length; i++)
                    if (kb[branchKeys[i]].wasPressedThisFrame) TrySelectPath(i);

                if (kb[advanceKey].isPressed) move += 1f;
                if (kb[retractKey].isPressed) move -= 1f;
                if (kb[rollRightKey].isPressed) roll += 1f;
                if (kb[rollLeftKey].isPressed) roll -= 1f;
                if (kb[bendUpKey].isPressed) bend += 1f;
                if (kb[bendDownKey].isPressed) bend -= 1f;
                straighten = kb[straightenKey].isPressed;
                stop = kb[stopKey].isPressed;
                fine = kb[fineKey].isPressed;
            }

            float mult = fine ? fineMultiplier : 1f;

            // --- proposed advance / withdraw (smooth acceleration) ---
            float target = stop ? 0f : move * advanceSpeed * mult;
            speed = stop ? 0f : Mathf.MoveTowards(speed, target, acceleration * dt);

            float newDepth = depth + speed * dt;
            float max = MaxDepth;
            if (newDepth > max) { newDepth = max; speed = 0f; }
            if (newDepth < minDepth) { newDepth = minDepth; speed = 0f; }

            // --- proposed roll and bend ---
            float effMax = EffectiveMaxArticulation;
            float newRoll = Mathf.Repeat(rollDeg + roll * rollSpeed * mult * dt, 360f);
            float newArt = straighten
                ? Mathf.MoveTowards(articulation, 0f, articulationSpeed * dt)
                : Mathf.Clamp(articulation + bend * articulationSpeed * mult * dt, -effMax, effMax);
            newArt = Mathf.Clamp(newArt, -effMax, effMax);

            if (newDepth != depth || newRoll != rollDeg || newArt != articulation)
                CommitPose(newDepth, newArt, newRoll);
        }

        float ComputeEffectiveMaxArticulation()
        {
            if (!limitDeflectionByChannel) return maxArticulation;
            if (!channelRefsResolved)
            {
                cachedLaser = GetComponent<LaserMachine>();
                cachedBasket = GetComponent<BasketController>();
                channelRefsResolved = true;
            }
            else
            {
                if (cachedLaser == null) cachedLaser = GetComponent<LaserMachine>();
                if (cachedBasket == null) cachedBasket = GetComponent<BasketController>();
            }

            float penalty = 0f;
            if (cachedBasket != null && cachedBasket.IsBasketActive)
            {
                penalty = deflectionSettings.basketPenaltyDeg;
            }
            else if (cachedLaser != null && cachedLaser.fibreInChannel)
            {
                float smallUm = Mathf.Max(1f, deflectionSettings.smallFibreDiameterUm);
                float largeUm = Mathf.Max(smallUm + 1f, deflectionSettings.largeFibreDiameterUm);
                float dUm = cachedLaser.settings != null ? cachedLaser.settings.fibreDiameterUm : smallUm;
                if (dUm <= smallUm)
                    penalty = deflectionSettings.smallFibrePenaltyDeg * Mathf.Clamp01(dUm / smallUm);
                else if (dUm >= largeUm)
                    penalty = deflectionSettings.largeFibrePenaltyDeg;
                else
                    penalty = Mathf.Lerp(deflectionSettings.smallFibrePenaltyDeg,
                        deflectionSettings.largeFibrePenaltyDeg, (dUm - smallUm) / (largeUm - smallUm));
            }
            float floor = Mathf.Min(maxArticulation, Mathf.Max(0f, deflectionSettings.minEffectiveMaxArticulationDeg));
            return Mathf.Max(floor, maxArticulation - Mathf.Max(0f, penalty));
        }

        // ------------------------------------------------------------------
        // Pose + collision
        // ------------------------------------------------------------------

        void EnsureArrays()
        {
            int s = shaft.BendRings;
            if (bendPos == null || bendPos.Length != s + 1)
            {
                bendPos = new Vector3[s + 1];
                bendRot = new Quaternion[s + 1];
            }
            steps = s;
        }

        /// <summary>Computes the bending section for a pose (into bendPos/bendRot) and tests it for collisions.</summary>
        bool Evaluate(float d, float a, float r, out Vector3 hit)
        {
            EnsureArrays();
            float Lb = BendLen;
            float db = d - Lb;
            ScopeKinematics.ComputeBendSection(path, db, Lb, a, r, steps, bendPos, bendRot);

            hit = Vector3.zero;
            if (!collisionEnabled || collisionMask.value == 0) return false;

            float rad = shaft.radius * collisionRadiusScale;

            // bending section, from the tip backwards
            for (int i = steps; i >= 0; i -= 2)
            {
                if (Physics.CheckSphere(bendPos[i], rad, collisionMask, QueryTriggerInteraction.Ignore))
                {
                    hit = bendPos[i];
                    return true;
                }
            }

            // part of the straight shaft behind it
            float spacing = Mathf.Max(0.002f, shaftCheckSpacing);
            for (float back = spacing; back <= shaftCheckLength; back += spacing)
            {
                Vector3 pp;
                Quaternion qq;
                path.Sample(db - back, out pp, out qq);
                if (Physics.CheckSphere(pp, rad, collisionMask, QueryTriggerInteraction.Ignore))
                {
                    hit = pp;
                    return true;
                }
            }
            return false;
        }

        /// <summary>Tries to move to a pose. If blocked, keeps the part of the move that is allowed.</summary>
        void CommitPose(float d, float a, float r)
        {
            Vector3 hit;
            bool blocked = Evaluate(d, a, r, out hit);

            if (blocked && poseValid)
            {
                Vector3 dummy;
                if (!Evaluate(d, articulation, rollDeg, out dummy))
                {   // only the advance/withdraw part is allowed
                    a = articulation; r = rollDeg;
                }
                else if (!Evaluate(depth, a, r, out dummy))
                {   // only the bend/roll part is allowed
                    d = depth; speed = 0f;
                }
                else if (!Evaluate(depth, articulation, rollDeg, out dummy))
                {   // nothing is allowed: stay where we are
                    d = depth; a = articulation; r = rollDeg; speed = 0f;
                }
                else
                {   // the current pose is already touching: allow the move so the scope can escape
                    Evaluate(d, a, r, out dummy);
                }
                ReportContact(hit);
            }
            else if (!blocked)
            {
                inContact = false;
            }

            depth = d;
            articulation = a;
            rollDeg = r;
            poseValid = true;
            PublishPose();
        }

        void PublishPose()
        {
            Vector3 tipPos = bendPos[steps];
            Quaternion tipRot = bendRot[steps];
            tip.SetPositionAndRotation(tipPos, tipRot);

            shaft.Rebuild(path, depth, BendLen, rollDeg, bendPos, bendRot);

            Vector3 entryPos;
            Quaternion entryRot;
            path.Sample(0f, out entryPos, out entryRot);

            State = new InstrumentState
            {
                position = entryPos,
                rotation = entryRot,
                tipPosition = tipPos,
                tipRotation = tipRot,
                insertionDepth = depth,
                articulation = articulation,
                isActive = isActive
            };
        }

        void ReportContact(Vector3 point)
        {
            if (inContact) return;      // one event per contact episode
            inContact = true;
            contactCount++;

            string cname = "?";
            Collider[] cols = Physics.OverlapSphere(point, shaft.radius * collisionRadiusScale,
                                                    collisionMask, QueryTriggerInteraction.Ignore);
            if (cols.Length > 0) cname = cols[0].name;

            var c = new ScopeContact
            {
                point = point,
                depth = depth,
                articulation = articulation,
                pathName = ActivePathName,
                colliderName = cname
            };
            LastContact = c;

            if (logContacts && Time.time >= nextContactLogTime)
            {
                nextContactLogTime = Time.time + 0.5f;
                Debug.Log(string.Format("Scope contact #{0}: {1} at depth {2:F1} cm, bend {3:F0} deg (path: {4})",
                                        contactCount, cname, depth * 100f, articulation, ActivePathName));
            }

            var handler = WallContact;
            if (handler != null) handler(c);
        }

        // ------------------------------------------------------------------
        // Path switching (main path <-> calyx branches)
        // ------------------------------------------------------------------

        public string ActivePathName
        {
            get { return (network == null || activeBranch < 0) ? "main" : network.NameOf(activeBranch); }
        }

        void Say(string msg)
        {
            statusMsg = msg;
            statusUntil = Time.time + 4f;
        }

        /// <summary>index -1 = main path, 0.. = calyx branch. Only allowed while the tip is in the pelvis.</summary>
        public void TrySelectPath(int index)
        {
            if (network == null || network.trunk == null)
            {
                Say("No path network found. Rebuild the anatomy (Step 5.2).");
                return;
            }

            CenterlinePath target = index < 0
                ? network.trunk
                : (index < network.branches.Count ? network.branches[index] : null);
            if (target == null) { Say("That branch does not exist."); return; }
            if (target == path) return;

            float here = network.JunctionDepth(path);
            if (Mathf.Abs(depth - here) > junctionTolerance)
            {
                Say(string.Format("Move the tip into the pelvis first (depth about {0:F1} cm, now {1:F1} cm).",
                                  here * 100f, depth * 100f));
                return;
            }

            path = target;
            activeBranch = index;
            depth = Mathf.Min(depth, network.JunctionDepth(target));
            articulation = 0f;      // the tip straightens when the path changes
            speed = 0f;
            inContact = false;
            poseValid = false;
            CommitPose(depth, articulation, rollDeg);
            Say("Path: " + ActivePathName);
        }

        // ------------------------------------------------------------------
        // Setup
        // ------------------------------------------------------------------

        /// <summary>Creates the Tip and Shaft children and finds the path. Safe to run many times.</summary>
        [ContextMenu("Setup Scope")]
        public void Setup()
        {
            int layer = Mathf.Max(0, LayerMask.NameToLayer("Scope"));

            if (network == null) network = FindFirstObjectByType<PathNetwork>();
            if (network != null && network.trunk != null) path = network.trunk;
            else if (path == null) path = FindFirstObjectByType<CenterlinePath>();
            if (path == null)
                Debug.LogWarning("ScopeController: no CenterlinePath found. Select TestAnatomy and use Build Anatomy first.");

            if (collisionMask.value == 0) collisionMask = LayerMask.GetMask("Anatomy", "Stone");

            if (tip == null)
            {
                Transform t = transform.Find("Tip");
                if (t == null)
                {
                    t = new GameObject("Tip").transform;
                    t.SetParent(transform, false);
                }
                tip = t;
            }
            tip.gameObject.layer = layer;

            if (shaft == null)
            {
                Transform s = transform.Find("Shaft");
                GameObject sg = s != null ? s.gameObject : new GameObject("Shaft");
                sg.transform.SetParent(transform, false);
                sg.layer = layer;
                shaft = sg.GetComponent<ScopeShaftMesh>();
                if (shaft == null) shaft = sg.AddComponent<ScopeShaftMesh>();
            }

#if UNITY_EDITOR
            var mr = shaft.GetComponent<MeshRenderer>();
            if (mr.sharedMaterial == null) mr.sharedMaterial = GetScopeMaterial();
            EditorUtility.SetDirty(this);
            if (!Application.isPlaying) EditorSceneManager.MarkSceneDirty(gameObject.scene);
#endif
        }

#if UNITY_EDITOR
        static Material GetScopeMaterial()
        {
            const string p = "Assets/Materials/Scope_Mat.mat";
            Material m = AssetDatabase.LoadAssetAtPath<Material>(p);
            if (m == null)
            {
                m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(m, p);
            }
            m.SetColor("_BaseColor", new Color(0.12f, 0.12f, 0.14f));
            m.SetFloat("_Smoothness", 0.7f);
            EditorUtility.SetDirty(m);
            return m;
        }
#endif

        void OnGUI()
        {
            if (!showDebugHud || !Application.isPlaying) return;
            string msg = Time.time < statusUntil ? "\n>> " + statusMsg : "";
            GUI.Label(new Rect(10, 10, 1000, 130),
                string.Format("Scope   path: {0}    depth {1:F1} / {2:F1} cm    roll {3:F0} deg    bend {4:F0} deg    speed {5:F1} cm/s\n" +
                              "Contacts: {6}{7}\n" +
                              "W/S advance-withdraw   A/D roll   Up/Down bend   C straighten   Shift fine   Space stop\n" +
                              "0 = main path   1/2/3 = Upper/Middle/Lower calyx (tip must be in the pelvis){8}",
                              ActivePathName, depth * 100f, MaxDepth * 100f, rollDeg, articulation, speed * 100f,
                              contactCount, inContact ? "   [TOUCHING]" : "", msg));
        }
    }
}