using System;
using System.Collections.Generic;
using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using UnityEngine;

namespace SurgiTwin.Simulation.Tissue
{
    /// <summary>
    /// Placeholder thresholds and rates for simplified ureteral/calyceal mucosal irritation,
    /// bleeding, and distension. EVERY number is an UNCALIBRATED placeholder for research use only.
    /// No tissue deformation, perforation, or clinical injury outcomes are modelled.
    /// </summary>
    [Serializable]
    public class TissueSettings
    {
        [Header("Reproducibility (UNCALIBRATED placeholder)")]
        [Tooltip("Fixed PRNG seed so bleed volumes and particle dispersion are repeatable.")]
        public int randomSeed = 4242;

        [Header("Irritation & Stress (UNCALIBRATED placeholders)")]
        [Tooltip("Base stress added by a gentle wall contact (below bleedStressThreshold).")]
        public float contactBaseStress = 0.20f;
        [Tooltip("Additional stress per m/s of recent tip impact speed on wall contact.")]
        public float contactSpeedStressScale = 22.0f;
        [Tooltip("Tip speed threshold in m/s below which contact stays gentle.")]
        public float gentleContactSpeedMps = 0.015f;
        [Tooltip("Exponential/linear irritation decay rate per second.")]
        public float stressDecayPerSec = 0.35f;
        [Tooltip("Stress added per Joule of laser energy delivered onto tissue.")]
        public float laserEnergyPerStress = 0.90f;
        [Tooltip("Irritation score above which a bleed event can trigger.")]
        public float bleedStressThreshold = 1.0f;
        [Tooltip("Single/cumulative laser energy on tissue (J) above which a bleed triggers.")]
        public float bleedLaserThresholdJ = 0.8f;
        [Tooltip("Threshold above which tissue_stress_warning is emitted.")]
        public float warningIrritationThreshold = 0.9f;
        [Tooltip("Minimum interval in seconds between repeated local warning events.")]
        public float warningMinIntervalS = 2.0f;

        [Header("Bleeding & Obscurant (UNCALIBRATED placeholders)")]
        [Tooltip("Initial bleed flow rate in mm^3/s when a bleed event starts.")]
        public float bleedBaseRateMm3PerSec = 2.0f;
        [Tooltip("Maximum cumulative active bleed rate in mm^3/s.")]
        public float bleedMaxRateMm3PerSec = 6.0f;
        [Tooltip("Natural coagulation / self-decay rate per second of active bleeding.")]
        public float bleedSelfDecayPerSec = 0.18f;
        [Tooltip("Additional bleed decay per (mL/min) of irrigation outflow Q.")]
        public float bleedOutflowClearancePerMlMin = 0.03f;
        [Tooltip("Fraction of bleed volume passed as obscurant to VisibilityModel.")]
        public float bleedObscurantScale = 1.0f;
        [Tooltip("Minimum seconds between discrete bleeding_event emissions.")]
        public float bleedCooldownS = 1.25f;

        [Header("Visual Pool (display-only UNCALIBRATED placeholders)")]
        [Tooltip("Wall decal fade lifetime in seconds.")]
        public float decalLifetimeS = 60f;
        [Tooltip("Diameter of each circular wall bleed spot in metres.")]
        public float decalSizeM = 0.0055f;
        [Tooltip("Maximum live red particles emitted by active bleeding.")]
        public int maxBleedParticles = 96;
    }

    /// <summary>
    /// Simplified lumped mucosal irritation and bleeding component attached to the Scope.
    /// Subscribes to ScopeController.WallContact and LaserMachine.PulsesDelivered (onTissue),
    /// feeds VisibilityModel.AddObscurant, drives FluidSimulationManager distensibleUreter,
    /// renders pooled wall decals (pool=40, fade 60s) and red bleed particles, and emits local-only events.
    /// </summary>
    [RequireComponent(typeof(ScopeController))]
    public class TissueSystem : MonoBehaviour
    {
        public const int DecalPoolSize = 40;

