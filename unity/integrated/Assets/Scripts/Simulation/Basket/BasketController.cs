using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using SurgiTwin.Simulation.Anatomy;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;

namespace SurgiTwin.Simulation.Basket
{
    /// <summary>
    /// Stone retrieval basket (SRS FR-051..056). Shares the scope's working channel with the laser fibre.
    ///   B = swap fibre/basket   E/Q = extend/retract   R = open (hold)   F = close and grip (hold)   Shift = fine
    /// Capture: a fragment is gripped when the cage SURROUNDS it and then closes onto it.
    /// Retrieval: withdraw the scope to the extraction depth; pieces larger than the limit cannot leave.
    /// ALL numbers are test placeholders, not a real basket datasheet.
    /// </summary>
    [RequireComponent(typeof(ScopeController))]
    public class BasketController : MonoBehaviour
    {
        [Header("References (found automatically)")]
        public ScopeController scope;
        public LaserMachine laser;

        [Header("Basket geometry (TEST PLACEHOLDERS)")]
        public float maxOpenDiameter = 0.007f;      // 7 mm when fully open
        public float cageLength = 0.012f;           // 12 mm when fully deployed
        [Range(3, 8)] public int wireCount = 4;
        public float wireDiameter = 0.0003f;
        public float sheathDiameter = 0.00063f;     // 1.9 Fr
        public Vector3 channelOffset = new Vector3(0.0006f, -0.0006f, 0f);   // same channel exit as the fibre

        [Header("Handling")]
        public float maxExtension = 0.020f;
        public float extensionSpeed = 0.008f;       // m/s
        public float openSpeed = 0.8f;              // openness per second

        [Header("Capture and retrieval (TEST PLACEHOLDERS)")]
        public float minCaptureSizeM = 0.001f;      // smaller pieces slip between the wires
        public float wallToleranceM = 0.0006f;      // wires flex against the wall, so a piece resting on it still counts
        public float minGripOpenness = 0.25f;       // a (nearly) closed basket captures nothing
        public int maxHeld = 4;
        public float maxExtractableSizeM = 0.003f;  // largest piece that fits out through the sheath / ureter
        public float extractionDepthM = 0.010f;     // scope depth at which pieces leave the patient
        public bool forgivingCapture = true;        // a piece that fits the fully open cage can be gripped by closing

        [Header("Keys")]
        public Key swapKey = Key.B;
        public Key extendKey = Key.E;
        public Key retractKey = Key.Q;
        public Key openKey = Key.R;
        public Key closeKey = Key.F;

        [Header("Misc")]
        public bool inputEnabled = true;
        public bool showPanel = true;
        public bool debugLog = false;

        // ---- events (the session recorder subscribes) ----
        public event Action<bool> ChannelSwapped;                 // true = basket now in the channel
        public event Action BasketOpened;
        public event Action BasketClosed;
        public event Action<StoneBody> FragmentCaptured;
        public event Action<StoneBody> FragmentReleased;
        public event Action<string, float> FragmentRetrieved;     // id, volume in mm3

        // ---- state ----
        public bool IsBasketActive { get; private set; }
        public float Extension { get; private set; }
        public float Openness { get; private set; }
        public float OpenLimit { get; private set; }
        public int HeldCount { get { return held.Count; } }
        public int InsideCount { get { return insidePrev.Count; } }
        public int RetrievedCount { get; private set; }
        public double RetrievedVolumeMm3 { get; private set; }
        public bool HasOversizedHeld { get; private set; }
        public float LargestHeldSizeM { get; private set; }
        public string LastStatusMessage { get { return message; } }
        public string NearestDiagnostic { get { return diag; } }

        float CageLengthM { get { return cageLength * (0.25f + 0.75f * Openness); } }
        float MaxRadius { get { return 0.5f * maxOpenDiameter; } }
        Vector3 Origin { get { return scope.tip.TransformPoint(channelOffset); } }
        Vector3 Dir { get { return scope.tip.forward; } }

        sealed class Held
        {
            public StoneBody body;
            public float gripOpenness;
            public float sizeM;
            public float u;                 // position along the cage, 0..1
            public Vector3 radialLocal;     // offset from the basket axis, in the Tip's frame
            public Quaternion localRot;
        }

