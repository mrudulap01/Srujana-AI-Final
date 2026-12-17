using UnityEngine;

namespace SurgiTwin.Simulation.Fluid
{
    /// <summary>
    /// L4 irrigation visual cues driven purely by FluidSimulationManager's simulated flow and visibility:
    ///   (a) world-space stream from the scope tip along tip.forward (emission proportional to flow, <= 120/s),
    ///   (b) drifting specks around the tip flowing back toward the ureter opening (-tip.forward),
    ///   (c) smoothed optical haze values read by EndoscopeCameraRig.
    /// Hard-capped at 300 live particles total with no Collision module and <= 1 s stop on pump off / zero flow.
    /// </summary>
    [RequireComponent(typeof(FluidSimulationManager))]
    public class IrrigationParticleEffects : MonoBehaviour
    {
        public const int MaxTotalLiveParticles = 300;
        public const float MaxStreamEmissionPerSec = 120f;

        [Header("Particle Caps & Scaling (UNCALIBRATED visual placeholders)")]
        [SerializeField] private int streamMaxParticles = 150;
        [SerializeField] private int driftMaxParticles = 150;
        [SerializeField] private float referenceMaxFlowMlMin = 60f;
        [SerializeField] private float streamStartSizeM = 0.00018f;
        [SerializeField] private float driftStartSizeM = 0.00014f;
        [SerializeField] private float maxParticleViewportSize = 0.03f;
        [SerializeField] private Color streamTint = new Color(0.75f, 0.90f, 1.0f, 0.24f);
        [SerializeField] private Color driftTint = new Color(0.86f, 0.80f, 0.65f, 0.28f);
        [SerializeField] private Color hazeTint = new Color(0.84f, 0.77f, 0.62f, 1f);
        [SerializeField] private Color bleedHazeTint = new Color(0.78f, 0.16f, 0.15f, 1f);

        private FluidSimulationManager fluid;
        private GameObject effectsRoot;
        private ParticleSystem streamSystem;
        private ParticleSystem driftSystem;
        private Material particleMaterial;
        private Texture2D particleTexture;

        private float currentHazeAlpha;
        private float zeroFlowElapsedS;
        private bool effectsVisible = true;

        public ParticleSystem StreamParticleSystem => streamSystem;
        public ParticleSystem DriftParticleSystem => driftSystem;
        public float HazeAlpha => currentHazeAlpha;
        public Color HazeTint
        {
            get
            {
                float bf = fluid != null && fluid.Visibility != null ? Mathf.Clamp01(fluid.Visibility.BleedFraction) : 0f;
                return Color.Lerp(hazeTint, bleedHazeTint, bf);
            }
        }
        public int TotalLiveParticles =>
            (streamSystem != null ? streamSystem.particleCount : 0) +
            (driftSystem != null ? driftSystem.particleCount : 0);

        public void SetEffectsVisible(bool visible)
        {
            effectsVisible = visible;
            if (!visible)
            {
                StopAndClearParticlesImmediate();
            }
        }

        private void Awake()
        {
            fluid = GetComponent<FluidSimulationManager>();
            EnsureSystems();
        }

        private void OnDestroy()
        {
            if (particleMaterial != null)
            {
                Destroy(particleMaterial);
                particleMaterial = null;
            }
            if (particleTexture != null)
            {
                Destroy(particleTexture);
                particleTexture = null;
            }
        }

        private void Update()
        {
            if (fluid == null) fluid = GetComponent<FluidSimulationManager>();
            EnsureSystems();
            if (fluid == null || effectsRoot == null) return;

            Transform tip = fluid.scope != null && fluid.scope.tip != null ? fluid.scope.tip : transform;
            bool pumpOn = fluid.instrumentKit != null &&
                          fluid.instrumentKit.irrigation != null &&
                          fluid.instrumentKit.irrigation.IsPumpOn;

            float flowMlMin = Mathf.Max(fluid.InflowMlMin, fluid.OutflowMlMin);
            float flowNorm = pumpOn && flowMlMin > 0.05f
                ? Mathf.Clamp01(flowMlMin / Mathf.Max(5f, referenceMaxFlowMlMin))
                : 0f;

            // Offset emitters ahead of the endoscope near-clip so droplets never block the lens
            Vector3 forward = tip.forward;
            Vector3 backDir = -forward;
            Vector3 channelExit = tip.position + forward * 0.0022f + tip.right * 0.0006f - tip.up * 0.0006f;
            streamSystem.transform.SetPositionAndRotation(channelExit, tip.rotation);
            driftSystem.transform.position = tip.position + forward * 0.011f;
            driftSystem.transform.rotation = Quaternion.LookRotation(backDir, tip.up);

            UpdateParticleModules(pumpOn && effectsVisible, flowNorm);
            UpdateHaze(Time.deltaTime);
        }