        [Header("Feature Flags")]
        public bool bleedingEnabled = true;
        public bool showBleedVisuals = true;
        public bool distensibleUreter = true;

        [Header("Configuration (UNCALIBRATED placeholders)")]
        public TissueSettings settings = new TissueSettings();

        [Header("References & Material Assets")]
        public ScopeController scope;
        public LaserMachine laser;
        public FluidSimulationManager fluid;
        public Material bleedParticleMaterial;
        public Material bleedDecalMaterial;

        public float IrritationScore { get; private set; }
        public float MaxIrritation { get; private set; }
        public float BleedRateMm3PerSec { get; private set; }
        public float TotalBleedMm3 { get; private set; }
        public int BleedingEventCount { get; private set; }

        public event Action<int, float> BleedStarted;
        public event Action<string, string, Vector3, Dictionary<string, object>> LocalTelemetryEmitted;

        private struct DecalSlot
        {
            public GameObject go;
            public MeshRenderer renderer;
            public float ageS;
            public bool active;
        }

        private readonly DecalSlot[] decalPool = new DecalSlot[DecalPoolSize];
        private readonly Dictionary<string, object> eventParamBuf = new Dictionary<string, object>(4);
        private Mesh decalQuadMesh;
        private Texture2D softCircleTex;
        private MaterialPropertyBlock decalPropBlock;
        private ParticleSystem bleedParticles;
        private Transform visualsRoot;

        private System.Random rng;
        private float pendingLaserTissueJ;
        private float nextBleedAllowedTimeS;
        private float nextWarningAllowedTimeS;
        private bool warningActive;

        private bool hasPrevTip;
        private Vector3 prevTipPos;
        private float prevDepth;
        private float prevArt;
        private float recentPeakSpeedMps;
        private int shaderColorPropId;
        private int shaderBaseColorPropId;

        private void Awake()
        {
            shaderColorPropId = Shader.PropertyToID("_Color");
            shaderBaseColorPropId = Shader.PropertyToID("_BaseColor");
            decalPropBlock = new MaterialPropertyBlock();
            ResolveDependencies();
            ResetSystem();
            EnsureVisuals();
        }

        private void OnEnable()
        {
            ResolveDependencies();
            HookSources(true);
        }

        private void OnDisable()
        {
            HookSources(false);
        }

        private void OnDestroy()
        {
            HookSources(false);
            if (decalQuadMesh != null)
            {
                Destroy(decalQuadMesh);
                decalQuadMesh = null;
            }
            if (softCircleTex != null)
            {
                Destroy(softCircleTex);
                softCircleTex = null;
            }
        }

        public void ResolveDependencies()
        {
            if (scope == null) scope = GetComponent<ScopeController>();
            if (laser == null) laser = GetComponent<LaserMachine>();
            if (fluid == null) fluid = GetComponent<FluidSimulationManager>();
        }