        const int WirePoints = 16;

        readonly List<Held> held = new List<Held>();
        HashSet<StoneBody> insidePrev = new HashSet<StoneBody>();
        HashSet<StoneBody> insideNow = new HashSet<StoneBody>();
        readonly Dictionary<StoneBody, float> lastInsideU = new Dictionary<StoneBody, float>();
        readonly List<StoneBody> staleUKeys = new List<StoneBody>();
        readonly Collider[] colBuf = new Collider[64];
        readonly RaycastHit[] rayBuf = new RaycastHit[8];
        float nextDebugLogTime;

        LineRenderer sheath, hintLine;
        LineRenderer[] wires;
        Material lineMat;
        int wallMask, blockMask, bodyMask;
        float defaultMinDepth;
        bool wasOpen, hasHint, openHeldThisFrame;
        Vector3 hintPoint;
        string message = "", diag = "";
        float messageUntil, nextBlockMsg;
        GUIStyle panelStyle;

        // ------------------------------------------------------------------
        void Awake()
        {
            if (scope == null) scope = GetComponent<ScopeController>();
            if (laser == null) laser = GetComponent<LaserMachine>();
            wallMask = LayerMask.GetMask("Anatomy");
            blockMask = LayerMask.GetMask("Anatomy", "Stone");
            bodyMask = LayerMask.GetMask("Stone", "Fragment");
            defaultMinDepth = scope.minDepth;
            BuildVisuals();
        }

        void OnDisable()
        {
            if (scope != null) scope.minDepth = defaultMinDepth;
        }

        void OnDestroy()
        {
            if (lineMat != null) Destroy(lineMat);
        }

        void LateUpdate()
        {
            if (scope == null || scope.tip == null) return;
            float dt = Time.deltaTime;

            bool openHeld = false, closeHeld = false;
            float ext = 0f, mult = 1f;

            Keyboard kb = Keyboard.current;
            if (inputEnabled && kb != null)
            {
                if (kb[swapKey].wasPressedThisFrame) TrySwap();
                if (IsBasketActive)
                {
                    if (kb[extendKey].isPressed) ext += 1f;
                    if (kb[retractKey].isPressed) ext -= 1f;
                    openHeld = kb[openKey].isPressed;
                    closeHeld = kb[closeKey].isPressed;
                    if (kb[scope.fineKey].isPressed) mult = 0.25f;
                }
            }

            if (!IsBasketActive)
            {
                HideVisuals();
                scope.minDepth = defaultMinDepth;
                return;
            }

            if (ext != 0f) Extension = Mathf.Clamp(Extension + ext * extensionSpeed * mult * dt, 0f, maxExtension);

            bool closing = false;
            if (openHeld && !closeHeld) Openness += openSpeed * mult * dt;
            else if (closeHeld && !openHeld) { Openness -= openSpeed * mult * dt; closing = true; }
            openHeldThisFrame = openHeld && !closeHeld;

            OpenLimit = ComputeOpenLimit();
            Openness = Mathf.Max(MinOpenness(), Mathf.Min(Mathf.Clamp01(Openness), OpenLimit));

            LimitExtensionByWall();
            RaiseOpenCloseEvents();

            ReleaseLoosened();
            EvaluateCapture(closing);
            UpdateHeldPoses();
            CheckRetrieval();
            UpdateVisuals();
        }

        /// <summary>Public wrapper allowing UI buttons to swap between laser fibre and basket.</summary>
        public void SwapChannel() { TrySwap(); }

        /// <summary>Releases all currently gripped fragments immediately (UI fallback for R key).</summary>
        public void ReleaseAllHeld()
        {
            if (held.Count == 0) return;
            int droppedCount = 0;
            for (int i = held.Count - 1; i >= 0; i--)
            {
                Held h = held[i];
                held.RemoveAt(i);
                if (h.body != null)
                {
                    if (IsAtDistalExit(h.body))
                    {
                        droppedCount++;
                        h.body.ReleaseAndDropOut(CompleteDroppedRetrieval);
                    }
                    else
                    {
                        h.body.Release();
                    }
                    if (FragmentReleased != null) FragmentReleased(h.body);
                }
            }
            HasOversizedHeld = false;
            LargestHeldSizeM = 0f;
            if (scope != null) scope.minDepth = defaultMinDepth;
            Say(droppedCount > 0 ? "Released piece(s) at exit — dropping out." : "Released held fragment(s).");
        }