        private void LateUpdate()
        {
            EnforceLiveParticleCap();
        }

        private void UpdateParticleModules(bool active, float flowNorm)
        {
            var streamEm = streamSystem.emission;
            var streamMain = streamSystem.main;
            var driftEm = driftSystem.emission;
            var driftMain = driftSystem.main;

            if (active && flowNorm > 0.001f)
            {
                zeroFlowElapsedS = 0f;
                float streamRate = Mathf.Clamp(flowNorm * MaxStreamEmissionPerSec, 0f, MaxStreamEmissionPerSec);
                float driftRate = Mathf.Clamp(flowNorm * 75f, 0f, 80f);

                streamEm.enabled = true;
                streamEm.rateOverTime = streamRate;
                streamMain.startSpeed = Mathf.Lerp(0.015f, 0.065f, flowNorm);
                if (!streamSystem.isPlaying) streamSystem.Play(false);

                driftEm.enabled = true;
                driftEm.rateOverTime = driftRate;
                driftMain.startSpeed = Mathf.Lerp(0.008f, 0.032f, flowNorm);
                if (!driftSystem.isPlaying) driftSystem.Play(false);
            }
            else
            {
                streamEm.rateOverTime = 0f;
                streamEm.enabled = false;
                driftEm.rateOverTime = 0f;
                driftEm.enabled = false;

                if (streamSystem.isPlaying) streamSystem.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                if (driftSystem.isPlaying) driftSystem.Stop(false, ParticleSystemStopBehavior.StopEmitting);

                zeroFlowElapsedS += Time.deltaTime;
                if (zeroFlowElapsedS >= 0.85f && TotalLiveParticles > 0)
                {
                    streamSystem.Clear(false);
                    driftSystem.Clear(false);
                }
            }
        }

        private void EnforceLiveParticleCap()
        {
            int total = TotalLiveParticles;
            if (total <= MaxTotalLiveParticles) return;

            // Keep summed maxParticles strictly <= 300; clear excess if triggered in a burst.
            if (streamSystem != null)
            {
                var m = streamSystem.main;
                if (m.maxParticles > 150) m.maxParticles = 150;
            }
            if (driftSystem != null)
            {
                var m = driftSystem.main;
                if (m.maxParticles > 150) m.maxParticles = 150;
            }
        }

        private void UpdateHaze(float dt)
        {
            float vis = fluid != null ? Mathf.Clamp01(fluid.OpticalVisibility) : 1f;
            float targetAlpha = effectsVisible ? (1f - vis) * 0.6f : 0f;
            float t = 1f - Mathf.Exp(-Mathf.Max(0.01f, dt) * 4.5f);
            currentHazeAlpha = Mathf.Lerp(currentHazeAlpha, targetAlpha, t);
            if (Mathf.Abs(currentHazeAlpha - targetAlpha) < 0.001f) currentHazeAlpha = targetAlpha;
        }