        public void ResetSystem()
        {
            rng = new System.Random(settings != null ? settings.randomSeed : 4242);
            IrritationScore = 0f;
            MaxIrritation = 0f;
            BleedRateMm3PerSec = 0f;
            TotalBleedMm3 = 0f;
            BleedingEventCount = 0;
            pendingLaserTissueJ = 0f;
            nextBleedAllowedTimeS = 0f;
            nextWarningAllowedTimeS = 0f;
            warningActive = false;
            hasPrevTip = false;
            recentPeakSpeedMps = 0f;

            for (int i = 0; i < DecalPoolSize; i++)
            {
                decalPool[i].active = false;
                decalPool[i].ageS = 0f;
                if (decalPool[i].go != null) decalPool[i].go.SetActive(false);
            }
            if (bleedParticles != null)
            {
                bleedParticles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }

        private void HookSources(bool sub)
        {
            if (scope != null)
            {
                scope.WallContact -= HandleWallContact;
                if (sub) scope.WallContact += HandleWallContact;
            }
            if (laser != null)
            {
                laser.PulsesDelivered -= HandlePulsesDelivered;
                if (sub) laser.PulsesDelivered += HandlePulsesDelivered;
            }
        }

        private void LateUpdate()
        {
            if (scope != null && scope.tip != null)
            {
                float dt = Time.deltaTime;
                Vector3 curPos = scope.tip.position;
                if (hasPrevTip && dt > 1e-5f)
                {
                    float tipDist = Vector3.Distance(curPos, prevTipPos);
                    float depthSpeed = Mathf.Abs(scope.Depth - prevDepth) / dt;
                    float artSpeed = Mathf.Abs(scope.Articulation - prevArt) * Mathf.Deg2Rad * Mathf.Max(0.01f, scope.bendLength) / dt;
                    float instSpeed = Mathf.Max(tipDist / dt, Mathf.Max(depthSpeed, artSpeed));
                    recentPeakSpeedMps = Mathf.Max(recentPeakSpeedMps * Mathf.Exp(-dt * 8f), instSpeed);
                }
                prevTipPos = curPos;
                prevDepth = scope.Depth;
                prevArt = scope.Articulation;
                hasPrevTip = true;
            }

            UpdateVisuals(Time.deltaTime);
        }

        private void FixedUpdate()
        {
            StepTissue(Time.fixedDeltaTime, Time.time);
        }

        public void StepTissue(float dt, float currentTimeS)
        {
            if (dt <= 0f || settings == null) return;

            if (IrritationScore > 0f)
            {
                IrritationScore = Mathf.Max(0f, IrritationScore - settings.stressDecayPerSec * dt);
            }

            if (bleedingEnabled && BleedRateMm3PerSec > 1e-5f)
            {
                float stepBleedMm3 = BleedRateMm3PerSec * dt;
                TotalBleedMm3 += stepBleedMm3;

                if (fluid != null && fluid.Visibility != null)
                {
                    fluid.Visibility.AddObscurant(stepBleedMm3 * Mathf.Max(0f, settings.bleedObscurantScale));
                }

                float flowMlMin = fluid != null ? fluid.CurrentFlowMlMin : 0f;
                float decayRate = Mathf.Max(0f, settings.bleedSelfDecayPerSec)
                                + Mathf.Max(0f, settings.bleedOutflowClearancePerMlMin) * flowMlMin;
                BleedRateMm3PerSec *= Mathf.Exp(-decayRate * dt);
                if (BleedRateMm3PerSec < 0.005f) BleedRateMm3PerSec = 0f;
            }
            else if (!bleedingEnabled)
            {
                BleedRateMm3PerSec = 0f;
            }

            if (IrritationScore < settings.warningIrritationThreshold * 0.85f)
            {
                warningActive = false;
            }

            _ = currentTimeS;
        }

        /// <summary>Handles wall contact using recent scope speed; exposed cleanly for deterministic tests.</summary>
        public void NotifyWallContact(ScopeContact contact, float impactSpeedMps)
        {
            if (settings == null) return;
            float speed = Mathf.Max(0f, impactSpeedMps);
            float excessSpeed = Mathf.Max(0f, speed - settings.gentleContactSpeedMps);
            float stress = settings.contactBaseStress + excessSpeed * settings.contactSpeedStressScale;
            AddStress(stress, contact.point, Time.time, allowBleedTrigger: excessSpeed > 0f || (IrritationScore + stress) >= settings.bleedStressThreshold);
        }

        private void HandleWallContact(ScopeContact contact)
        {
            float cmdSpeed = scope != null && scope.advanceSpeed > 0f ? recentPeakSpeedMps : recentPeakSpeedMps;
            NotifyWallContact(contact, cmdSpeed);
        }

        private void HandlePulsesDelivered(LaserPulseBatch batch)
        {
            if (settings == null || !batch.onTissue) return;
            float energyJ = batch.TotalEnergyJ;
            if (energyJ <= 0f) return;

            pendingLaserTissueJ += energyJ;
            float stress = energyJ * settings.laserEnergyPerStress;
            bool thresholdHit = pendingLaserTissueJ >= settings.bleedLaserThresholdJ
                             || (IrritationScore + stress) >= settings.bleedStressThreshold;
            AddStress(stress, batch.fibreTip + batch.direction * Mathf.Max(0f, batch.distance), Time.time, thresholdHit);
        }

        private void AddStress(float amount, Vector3 hitWorld, float nowS, bool allowBleedTrigger)
        {
            if (amount <= 0f || settings == null) return;
            IrritationScore += amount;
            if (IrritationScore > MaxIrritation) MaxIrritation = IrritationScore;

            if (IrritationScore >= settings.warningIrritationThreshold && !warningActive && nowS >= nextWarningAllowedTimeS)
            {
                warningActive = true;
                nextWarningAllowedTimeS = nowS + Mathf.Max(0.25f, settings.warningMinIntervalS);
                eventParamBuf.Clear();
                eventParamBuf["irritation_score"] = Mathf.Round(IrritationScore * 100f) / 100f;
                eventParamBuf["simulated"] = true;
                LocalTelemetryEmitted?.Invoke("tissue_stress_warning", "tissue_system", hitWorld, new Dictionary<string, object>(eventParamBuf));
            }

            if (bleedingEnabled && allowBleedTrigger && nowS >= nextBleedAllowedTimeS &&
                (IrritationScore >= settings.bleedStressThreshold || pendingLaserTissueJ >= settings.bleedLaserThresholdJ))
            {
                TriggerBleed(hitWorld, nowS);
            }
        }

        private void TriggerBleed(Vector3 hitWorld, float nowS)
        {
            if (rng == null) rng = new System.Random(settings != null ? settings.randomSeed : 4242);
            pendingLaserTissueJ = 0f;
            nextBleedAllowedTimeS = nowS + Mathf.Max(0.1f, settings.bleedCooldownS);

            float jitter = 0.85f + (float)rng.NextDouble() * 0.30f;
            float addedRate = settings.bleedBaseRateMm3PerSec * jitter;
            BleedRateMm3PerSec = Mathf.Min(settings.bleedMaxRateMm3PerSec, BleedRateMm3PerSec + addedRate);
            BleedingEventCount++;

            if (showBleedVisuals)
            {
                SpawnDecal(hitWorld);
                MoveParticleEmitter(hitWorld);
            }

            BleedStarted?.Invoke(BleedingEventCount, addedRate);

            eventParamBuf.Clear();
            eventParamBuf["bleed_rate_mm3_s"] = Mathf.Round(addedRate * 100f) / 100f;
            eventParamBuf["total_bleed_mm3"] = Mathf.Round(TotalBleedMm3 * 100f) / 100f;
            eventParamBuf["irritation_score"] = Mathf.Round(IrritationScore * 100f) / 100f;
            eventParamBuf["simulated"] = true;
            LocalTelemetryEmitted?.Invoke("bleeding_event", "tissue_system", hitWorld, new Dictionary<string, object>(eventParamBuf));
        }

        public Dictionary<string, object> BuildSessionResultsDictionary()
        {
            return new Dictionary<string, object>
            {
                ["bleeding_events"] = BleedingEventCount,
                ["total_bleed_mm3"] = Math.Round(TotalBleedMm3, 3),
                ["max_irritation"] = Math.Round(MaxIrritation, 3)
            };
        }

        // ------------------------------------------------------------------ visuals (pooled, zero runtime Shader.Find)
        private void EnsureVisuals()
        {
            if (visualsRoot == null)
            {
                Transform existing = transform.Find("TissueBleedVisuals");
                visualsRoot = existing != null ? existing : new GameObject("TissueBleedVisuals").transform;
                visualsRoot.SetParent(transform, false);
                visualsRoot.gameObject.layer = 0;
            }

            if (bleedParticleMaterial == null)
                bleedParticleMaterial = Resources.Load<Material>("TissueBleedParticle");
            if (bleedDecalMaterial == null)
                bleedDecalMaterial = Resources.Load<Material>("TissueBleedDecal");

            if (softCircleTex == null)
            {
                softCircleTex = BuildSoftDiscTexture();
            }
            if (bleedParticleMaterial != null)
            {
                if (bleedParticleMaterial.HasProperty("_BaseMap") && bleedParticleMaterial.GetTexture("_BaseMap") == null)
                    bleedParticleMaterial.SetTexture("_BaseMap", softCircleTex);
                if (bleedParticleMaterial.mainTexture == null)
                    bleedParticleMaterial.mainTexture = softCircleTex;
            }
            if (bleedDecalMaterial != null)
            {
                if (bleedDecalMaterial.HasProperty("_BaseMap") && bleedDecalMaterial.GetTexture("_BaseMap") == null)
                    bleedDecalMaterial.SetTexture("_BaseMap", softCircleTex);
                if (bleedDecalMaterial.mainTexture == null)
                    bleedDecalMaterial.mainTexture = softCircleTex;
                if (bleedDecalMaterial.HasProperty("_Cull"))
                    bleedDecalMaterial.SetFloat("_Cull", 0f);
            }

            if (decalQuadMesh == null)
            {
                decalQuadMesh = BuildQuadMesh();
            }

            for (int i = 0; i < DecalPoolSize; i++)
            {
                if (decalPool[i].go != null) continue;
                var go = new GameObject($"BleedDecal_{i:D2}");
                go.transform.SetParent(visualsRoot, false);
                go.layer = 0;
                var mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = decalQuadMesh;
                var mr = go.AddComponent<MeshRenderer>();
                if (bleedDecalMaterial != null) mr.sharedMaterial = bleedDecalMaterial;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                go.SetActive(false);

                decalPool[i].go = go;
                decalPool[i].renderer = mr;
                decalPool[i].active = false;
                decalPool[i].ageS = 0f;
            }

            if (bleedParticles == null)
            {
                Transform pt = visualsRoot.Find("BleedCloudParticles");
                GameObject pgo = pt != null ? pt.gameObject : new GameObject("BleedCloudParticles");
                pgo.transform.SetParent(visualsRoot, false);
                pgo.layer = 0;

                bleedParticles = pgo.GetComponent<ParticleSystem>();
                if (bleedParticles == null) bleedParticles = pgo.AddComponent<ParticleSystem>();
                bleedParticles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);

                var main = bleedParticles.main;
                main.playOnAwake = false;
                main.loop = true;
                main.simulationSpace = ParticleSystemSimulationSpace.World;
                main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
                main.maxParticles = settings != null ? Mathf.Clamp(settings.maxBleedParticles, 16, 128) : 96;
                main.startLifetime = 1.1f;
                main.startSize = 0.0022f;
                main.startSpeed = 0.011f;
                main.startColor = new Color(0.85f, 0.06f, 0.06f, 0.90f);

                var em = bleedParticles.emission;
                em.enabled = false;
                em.rateOverTime = 0f;

                var sh = bleedParticles.shape;
                sh.enabled = true;
                sh.shapeType = ParticleSystemShapeType.Sphere;
                sh.radius = 0.0015f;

                var col = bleedParticles.collision;
                col.enabled = false;

                var pr = pgo.GetComponent<ParticleSystemRenderer>();
                if (pr != null)
                {
                    if (bleedParticleMaterial != null) pr.sharedMaterial = bleedParticleMaterial;
                    pr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    pr.receiveShadows = false;
                    pr.renderMode = ParticleSystemRenderMode.Billboard;
                }
            }
        }