        bool IsAtDistalExit(StoneBody b)
        {
            if (scope != null && scope.Depth <= extractionDepthM + 0.015f) return true;
            if (b != null && LumenGuard.Current != null && !LumenGuard.Current.IsInsideLumen(b.transform.position)) return true;
            return false;
        }

        void CompleteDroppedRetrieval(StoneBody b)
        {
            if (b == null) return;
            string id = b.name;
            float vol = b.VolumeMm3;
            RetrievedCount++;
            RetrievedVolumeMm3 += vol;
            if (FragmentRetrieved != null) FragmentRetrieved(id, vol);
            Say("Extracted " + id + " (" + vol.ToString("F1") + " mm3).");
        }

        // ------------------------------------------------------------------
        // Channel swap
        // ------------------------------------------------------------------
        void TrySwap()
        {
            if (!IsBasketActive)
            {
                if (laser != null)
                {
                    laser.SetReady(false);              // also stops any firing
                    laser.SetFibreExtension(0f);
                    laser.fibreInChannel = false;
                }
                IsBasketActive = true;
                Extension = 0f;
                Openness = 0f;
                wasOpen = false;
                insidePrev.Clear();
                if (ChannelSwapped != null) ChannelSwapped(true);
                Say("Basket loaded. E/Q extend, R open, F close and grip.");
            }
            else
            {
                if (held.Count > 0) { Say("Release the held fragment first (open the basket with R)."); return; }
                Extension = 0f;
                Openness = 0f;
                IsBasketActive = false;
                if (laser != null) laser.fibreInChannel = true;
                if (ChannelSwapped != null) ChannelSwapped(false);
                Say("Laser fibre is back in the working channel.");
            }
        }

        // ------------------------------------------------------------------
        // Geometry limits
        // ------------------------------------------------------------------
        float ComputeOpenLimit()
        {
            float Lfull = Mathf.Max(cageLength, 1e-4f);
            Vector3 c = Origin + Dir * (Extension + Lfull * 0.5f);
            float cap = 1f;
            for (int i = 0; i < 8; i++)
            {
                if (!Physics.CheckSphere(c, MaxRadius * cap, wallMask, QueryTriggerInteraction.Ignore)) break;
                cap *= 0.8f;            // the lumen is too narrow for this size: try a smaller opening
            }
            return Mathf.Max(minGripOpenness + 0.1f, cap);
        }

        float MinOpenness()
        {
            float m = 0f;
            for (int i = 0; i < held.Count; i++) m = Mathf.Max(m, held[i].gripOpenness);
            return m;
        }

        void LimitExtensionByWall()
        {
            float reach = Extension + CageLengthM + 0.001f;
            int n = Physics.RaycastNonAlloc(Origin, Dir, rayBuf, reach, blockMask, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                StoneBody sb = rayBuf[i].collider.GetComponent<StoneBody>();
                if (sb != null && sb.Status == FragmentStatus.Captured) continue;     // our own held piece
                if (rayBuf[i].distance < best) best = rayBuf[i].distance;
            }
            if (best < float.PositiveInfinity)
            {
                float allowed = Mathf.Max(0f, best - CageLengthM - 0.0003f);
                if (allowed < Extension) Extension = allowed;
            }
        }

        void RaiseOpenCloseEvents()
        {
            if (!wasOpen && Openness >= 0.5f) { wasOpen = true; if (BasketOpened != null) BasketOpened(); }
            else if (wasOpen && Openness <= 0.3f) { wasOpen = false; if (BasketClosed != null) BasketClosed(); }
        }

        // ------------------------------------------------------------------
        // Capture / release / retrieval
        // ------------------------------------------------------------------
        static string Axis(float metres, string pos, string neg)
        {
            float mm = metres * 1000f;
            return Mathf.Abs(mm).ToString("F1") + " mm " + (mm >= 0f ? pos : neg);
        }

        static float ProfileAt(float u)
        {
            float t = 2f * u - 1f;
            return Mathf.Sqrt(Mathf.Max(0f, 1f - t * t));
        }

