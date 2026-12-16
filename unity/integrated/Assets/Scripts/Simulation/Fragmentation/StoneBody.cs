using System;
using System.Collections.Generic;
using SurgiTwin.Simulation.Fluid;
using UnityEngine;

namespace SurgiTwin.Simulation.Fragmentation
{
    /// <summary>
    /// One stone or fragment. Holds a voxel set, receives laser pulses, ablates, accumulates damage, splits.
    /// The original stone is static until it breaks; fragments are rigidbodies kept inside the lumen.
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshCollider))]
    public class StoneBody : MonoBehaviour
    {
        [Header("Read only")]
        public string rootStoneId;
        public bool isFragment;
        public float meanHu;

        public bool IsRetrieved { get; private set; }
        public bool IsDroppingOut { get; private set; }
        public FragmentStatus Status { get; private set; }
        public float AbsorbedEnergyJ { get; private set; }
        public int VoxelCount { get { return voxels == null ? 0 : voxels.Count; } }
        public float VolumeMm3 { get { return voxels == null ? 0f : grid.VolumeM3(voxels.Count) * 1e9f; } }

        /// <summary>Longest rotation-independent extent of the piece (m), from twice the max vertex radius around bounds centre.</summary>
        public float MaxExtentM
        {
            get { return ComputeMaxExtentM(); }
        }

        int preCaptureLayer = -1;

        public bool smoothDisplay = true;
        public bool enforceRadiusContainment = true;
        public bool fragmentsFollowFlow = true;

        Mesh cachedExtentMesh;
        Vector3 cachedExtentScale;
        float cachedMaxExtentM;

        VoxelGrid grid;
        HashSet<int> voxels;
        Vector3 frameOrigin;              // grid-space point that sits at this object's pivot
        MeshFilter mf;
        MeshRenderer mr;
        MeshCollider col;
        Mesh ownMesh;
        Mesh ownDisplayMesh;
        System.Random rng;
        float damageJ, ablationBudgetM3, nextRefresh;
        bool dirty, pendingSplit, registered;

        Rigidbody rbBody;
        Vector3 spawnPoint, lastSafePos;
        bool hasSafe, escaped, warnedGuard;
        float dropOriginY, dropElapsedS;
        Action<StoneBody> onDropOutComplete;

        static int fragmentLayer = -2;

        void Awake() { CacheComponents(); }

        void CacheComponents()
        {
            if (mf == null) mf = GetComponent<MeshFilter>();
            if (mr == null) mr = GetComponent<MeshRenderer>();
            if (col == null) col = GetComponent<MeshCollider>();
            ComputeMaxExtentM();
        }

        float ComputeMaxExtentM()
        {
            if (col == null) col = GetComponent<MeshCollider>();
            if (mf == null) mf = GetComponent<MeshFilter>();
            Mesh m = col != null && col.sharedMesh != null ? col.sharedMesh : (mf != null ? mf.sharedMesh : null);
            if (m == null) return 0f;
            Vector3 ls = transform.lossyScale;
            if (m == cachedExtentMesh && (ls - cachedExtentScale).sqrMagnitude < 1e-12f)
            {
                return cachedMaxExtentM;
            }
            Vector3[] verts = m.vertices;
            if (verts == null || verts.Length == 0)
            {
                Vector3 s = Vector3.Scale(m.bounds.size, new Vector3(Mathf.Abs(ls.x), Mathf.Abs(ls.y), Mathf.Abs(ls.z)));
                cachedExtentMesh = m;
                cachedExtentScale = ls;
                cachedMaxExtentM = Mathf.Max(s.x, Mathf.Max(s.y, s.z));
                return cachedMaxExtentM;
            }
            Vector3 centre = m.bounds.center;
            float maxSq = 0f;
            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 d = Vector3.Scale(verts[i] - centre, ls);
                float sq = d.sqrMagnitude;
                if (sq > maxSq) maxSq = sq;
            }
            cachedExtentMesh = m;
            cachedExtentScale = ls;
            cachedMaxExtentM = 2f * Mathf.Sqrt(maxSq);
            return cachedMaxExtentM;
        }

        // ---------------------------------------------------------------- start-up
        void Start()
        {
            if (grid != null) return;                       // fragments are already initialised
            CacheComponents();

            FragmentManager fm = FragmentManager.Instance;
            StoneInfo info = GetComponent<StoneInfo>();
            rootStoneId = info != null && !string.IsNullOrEmpty(info.stoneId) ? info.stoneId : name;
            meanHu = info != null ? info.meanHu : 0f;
            float target = info != null && info.meshVolumeMm3 > 0f ? info.meshVolumeMm3 * 1e-9f : 0f;

            Mesh src = mf.sharedMesh;
            if (src == null) { Debug.LogError("StoneBody '" + name + "' has no mesh."); enabled = false; return; }

            try
            {
                HashSet<int> filled;
                grid = VoxelGrid.Voxelize(src, fm.settings.voxelsAcrossLongestAxis, target, out filled);
                voxels = filled;
            }
            catch (Exception e)
            {
                Debug.LogError("StoneBody '" + name + "': voxelisation failed: " + e.Message);
                enabled = false;
                return;
            }

            frameOrigin = Vector3.zero;                     // the loader already centred the stone mesh on its pivot
            rng = new System.Random(fm.settings.randomSeed + fm.NextSerial() * 7919);
            Register();
            Debug.Log("StoneBody '" + rootStoneId + "': " + voxels.Count + " voxels, volume " + VolumeMm3.ToString("F1") +
                      " mm3, hardness factor " + fm.settings.Hardness(meanHu).ToString("F2"));
        }

        public void InitFragment(VoxelGrid g, HashSet<int> set, Vector3 origin, string root, float hu, System.Random r)
        {
            CacheComponents();
            grid = g; voxels = set; frameOrigin = origin;
            rootStoneId = root; meanHu = hu; rng = r; isFragment = true;
            spawnPoint = transform.position;
            hasSafe = false;
            RebuildMesh();
            if (LumenGuard.Current != null)
            {
                if (enforceRadiusContainment && LumenGuard.Current is ISphereLumenBounds sb)
                {
                    float guardR = Mathf.Clamp(MaxExtentM * 0.45f, 0.0002f, 0.005f);
                    if (!sb.IsSphereInsideLumen(transform.position, guardR))
                    {
                        Vector3 clamped = sb.ClampInsideLumen(transform.position, guardR);
                        transform.position = clamped;
                        spawnPoint = clamped;
                    }
                    hasSafe = sb.IsSphereInsideLumen(transform.position, guardR);
                    if (hasSafe) lastSafePos = transform.position;
                }
                else if (LumenGuard.Current.IsInsideLumen(transform.position))
                {
                    lastSafePos = transform.position;
                    hasSafe = true;
                }
            }
            Register();
        }

        void Register()
        {
            registered = true;
            FragmentManager.Instance.Register(this);
        }

        void OnDestroy()
        {
            if (ownDisplayMesh != null) Destroy(ownDisplayMesh);
            if (ownMesh != null) Destroy(ownMesh);
            if (registered && FragmentManager.Existing != null) FragmentManager.Existing.Unregister(this);
            registered = false;
        }

        // ---------------------------------------------------------------- laser input
        /// <summary>Finds the stone/fragment closest to a point (the fibre tip).</summary>
        public static StoneBody FindNearest(Vector3 pointWorld, float radius)
        {
            int mask = LayerMask.GetMask("Stone", "Fragment");
            Collider[] hits = Physics.OverlapSphere(pointWorld, radius, mask, QueryTriggerInteraction.Ignore);
            StoneBody best = null;
            float bestD = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                StoneBody b = hits[i].GetComponent<StoneBody>();
                if (b == null || b.grid == null || b.IsRetrieved) continue;
                MeshCollider mc = hits[i] as MeshCollider;
                if (mc == null || !mc.convex) continue;
                float d = (mc.ClosestPoint(pointWorld) - pointWorld).sqrMagnitude;
                if (d < bestD) { bestD = d; best = b; }
            }
            return best;
        }

        /// <summary>Deliver laser pulses to this body. tipWorld = fibre tip position.</summary>
        public void ReceivePulses(int pulses, float pulseEnergyJ, Vector3 tipWorld)
        {
            if (grid == null || voxels == null || voxels.Count == 0 || IsRetrieved) return;
            if (Status == FragmentStatus.Captured) return;
            if (pulses <= 0 || pulseEnergyJ <= 0f) return;

            FragmentationSettings s = FragmentManager.Instance.settings;
            Vector3 closest = col.ClosestPoint(tipWorld);
            float eff = s.Efficiency(Vector3.Distance(tipWorld, closest));
            if (eff <= 0f) return;

            float hardness = s.Hardness(meanHu);
            float absorbed = pulses * pulseEnergyJ * eff;
            AbsorbedEnergyJ += absorbed;

            // 1) ablation: remove the voxels nearest to the point of laser contact
            ablationBudgetM3 += absorbed * s.ablationMm3PerJoule / hardness * 1e-9f;
            float vv = grid.VoxelVolumeM3;
            int n = Mathf.FloorToInt(ablationBudgetM3 / vv);
            if (n > 0)
            {
                n = Mathf.Min(n, voxels.Count);
                ablationBudgetM3 -= n * vv;
                int removed = grid.RemoveNearest(voxels, WorldToGrid(closest), n);
                if (removed > 0)
                {
                    FragmentManager.Instance.AddDust(removed * vv);
                    dirty = true;
                }
            }

            // 2) fracture damage accumulation
            damageJ += absorbed;
            if (!pendingSplit && VolumeMm3 >= s.minSplitVolumeMm3 &&
                damageJ >= s.SplitThresholdJ(VolumeMm3, hardness))
                pendingSplit = true;
        }

        // ---------------------------------------------------------------- basket interface
        public void MarkRetrieved()
        {
            if (IsRetrieved) return;
            IsRetrieved = true;
            Status = FragmentStatus.Retrieved;
            FragmentManager.Instance.NotifyRetrieved(this);
        }

        /// <summary>The basket grips this piece: it becomes kinematic and follows the basket.</summary>
        public void Capture()
        {
            if (IsRetrieved || Status == FragmentStatus.Captured) return;
            preCaptureLayer = gameObject.layer;
            // Move held stone/fragment off Stone layer so ScopeController collision queries never lock on held cargo.
            gameObject.layer = FragmentLayer();
            Rigidbody rb = GetComponent<Rigidbody>();
            if (rb == null)
            {
                rb = gameObject.AddComponent<Rigidbody>();   // a whole stone has no rigidbody yet
                rb.useGravity = false;
            }
            rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
            rb.linearVelocity = Vector3.zero;                // velocities first: a kinematic body must not be given one
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true;
            rbBody = rb;
            Status = FragmentStatus.Captured;
        }

        /// <summary>The basket lets go: the piece becomes a free rigidbody again.</summary>
        public void Release()
        {
            if (Status != FragmentStatus.Captured || IsRetrieved) return;
            FragmentationSettings s = FragmentManager.Instance.settings;
            Rigidbody rb = GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.isKinematic = false;
                rb.useGravity = false;
                rb.linearDamping = s.linearDamping;
                rb.angularDamping = s.angularDamping;
                rb.maxDepenetrationVelocity = 0.02f;
                rb.sleepThreshold = 1e-9f;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                rb.mass = Mathf.Max(1e-6f, grid.VolumeM3(voxels.Count) * s.densityKgM3);
                rb.WakeUp();
                rbBody = rb;
            }
            IsDroppingOut = false;
            onDropOutComplete = null;
            isFragment = true;
            spawnPoint = transform.position;
            escaped = false;
            ILumenBounds lumen = LumenGuard.Current;
            hasSafe = lumen == null || lumen.IsInsideLumen(transform.position);
            lastSafePos = transform.position;
            Status = FragmentStatus.InSitu;
        }

        /// <summary>
        /// Releases a piece at the distal ureter exit so it visibly drops straight down off the screen
        /// without snapping back into the ureter wall guard, then removes and accounts it as retrieved.
        /// </summary>
        public void ReleaseAndDropOut(Action<StoneBody> onDropCompleted = null)
        {
            if (Status != FragmentStatus.Captured || IsRetrieved) return;
            if (col != null) col.enabled = false;
            Rigidbody rb = GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.isKinematic = false;
                rb.useGravity = false;
                rb.linearDamping = 1.0f;
                rb.angularDamping = 2.0f;
                rb.sleepThreshold = 0f;
                rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
                rb.mass = Mathf.Max(1e-6f, grid != null && voxels != null
                    ? grid.VolumeM3(voxels.Count) * FragmentManager.Instance.settings.densityKgM3
                    : 0.001f);
                rb.linearVelocity = Vector3.down * 0.12f;
                rb.WakeUp();
                rbBody = rb;
            }
            IsDroppingOut = true;
            dropOriginY = transform.position.y;
            dropElapsedS = 0f;
            onDropOutComplete = onDropCompleted;
            isFragment = true;
            spawnPoint = transform.position;
            escaped = false;
            Status = FragmentStatus.InSitu;
        }

        Vector3 WorldToGrid(Vector3 world) { return transform.InverseTransformPoint(world) + frameOrigin; }

        // ---------------------------------------------------------------- physics
        void FixedUpdate()
        {
            if (!isFragment || IsRetrieved || escaped) return;
            if (rbBody == null) rbBody = GetComponent<Rigidbody>();
            if (rbBody == null || rbBody.isKinematic) return;      // a captured piece is kinematic

            if (IsDroppingOut)
            {
                dropElapsedS += Time.fixedDeltaTime;
                rbBody.AddForce(Vector3.down * 1.8f, ForceMode.Acceleration);
                if (dropElapsedS >= 0.85f || (dropOriginY - rbBody.position.y) >= 0.14f)
                {
                    MarkRetrieved();
                    onDropOutComplete?.Invoke(this);
                    Destroy(gameObject);
                }
                return;
            }

            FragmentationSettings s = FragmentManager.Instance.settings;
            if (s.gravityDirection.sqrMagnitude > 1e-6f)
                rbBody.AddForce(s.gravityDirection.normalized * s.effectiveGravity, ForceMode.Acceleration);

            if (fragmentsFollowFlow && (FragmentManager.Existing == null || FragmentManager.Existing.fragmentsFollowFlow))
            {
                FluidSimulationManager fluid = FluidSimulationManager.Current;
                if (fluid != null)
                {
                    float q = fluid.CurrentFlowMlMin;
                    if (q > 1e-4f)
                    {
                        float qScale = q / Mathf.Max(0.1f, s.flowReferenceMlMin);
                        float sizeM = Mathf.Max(0.0005f, MaxExtentM);
                        float invSizeScale = Mathf.Clamp(s.flowReferenceSizeM / sizeM, 0.25f, 3.0f);
                        Vector3 flowAccel = Vector3.zero;

                        Transform tipTr = fluid.FlowTipTransform;
                        if (tipTr != null && s.flowJetRadiusM > 1e-5f)
                        {
                            float dist = Vector3.Distance(rbBody.position, tipTr.position);
                            if (dist < s.flowJetRadiusM)
                            {
                                float falloff = 1f - dist / s.flowJetRadiusM;
                                flowAccel += tipTr.forward * (s.flowJetAccelAtRefMps2 * qScale * invSizeScale * falloff);
                            }
                        }

                        Vector3 driftDir = fluid.ResolveOutflowDirection(rbBody.position);
                        if (driftDir.sqrMagnitude > 1e-6f)
                        {
                            flowAccel += driftDir.normalized * (s.flowDriftAccelAtRefMps2 * qScale * invSizeScale);
                        }

                        float maxA = Mathf.Max(0f, s.flowMaxAccelMps2);
                        if (flowAccel.sqrMagnitude > maxA * maxA)
                        {
                            flowAccel = flowAccel.normalized * maxA;
                        }
                        if (flowAccel.sqrMagnitude > 1e-12f)
                        {
                            rbBody.AddForce(flowAccel, ForceMode.Acceleration);
                        }
                    }
                }
            }

            // wall guard: the lumen wall has no thickness, so a piece can slip through it.
            // Keep the full fragment radius inside the lumen so pieces do not poke out of the wall.
            ILumenBounds lumen = LumenGuard.Current;
            Vector3 pos = rbBody.position;
            if (lumen != null)
            {
                if (enforceRadiusContainment && lumen is ISphereLumenBounds sphereLumen)
                {
                    float guardRadius = Mathf.Clamp(MaxExtentM * 0.45f, 0.0002f, 0.005f);
                    if (sphereLumen.IsSphereInsideLumen(pos, guardRadius))
                    {
                        lastSafePos = pos;
                        hasSafe = true;
                    }
                    else
                    {
                        Vector3 clamped = sphereLumen.ClampInsideLumen(pos, guardRadius);
                        if (!sphereLumen.IsSphereInsideLumen(clamped, guardRadius) && hasSafe)
                        {
                            rbBody.position = lastSafePos;
                            rbBody.linearVelocity = Vector3.zero;
                            rbBody.angularVelocity = Vector3.zero;
                        }
                        else
                        {
                            Vector3 inward = clamped - pos;
                            if (inward.sqrMagnitude > 1e-12f)
                            {
                                rbBody.position = clamped;
                                Vector3 vel = rbBody.linearVelocity;
                                Vector3 outDir = (-inward).normalized;
                                float outSpd = Vector3.Dot(vel, outDir);
                                if (outSpd > 0f) rbBody.linearVelocity = vel - outDir * outSpd;
                                rbBody.angularVelocity *= 0.5f;
                            }
                            else if (hasSafe)
                            {
                                rbBody.position = lastSafePos;
                                rbBody.linearVelocity = Vector3.zero;
                                rbBody.angularVelocity = Vector3.zero;
                            }
                            if (sphereLumen.IsSphereInsideLumen(rbBody.position, guardRadius))
                            {
                                lastSafePos = rbBody.position;
                                hasSafe = true;
                            }
                        }
                        if (!warnedGuard)
                        {
                            warnedGuard = true;
                            Debug.LogWarning("Fragment '" + name + "' reached the lumen wall and was kept inside.");
                        }
                        return;
                    }
                }
                else
                {
                    if (lumen.IsInsideLumen(pos))
                    {
                        lastSafePos = pos;
                        hasSafe = true;
                    }
                    else if (hasSafe)
                    {
                        rbBody.position = lastSafePos;
                        rbBody.linearVelocity = Vector3.zero;
                        rbBody.angularVelocity = Vector3.zero;
                        if (!warnedGuard)
                        {
                            warnedGuard = true;
                            Debug.LogWarning("Fragment '" + name + "' crossed the lumen wall and was put back inside.");
                        }
                        return;
                    }
                }
            }

            if ((pos - spawnPoint).sqrMagnitude > s.escapeDistanceM * s.escapeDistanceM)
            {
                escaped = true;
                rbBody.linearVelocity = Vector3.zero;
                rbBody.isKinematic = true;
                Debug.LogWarning("Fragment '" + name + "' left the anatomy and was frozen.");
            }
        }

        // ---------------------------------------------------------------- update / refresh
        void Update()
        {
            if (grid == null || IsRetrieved) return;
            if ((dirty || pendingSplit) && Time.time >= nextRefresh)
            {
                if (!pendingSplit && !FragmentManager.Instance.TryConsumeRebuildSlot()) return;
                Refresh();
            }
        }

        void Refresh()
        {
            FragmentationSettings s = FragmentManager.Instance.settings;
            nextRefresh = Time.time + s.refreshInterval;
            dirty = false;

            List<HashSet<int>> pieces;
            if (pendingSplit)
            {
                pendingSplit = false;
                damageJ = 0f;
                pieces = grid.VoronoiSplit(voxels, s.PartsFor(VolumeMm3), rng);
            }
            else pieces = grid.Components(voxels);

            int minVox = Mathf.Max(s.minFragmentVoxels,
                                   Mathf.CeilToInt(s.minFragmentVolumeMm3 * 1e-9f / grid.VoxelVolumeM3));
            var kept = new List<HashSet<int>>();
            int dustVox = 0;
            foreach (HashSet<int> p in pieces)
            {
                if (p.Count >= minVox) kept.Add(p);
                else dustVox += p.Count;
            }
            if (dustVox > 0) FragmentManager.Instance.AddDust(grid.VolumeM3(dustVox));

            if (kept.Count == 0) { Vanish(); return; }
            if (kept.Count == 1)
            {
                voxels = kept[0];
                RebuildMesh();
                return;
            }
            SplitInto(kept);
        }

        void SplitInto(List<HashSet<int>> kept)
        {
            FragmentManager fm = FragmentManager.Instance;
            int existingFragments = fm.FragmentCount - (isFragment ? 1 : 0);
            int allowedChildren = Mathf.Max(0, fm.maxFragments - existingFragments);
            if (kept.Count > allowedChildren)
            {
                kept.Sort((a, b) => b.Count.CompareTo(a.Count));
                int overflowVox = 0;
                int overflowCount = kept.Count - allowedChildren;
                for (int i = allowedChildren; i < kept.Count; i++) overflowVox += kept[i].Count;
                if (overflowVox > 0) fm.AddOverflowAsDust((float)grid.VolumeM3(overflowVox), overflowCount);
                kept.RemoveRange(allowedChildren, overflowCount);
            }
            if (kept.Count == 0) { Vanish(); return; }
            if (kept.Count == 1)
            {
                voxels = kept[0];
                RebuildMesh();
                return;
            }

            Vector3 parentCentre = transform.TransformPoint(grid.Centroid(voxels) - frameOrigin);
            Vector3 parentVel = Vector3.zero;
            Rigidbody prb = GetComponent<Rigidbody>();
            if (prb != null && !prb.isKinematic) parentVel = prb.linearVelocity;

            var children = new StoneBody[kept.Count];
            for (int i = 0; i < kept.Count; i++) children[i] = SpawnChild(kept[i], parentVel, parentCentre);

            registered = false;
            fm.Unregister(this);
            fm.NotifySplit(this, children);
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        StoneBody SpawnChild(HashSet<int> set, Vector3 parentVel, Vector3 parentCentreWorld)
        {
            FragmentManager fm = FragmentManager.Instance;
            FragmentationSettings s = fm.settings;

            Vector3 cg = grid.Centroid(set);
            Vector3 pos = transform.TransformPoint(cg - frameOrigin);

            var go = new GameObject(rootStoneId + "_frag" + fm.NextSerial().ToString("D3"));
            go.transform.SetParent(fm.Root, false);
            go.transform.SetPositionAndRotation(pos, transform.rotation);
            go.layer = FragmentLayer();

            go.AddComponent<MeshFilter>();
            go.AddComponent<MeshRenderer>().sharedMaterial = mr.sharedMaterial;
            go.AddComponent<MeshCollider>().convex = true;

            Rigidbody rb = go.AddComponent<Rigidbody>();
            rb.useGravity = false;              // gravity is applied in FixedUpdate (patient frame, buoyancy-reduced)
            rb.sleepThreshold = 1e-9f;          // the default would put slow, tiny fragments to sleep at once
            rb.linearDamping = s.linearDamping;
            rb.angularDamping = s.angularDamping;
            rb.maxDepenetrationVelocity = 0.02f;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

            StoneBody body = go.AddComponent<StoneBody>();
            body.InitFragment(grid, set, cg, rootStoneId, meanHu,
                              new System.Random(s.randomSeed + fm.NextSerial() * 7919));

            Vector3 away = pos - parentCentreWorld;
            Vector3 push = away.sqrMagnitude > 1e-12f ? away.normalized * s.separationSpeed : Vector3.zero;
            rb.linearVelocity = parentVel + push;
            return body;
        }

        void Vanish()
        {
            registered = false;
            FragmentManager.Instance.Unregister(this);
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        // ---------------------------------------------------------------- mesh / mass
        void RebuildMesh()
        {
            Mesh physicsMesh = grid.BuildMesh(voxels, frameOrigin, name);
            Mesh displayMesh = smoothDisplay ? grid.BuildSmoothMesh(voxels, frameOrigin, name + "_Smooth") : physicsMesh;

            if (mf != null) mf.sharedMesh = null;
            if (col != null) col.sharedMesh = null;
            if (ownDisplayMesh != null) Destroy(ownDisplayMesh);
            if (ownMesh != null) Destroy(ownMesh);

            ownMesh = physicsMesh;
            ownDisplayMesh = smoothDisplay ? displayMesh : null;
            cachedExtentMesh = null;
            if (mf != null) mf.sharedMesh = displayMesh;
            if (col != null) col.sharedMesh = physicsMesh;
            ComputeMaxExtentM();

            Rigidbody rb = GetComponent<Rigidbody>();
            if (rb != null && !rb.isKinematic)
            {
                float mass = grid.VolumeM3(voxels.Count) * FragmentManager.Instance.settings.densityKgM3;
                rb.mass = Mathf.Max(1e-6f, mass);       // floor keeps the physics engine stable for tiny pieces
            }
            FragmentManager.Instance.NotifyChanged();
        }

        static int FragmentLayer()
        {
            if (fragmentLayer == -2)
            {
                fragmentLayer = LayerMask.NameToLayer("Fragment");
                if (fragmentLayer < 0)
                {
                    Debug.LogWarning("Layer 'Fragment' does not exist. Fragments use the Default layer and the laser will not find them.");
                    fragmentLayer = 0;
                }
            }
            return fragmentLayer;
        }
    }
}