        private void SpawnDecal(Vector3 hitWorld)
        {
            EnsureVisuals();
            int slot = -1;
            float oldest = -1f;
            for (int i = 0; i < DecalPoolSize; i++)
            {
                if (!decalPool[i].active)
                {
                    slot = i;
                    break;
                }
                if (decalPool[i].ageS > oldest)
                {
                    oldest = decalPool[i].ageS;
                    slot = i;
                }
            }
            if (slot < 0) slot = 0;

            Vector3 viewPos = scope != null && scope.tip != null ? scope.tip.position : hitWorld + Vector3.up * 0.01f;
            Vector3 toScope = viewPos - hitWorld;
            Vector3 nrm = toScope.sqrMagnitude > 1e-8f ? toScope.normalized : Vector3.back;

            ref DecalSlot ds = ref decalPool[slot];
            float size = settings != null ? Mathf.Max(0.001f, settings.decalSizeM) : 0.0055f;
            ds.go.transform.position = hitWorld + nrm * 0.00025f;
            ds.go.transform.rotation = Quaternion.LookRotation(nrm, Vector3.up);
            ds.go.transform.localScale = new Vector3(size, size, size);
            ds.ageS = 0f;
            ds.active = true;
            ds.go.SetActive(true);
            ApplyDecalAlpha(ds.renderer, 0.88f);
        }