        void LogCaptureDecision(string msg)
        {
            if (!debugLog || Time.time < nextDebugLogTime) return;
            nextDebugLogTime = Time.time + 0.25f;
            Debug.Log("[BasketCapture] " + msg);
        }

        void EvaluateCapture(bool closing)
        {
            insideNow.Clear();
            hasHint = false;

            float L = Mathf.Max(cageLength, 1e-4f); // candidate zone uses FULL cage length independent of Openness
            float Rmax = MaxRadius;
            Vector3 O = Origin;
            Vector3 D = Dir;
            Vector3 centre = O + D * (Extension + L * 0.5f);

            StoneBody nearest = null;
            float nearestD = float.MaxValue;
            string nearestWhy = "";

            int n = Physics.OverlapSphereNonAlloc(centre, L * 0.5f + Rmax + 0.004f, colBuf, bodyMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                StoneBody b = colBuf[i].GetComponent<StoneBody>();
                if (b == null || b.IsRetrieved || b.Status != FragmentStatus.InSitu) continue;

                float size = b.MaxExtentM;
                Vector3 rel = b.transform.position - O;
                float a = Vector3.Dot(rel, D);
                float u = (a - Extension) / L;
                float rho = (rel - D * a).magnitude;
                float contact = rho + 0.5f * size;                    // radius at which the wires touch it
                float prof = ProfileAt(u);                            // cage radius profile along its full length
                float cageR = Rmax * Openness * prof;
                float openMaxR = Rmax * prof;
                float fitTol = forgivingCapture ? wallToleranceM : 0f;

                string why;
                bool fits = false, inside = false;
                if (size < minCaptureSizeM) why = "under 1 mm, slips through the wires";
                else if (u < 0.05f) why = "behind the cage - retract the basket (Q)";
                else if (u > 0.98f) why = "beyond the cage end - extend the basket (E)";
                else if (prof < 0.35f) why = "at the very end of the cage";
                else if (0.5f * size > openMaxR || contact > openMaxR + fitTol)
                    why = "too big or off-centre: needs " + (contact * 1000f).ToString("F1") + " mm radius, basket max " +
                          (openMaxR * 1000f).ToString("F1") + " mm - laser it smaller";
                else
                {
                    fits = true;
                    bool wasInside = insidePrev.Contains(b);
                    float u0 = lastInsideU.TryGetValue(b, out float rememberedU) ? rememberedU : u;
                    float prof0 = ProfileAt(u0);
                    float maxR0 = Mathf.Max(Rmax * prof0, 1e-5f);
                    float neededOpenness = contact / maxR0;
                    float tol = wallToleranceM / maxR0;
                    bool wiresReached = Openness <= neededOpenness + tol;

                    if (Openness < minGripOpenness && !(forgivingCapture && closing && wasInside))
                    {
                        why = "open the basket (R)";
                    }
                    else if (closing && wasInside && wiresReached && held.Count < maxHeld)
                    {
                        why = "GRIPPED";
                        Grip(b, Openness, size);
                        if (debugLog) Debug.Log($"[BasketCapture] GRIP {b.name} size={size * 1000f:F2}mm u={u:F2} u0={u0:F2} Open={Openness:F2} need={neededOpenness:F2} tol={tol:F2}");
                    }
                    else if (contact < cageR + wallToleranceM || (forgivingCapture && Openness >= minGripOpenness && (!closing || !wiresReached)))
                    {
                        inside = true;
                        why = "INSIDE - hold F to grip";
                    }
                    else
                    {
                        why = "outside the wires by " + ((contact - cageR) * 1000f).ToString("F1") + " mm - open more (R) or centre it";
                    }
                }

                float dd = (b.transform.position - centre).sqrMagnitude;
                if (dd < nearestD)
                {
                    nearestD = dd;
                    nearest = b;
                    nearestWhy = why;
                }

                if (!fits)
                {
                    LogCaptureDecision($"{b.name} rejected: {why} (size={size * 1000f:F2}mm u={u:F2} rho={rho * 1000f:F2}mm)");
                    continue;
                }

                if (inside)
                {
                    insideNow.Add(b);
                    lastInsideU[b] = u;
                }
            }

            if (lastInsideU.Count > 0)
            {
                staleUKeys.Clear();
                foreach (StoneBody key in lastInsideU.Keys)
                {
                    if (key == null || !insideNow.Contains(key)) staleUKeys.Add(key);
                }
                for (int i = 0; i < staleUKeys.Count; i++) lastInsideU.Remove(staleUKeys[i]);
            }

            if (nearest != null)
            {
                Vector3 local = Quaternion.Inverse(scope.tip.rotation) * (nearest.transform.position - centre);
                diag = nearest.name + " (" + (nearest.MaxExtentM * 1000f).ToString("F1") + " mm): " + nearestWhy +
                       "\n   from the cage centre: " + Axis(local.z, "ahead", "behind") + ", " +
                       Axis(local.x, "right", "left") + ", " + Axis(local.y, "up", "down");
                hasHint = true;
                hintPoint = nearest.transform.position;
            }
            else diag = "none within reach of the cage";

            HashSet<StoneBody> tmp = insidePrev;
            insidePrev = insideNow;
            insideNow = tmp;
        }