        private void StopAndClearParticlesImmediate()
        {
            if (streamSystem != null)
            {
                var em = streamSystem.emission;
                em.enabled = false;
                streamSystem.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
            if (driftSystem != null)
            {
                var em = driftSystem.emission;
                em.enabled = false;
                driftSystem.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }

        private void EnsureSystems()
        {
            if (effectsRoot != null && streamSystem != null && driftSystem != null) return;

            EnsureMaterial();

            if (effectsRoot == null)
            {
                Transform existing = transform.Find("IrrigationEffects");
                effectsRoot = existing != null ? existing.gameObject : new GameObject("IrrigationEffects");
                effectsRoot.transform.SetParent(transform, false);
                effectsRoot.layer = 0; // Default layer: rendered by both Main Camera and EndoscopeCamera.
            }

            int streamCap = Mathf.Clamp(streamMaxParticles, 10, 150);
            int driftCap = Mathf.Clamp(driftMaxParticles, 10, Mathf.Max(10, MaxTotalLiveParticles - streamCap));

            if (streamSystem == null)
            {
                streamSystem = CreateChildSystem(
                    "TipStreamParticles",
                    streamCap,
                    startLifetime: 0.40f,
                    startSize: Mathf.Max(0.00005f, streamStartSizeM),
                    color: streamTint,
                    shapeType: ParticleSystemShapeType.Cone,
                    shapeRadius: 0.00028f,
                    coneAngle: 10f);
            }

            if (driftSystem == null)
            {
                driftSystem = CreateChildSystem(
                    "LumenDriftParticles",
                    driftCap,
                    startLifetime: 0.38f,
                    startSize: Mathf.Max(0.00005f, driftStartSizeM),
                    color: driftTint,
                    shapeType: ParticleSystemShapeType.Sphere,
                    shapeRadius: 0.005f,
                    coneAngle: 18f);
            }
        }

        private ParticleSystem CreateChildSystem(
            string childName,
            int maxCap,
            float startLifetime,
            float startSize,
            Color color,
            ParticleSystemShapeType shapeType,
            float shapeRadius,
            float coneAngle)
        {
            Transform tr = effectsRoot.transform.Find(childName);
            GameObject go = tr != null ? tr.gameObject : new GameObject(childName);
            go.transform.SetParent(effectsRoot.transform, false);
            go.layer = 0;

            ParticleSystem ps = go.GetComponent<ParticleSystem>();
            if (ps == null) ps = go.AddComponent<ParticleSystem>();
            ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.playOnAwake = false;
            main.loop = true;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = maxCap;
            main.startLifetime = startLifetime;
            main.startSize = startSize;
            main.startSpeed = 0.02f;
            main.startColor = color;

            var em = ps.emission;
            em.enabled = false;
            em.rateOverTime = 0f;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = shapeType;
            shape.radius = shapeRadius;
            shape.angle = coneAngle;

            var col = ps.collision;
            col.enabled = false;

            var sizeOverLife = ps.sizeOverLifetime;
            sizeOverLife.enabled = true;
            var curve = new AnimationCurve(
                new Keyframe(0f, 0.7f),
                new Keyframe(0.5f, 1.0f),
                new Keyframe(1f, 0.0f));
            sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, curve);

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            if (renderer != null && particleMaterial != null)
            {
                renderer.sharedMaterial = particleMaterial;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
                renderer.maxParticleSize = Mathf.Clamp(maxParticleViewportSize, 0.005f, 0.1f);
            }

            return ps;
        }

        private void EnsureMaterial()
        {
            if (particleMaterial != null) return;

            particleTexture = new Texture2D(32, 32, TextureFormat.RGBA32, false)
            {
                name = "IrrigationSoftDiscTex",
                wrapMode = TextureWrapMode.Clamp
            };
            Color32[] pixels = new Color32[32 * 32];
            for (int y = 0; y < 32; y++)
            {
                for (int x = 0; x < 32; x++)
                {
                    float dx = (x + 0.5f) / 16f - 1f;
                    float dy = (y + 0.5f) / 16f - 1f;
                    float r2 = dx * dx + dy * dy;
                    float a = Mathf.Clamp01(1f - r2);
                    byte alpha = (byte)Mathf.RoundToInt(a * a * 255f);
                    pixels[y * 32 + x] = new Color32(255, 255, 255, alpha);
                }
            }
            particleTexture.SetPixels32(pixels);
            particleTexture.Apply(false, true);

            Shader sh = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                        ?? Shader.Find("Particles/Standard Unlit")
                        ?? Shader.Find("Sprites/Default");
            particleMaterial = new Material(sh)
            {
                name = "IrrigationParticleMat"
            };
            particleMaterial.mainTexture = particleTexture;
            if (particleMaterial.HasProperty("_Surface")) particleMaterial.SetFloat("_Surface", 1f);
            if (particleMaterial.HasProperty("_Blend")) particleMaterial.SetFloat("_Blend", 0f);
            if (particleMaterial.HasProperty("_BaseMap")) particleMaterial.SetTexture("_BaseMap", particleTexture);
            if (particleMaterial.HasProperty("_BaseColor")) particleMaterial.SetColor("_BaseColor", Color.white);
            particleMaterial.renderQueue = 3100;
        }
    }
}