        private void MoveParticleEmitter(Vector3 hitWorld)
        {
            EnsureVisuals();
            if (bleedParticles != null)
            {
                Vector3 viewPos = scope != null && scope.tip != null ? scope.tip.position : hitWorld;
                Vector3 toScope = viewPos - hitWorld;
                Vector3 nrm = toScope.sqrMagnitude > 1e-8f ? toScope.normalized : Vector3.zero;
                bleedParticles.transform.position = hitWorld + nrm * 0.0006f;
            }
        }

        private void UpdateVisuals(float dt)
        {
            if (bleedParticles != null)
            {
                bool activeCloud = showBleedVisuals && bleedingEnabled && BleedRateMm3PerSec > 0.02f;
                var em = bleedParticles.emission;
                if (activeCloud)
                {
                    float rate = Mathf.Clamp(BleedRateMm3PerSec * 22f, 12f, 72f);
                    em.enabled = true;
                    em.rateOverTime = rate;
                    if (!bleedParticles.isPlaying) bleedParticles.Play(false);
                }
                else
                {
                    em.rateOverTime = 0f;
                    em.enabled = false;
                    if (bleedParticles.isPlaying) bleedParticles.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                }
            }

            float life = settings != null ? Mathf.Max(1f, settings.decalLifetimeS) : 60f;
            for (int i = 0; i < DecalPoolSize; i++)
            {
                if (!decalPool[i].active) continue;
                decalPool[i].ageS += dt;
                if (!showBleedVisuals || decalPool[i].ageS >= life)
                {
                    decalPool[i].active = false;
                    if (decalPool[i].go != null) decalPool[i].go.SetActive(false);
                    continue;
                }
                float alpha = 0.78f * (1f - decalPool[i].ageS / life);
                ApplyDecalAlpha(decalPool[i].renderer, alpha);
            }
        }