        [ContextMenu("Debug: Spawn Test Fragment In Cage")]
        public void DebugSpawnTestFragmentInCage()
        {
            if (!Application.isPlaying || scope == null || scope.tip == null) return;
            const float radiusM = 0.0018f;
            const float diamM = radiusM * 2f;

            GameObject prim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh src = UnityEngine.Object.Instantiate(prim.GetComponent<MeshFilter>().sharedMesh);
            Vector3[] verts = src.vertices;
            for (int i = 0; i < verts.Length; i++) verts[i] *= diamM;
            src.vertices = verts;
            src.RecalculateBounds();
            MeshRenderer primMr = prim.GetComponent<MeshRenderer>();
            Material mat = primMr != null ? primMr.sharedMaterial : null;
            UnityEngine.Object.Destroy(prim);

            FragmentManager fm = FragmentManager.Instance;
            float targetVolM3 = (4f / 3f) * Mathf.PI * radiusM * radiusM * radiusM;
            HashSet<int> filled;
            VoxelGrid g = VoxelGrid.Voxelize(src, 10, targetVolM3, out filled);
            UnityEngine.Object.Destroy(src);

            Vector3 spawnPos = Origin + Dir * (Extension + cageLength * 0.5f);
            var go = new GameObject("DebugCageFrag_" + fm.NextSerial().ToString("D3"));
            go.transform.SetParent(fm.Root, false);
            go.transform.position = spawnPos;
            int fragLayer = LayerMask.NameToLayer("Fragment");
            go.layer = fragLayer >= 0 ? fragLayer : 0;
            go.AddComponent<MeshFilter>();
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            go.AddComponent<MeshCollider>().convex = true;

            Rigidbody rb = go.AddComponent<Rigidbody>();
            rb.useGravity = false;
            rb.sleepThreshold = 1e-9f;
            rb.linearDamping = fm.settings.linearDamping;
            rb.angularDamping = fm.settings.angularDamping;
            rb.maxDepenetrationVelocity = 0.02f;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

            StoneBody body = go.AddComponent<StoneBody>();
            body.InitFragment(g, filled, g.Centroid(filled), "debug", 0f,
                new System.Random(fm.settings.randomSeed + fm.NextSerial() * 7919));
            if (debugLog) Debug.Log($"[BasketCapture] Spawned debug 1.8 mm radius fragment '{go.name}' inside cage.");
        }

        void Grip(StoneBody b, float gripOpenness, float size)
        {
            Quaternion q = scope.tip.rotation;
            Vector3 local = Quaternion.Inverse(q) * (b.transform.position - Origin);
            float L = Mathf.Max(CageLengthM, 1e-4f);

            var h = new Held
            {
                body = b,
                gripOpenness = Mathf.Clamp01(gripOpenness),
                sizeM = size,
                u = (local.z - Extension) / L,
                radialLocal = new Vector3(local.x, local.y, 0f),
                localRot = Quaternion.Inverse(q) * b.transform.rotation
            };
            b.Capture();
            held.Add(h);
            insidePrev.Remove(b);
            if (FragmentCaptured != null) FragmentCaptured(b);
            Say("Gripped " + b.name + " (" + (size * 1000f).ToString("F1") + " mm, " + b.VolumeMm3.ToString("F1") + " mm3).");
        }

