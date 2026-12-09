using System;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Navigation;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SurgiTwin.Simulation.Accessories
{
    /// <summary>
    /// Double-J ureteral stent placed along the main ureteric path with a proximal curl in the pelvis hub
    /// and distal end at path start (depth 0). Key J toggles placement.
    /// When requireScopeWithdrawnForStent = true, requires Scope.Depth <= settings.stentMaxScopeDepthM (1 cm).
    /// All dimensions are UNCALIBRATED placeholders.
    /// </summary>
    public class DJStentController : MonoBehaviour
    {
        public const string AccessoryId = "dj_stent";
        private const int ShaftPoints = 28;
        private const int CurlPoints = 18;

        [Header("References")]
        public ScopeController scope;
        public AccessorySettings settings = new AccessorySettings();

        [Header("Input & Preconditions")]
        public Key toggleKey = Key.J;
        public bool inputEnabled = true;
        public bool requireScopeWithdrawnForStent = false;

        public event Action<string> AccessoryPlaced;
        public event Action<string> AccessoryRemoved;

        public bool IsPlaced { get; private set; }
        public string LastBlockReason { get; private set; } = "";

        private LineRenderer stentLine;
        private Material stentMat;
        private readonly Vector3[] posBuf = new Vector3[ShaftPoints + CurlPoints];

        private void Awake()
        {
            if (scope == null) scope = GetComponent<ScopeController>();
            BuildVisual();
        }

        private void OnDestroy()
        {
            if (stentMat != null) Destroy(stentMat);
        }

        private void Update()
        {
            Keyboard kb = Keyboard.current;
            if (inputEnabled && kb != null && kb[toggleKey].wasPressedThisFrame)
            {
                Toggle();
            }
        }

        public bool Toggle()
        {
            return IsPlaced ? Remove() : Place();
        }

        public bool Place()
        {
            if (IsPlaced) return true;
            LastBlockReason = "";

            if (requireScopeWithdrawnForStent && scope != null && scope.Depth > settings.stentMaxScopeDepthM + 0.0005f)
            {
                LastBlockReason = $"Withdraw scope to <= {settings.stentMaxScopeDepthM * 100f:F1} cm before placing DJ stent.";
                Debug.LogWarning("[DJStent] " + LastBlockReason);
                return false;
            }

            CenterlinePath trunk = ResolveTrunkPath();
            if (trunk == null || !trunk.IsValid)
            {
                LastBlockReason = "No valid main centerline path available for stent.";
                Debug.LogWarning("[DJStent] " + LastBlockReason);
                return false;
            }

            float hubDepth = scope != null && scope.network != null ? scope.network.JunctionDepth(trunk) : trunk.Length;
            float clampedHub = Mathf.Clamp(hubDepth, 0.01f, trunk.Length);

            UpdateVisualGeometry(trunk, clampedHub);
            IsPlaced = true;
            Debug.Log($"[DJStent] Placed (simulated) along trunk to hub {clampedHub * 100f:F1} cm.");
            AccessoryPlaced?.Invoke(AccessoryId);
            return true;
        }

        public bool Remove()
        {
            if (!IsPlaced) return false;
            IsPlaced = false;
            if (stentLine != null) stentLine.enabled = false;
            Debug.Log("[DJStent] Removed (simulated).");
            AccessoryRemoved?.Invoke(AccessoryId);
            return true;
        }

        private CenterlinePath ResolveTrunkPath()
        {
            if (scope == null) return null;
            if (scope.network != null && scope.network.trunk != null) return scope.network.trunk;
            return scope.path;
        }

        private void BuildVisual()
        {
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Unlit");
            stentMat = new Material(sh) { name = "DJStentLine_Runtime" };

            var go = new GameObject("DJStentVisual");
            go.transform.SetParent(transform, false);
            int scopeLayer = LayerMask.NameToLayer("Scope");
            go.layer = scopeLayer >= 0 ? scopeLayer : 0;

            stentLine = go.AddComponent<LineRenderer>();
            stentLine.useWorldSpace = true;
            stentLine.numCapVertices = 4;
            stentLine.alignment = LineAlignment.View;
            stentLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            stentLine.receiveShadows = false;
            stentLine.sharedMaterial = stentMat;
            stentLine.startColor = new Color(0.95f, 0.85f, 0.25f, 0.95f);
            stentLine.endColor = new Color(0.95f, 0.85f, 0.25f, 0.95f);
            stentLine.enabled = false;
        }

        private void UpdateVisualGeometry(CenterlinePath trunk, float hubDepth)
        {
            if (stentLine == null) return;
            float diam = Mathf.Max(0.0005f, settings.stentDiameterM);
            stentLine.startWidth = diam;
            stentLine.endWidth = diam;

            for (int i = 0; i < ShaftPoints; i++)
            {
                float d = hubDepth * i / (ShaftPoints - 1);
                trunk.Sample(d, out Vector3 wp, out Quaternion wq);
                posBuf[i] = wp + (wq * new Vector3(0.0006f, 0f, 0f));
            }

            // Proximal pigtail curl inside the pelvis hub
            trunk.Sample(hubDepth, out Vector3 hubPos, out Quaternion hubRot);
            Vector3 curlRight = hubRot * Vector3.right;
            Vector3 curlFwd = hubRot * Vector3.forward;
            float r = Mathf.Max(0.001f, settings.stentCurlRadiusM);
            Vector3 curlCenter = posBuf[ShaftPoints - 1] - curlRight * r;
            for (int j = 0; j < CurlPoints; j++)
            {
                float ang = (1.5f * Mathf.PI) * (j + 1) / CurlPoints;
                posBuf[ShaftPoints + j] = curlCenter + (Mathf.Cos(ang) * curlRight + Mathf.Sin(ang) * curlFwd) * r;
            }

            stentLine.positionCount = posBuf.Length;
            for (int i = 0; i < posBuf.Length; i++) stentLine.SetPosition(i, posBuf[i]);
            stentLine.enabled = true;
        }
    }
}