        private void ApplyDecalAlpha(MeshRenderer mr, float alpha)
        {
            if (mr == null || decalPropBlock == null) return;
            var c = new Color(0.70f, 0.05f, 0.05f, Mathf.Clamp01(alpha));
            decalPropBlock.SetColor(shaderBaseColorPropId, c);
            decalPropBlock.SetColor(shaderColorPropId, c);
            mr.SetPropertyBlock(decalPropBlock);
        }

        private static Mesh BuildQuadMesh()
        {
            var m = new Mesh { name = "TissueBleedDecalQuad" };
            m.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3( 0.5f, -0.5f, 0f),
                new Vector3( 0.5f,  0.5f, 0f),
                new Vector3(-0.5f,  0.5f, 0f)
            };
            m.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f)
            };
            m.triangles = new[] { 0, 2, 1, 0, 3, 2, 0, 1, 2, 0, 2, 3 };
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        private static Texture2D BuildSoftDiscTexture()
        {
            var tex = new Texture2D(32, 32, TextureFormat.RGBA32, false)
            {
                name = "TissueBleedDiscTex",
                wrapMode = TextureWrapMode.Clamp
            };
            var px = new Color32[32 * 32];
            for (int y = 0; y < 32; y++)
            {
                for (int x = 0; x < 32; x++)
                {
                    float dx = (x + 0.5f) / 16f - 1f;
                    float dy = (y + 0.5f) / 16f - 1f;
                    float a = Mathf.Clamp01(1f - (dx * dx + dy * dy));
                    px[y * 32 + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Pow(a, 1.4f) * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }
    }
}