        void ReleaseLoosened()
        {
            for (int i = held.Count - 1; i >= 0; i--)
            {
                Held h = held[i];
                if (h.body == null) { held.RemoveAt(i); continue; }
                bool openedEnough = Openness > h.gripOpenness + 0.08f;
                bool cappedWhileOpening = openHeldThisFrame && Openness >= OpenLimit - 0.015f;
                if (openedEnough || cappedWhileOpening)
                {
                    StoneBody b = h.body;
                    held.RemoveAt(i);
                    if (IsAtDistalExit(b))
                    {
                        b.ReleaseAndDropOut(CompleteDroppedRetrieval);
                        Say("Released " + b.name + " at exit — dropping out.");
                    }
                    else
                    {
                        b.Release();
                        Say("Released " + b.name + ".");
                    }
                    if (FragmentReleased != null) FragmentReleased(b);
                }
            }
        }

        void UpdateHeldPoses()
        {
            Quaternion q = scope.tip.rotation;
            Vector3 O = Origin;
            float L = CageLengthM;
            for (int i = held.Count - 1; i >= 0; i--)
            {
                Held h = held[i];
                if (h.body == null) { held.RemoveAt(i); continue; }
                Vector3 local = h.radialLocal + Vector3.forward * (Extension + h.u * L);
                h.body.transform.SetPositionAndRotation(O + q * local, q * h.localRot);
            }
        }

        void CheckRetrieval()
        {
            bool oversize = false;
            float maxSz = 0f;
            for (int i = 0; i < held.Count; i++)
            {
                if (held[i].sizeM > maxSz) maxSz = held[i].sizeM;
                if (held[i].sizeM > maxExtractableSizeM) oversize = true;
            }
            HasOversizedHeld = oversize;
            LargestHeldSizeM = maxSz;

            // a piece too big for the sheath stops the withdrawal at the extraction depth
            scope.minDepth = oversize ? Mathf.Max(defaultMinDepth, extractionDepthM) : defaultMinDepth;

            if (held.Count == 0 || scope.Depth > extractionDepthM + 0.0005f) return;

            for (int i = held.Count - 1; i >= 0; i--)
            {
                Held h = held[i];
                if (h.body == null) { held.RemoveAt(i); continue; }
                if (h.sizeM <= maxExtractableSizeM) Retrieve(h);
                else if (Time.time >= nextBlockMsg)
                {
                    nextBlockMsg = Time.time + 3f;
                    Say("Piece is " + (h.sizeM * 1000f).ToString("F1") + " mm, limit " +
                        (maxExtractableSizeM * 1000f).ToString("F1") + " mm. Open the basket (R) to release it, then laser it smaller.");
                }
            }
        }

        void Retrieve(Held h)
        {
            StoneBody b = h.body;
            string id = b.name;
            float vol = b.VolumeMm3;
            held.Remove(h);

            b.MarkRetrieved();                         // updates FragmentManager (retrieved volume)
            RetrievedCount++;
            RetrievedVolumeMm3 += vol;
            if (FragmentRetrieved != null) FragmentRetrieved(id, vol);

            Say("Retrieved " + id + " (" + vol.ToString("F1") + " mm3).");
            Debug.Log("Basket: retrieved " + id + ", " + vol.ToString("F2") + " mm3. Total retrieved: " +
                      RetrievedCount + " pieces, " + RetrievedVolumeMm3.ToString("F2") + " mm3.");
            Destroy(b.gameObject);
        }

        // ------------------------------------------------------------------
        // Visuals (placeholder line drawing; Member 3 can replace with a model)
        // ------------------------------------------------------------------
        void BuildVisuals()
        {
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Unlit");
            lineMat = new Material(sh) { name = "BasketLine_Runtime" };

            sheath = MakeLine("BasketSheath", 2, new Color(0.8f, 0.8f, 0.85f, 1f), sheathDiameter);
            hintLine = MakeLine("BasketHint", 2, new Color(1f, 0.9f, 0.2f, 0.85f), 0.0002f);
            wires = new LineRenderer[Mathf.Max(3, wireCount)];
            for (int i = 0; i < wires.Length; i++)
                wires[i] = MakeLine("BasketWire" + i, WirePoints, new Color(0.7f, 0.85f, 1f, 1f), wireDiameter);
        }

        LineRenderer MakeLine(string lineName, int points, Color c, float width)
        {
            var go = new GameObject(lineName);
            go.transform.SetParent(transform, false);
            go.layer = Mathf.Max(0, LayerMask.NameToLayer("Scope"));
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = points;
            lr.numCapVertices = 3;
            lr.alignment = LineAlignment.View;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.sharedMaterial = lineMat;
            lr.startWidth = width;
            lr.endWidth = width;
            lr.startColor = c;
            lr.endColor = c;
            lr.enabled = false;
            return lr;
        }

        void HideVisuals()
        {
            if (sheath != null) sheath.enabled = false;
            if (hintLine != null) hintLine.enabled = false;
            if (wires != null) foreach (LineRenderer w in wires) w.enabled = false;
        }

        void UpdateVisuals()
        {
            bool outside = Extension > 0.0005f;
            sheath.enabled = outside;
            foreach (LineRenderer w in wires) w.enabled = outside;

            hintLine.enabled = outside && hasHint;
            if (hintLine.enabled)
            {
                hintLine.SetPosition(0, Origin + Dir * (Extension + CageLengthM * 0.5f));
                hintLine.SetPosition(1, hintPoint);
            }
            if (!outside) return;

            Vector3 O = Origin;
            Vector3 D = Dir;
            Quaternion q = scope.tip.rotation;
            float L = CageLengthM;
            float Rmax = MaxRadius;

            sheath.SetPosition(0, O);
            sheath.SetPosition(1, O + D * Extension);

            int n = wires.Length;
            for (int k = 0; k < n; k++)
            {
                float phi = 2f * Mathf.PI * k / n;
                Vector3 radial = q * new Vector3(Mathf.Cos(phi), Mathf.Sin(phi), 0f);
                for (int j = 0; j < WirePoints; j++)
                {
                    float u = (float)j / (WirePoints - 1);
                    float t = 2f * u - 1f;
                    float prof = Mathf.Sqrt(Mathf.Max(0f, 1f - t * t));
                    wires[k].SetPosition(j, O + D * (Extension + u * L) + radial * (Rmax * Openness * prof));
                }
            }
        }

        // ------------------------------------------------------------------
        void Say(string msg)
        {
            message = msg;
            messageUntil = Time.time + 5f;
        }

        void OnGUI()
        {
            if (!showPanel || !Application.isPlaying || scope == null) return;
            if (panelStyle == null)
            {
                panelStyle = new GUIStyle(GUI.skin.box);
                panelStyle.alignment = TextAnchor.UpperLeft;
                panelStyle.wordWrap = true;
            }

            string heldText = "";
            for (int i = 0; i < held.Count; i++)
                heldText += (i > 0 ? ", " : "") + (held[i].sizeM * 1000f).ToString("F1") + " mm";

            string text;
            if (!IsBasketActive)
                text = "BASKET - not in channel (press B to swap the laser fibre for the basket)\n" +
                       "Retrieved so far: " + RetrievedCount + " pieces, " + RetrievedVolumeMm3.ToString("F2") + " mm3";
            else
                text = "BASKET - ACTIVE (simulated, placeholder dimensions)\n" +
                       "Extension " + (Extension * 1000f).ToString("F1") + " mm    Openness " + Openness.ToString("F2") +
                       "  (wall limit " + OpenLimit.ToString("F2") + ")\n" +
                       "Inside cage: " + InsideCount + "    Held: " + held.Count + (held.Count > 0 ? " [" + heldText + "]" : "") + "\n" +
                       "Retrieved: " + RetrievedCount + " pieces, " + RetrievedVolumeMm3.ToString("F2") + " mm3\n" +
                       "Nearest piece: " + diag + "\n" +
                       "B swap  E/Q extend  R open  F close/grip  - retrieve by withdrawing the scope to depth <= " +
                       (extractionDepthM * 100f).ToString("F0") + " cm  (yellow line = nearest piece)\n" +
                       (Time.time < messageUntil ? ">> " + message : " ");

            GUI.Box(new Rect(10f, Screen.height - 340f, 440f, 215f), text, panelStyle);
        }
    }
}