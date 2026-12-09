using System;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Navigation;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SurgiTwin.Simulation.Accessories
{
    /// <summary>
    /// Ureteral access sheath sleeve placed from the ureteric opening up to (hub - sheathHubShortfallM).
    /// Key H places/removes the sheath. Assumes distensible ureter (no lumen collision).
    /// While placed, updates BasketController.maxExtractableSizeM = sheathInnerDiameterM - sheathExtractionMarginM.
    /// All dimensions are UNCALIBRATED placeholders.
    /// </summary>
    public class AccessSheathController : MonoBehaviour
    {
        public const string AccessoryId = "access_sheath";
        private const int TubeSides = 16;

        [Header("References")]
        public ScopeController scope;
        public BasketController basket;
        public GuidewireController guidewire;
        public AccessorySettings settings = new AccessorySettings();

        [Header("Input & Preconditions")]
        public Key toggleKey = Key.H;
        public bool inputEnabled = true;
        public bool requireGuidewireForSheath = false;

        public event Action<string> AccessoryPlaced;
        public event Action<string> AccessoryRemoved;

        public bool IsPlaced { get; private set; }
        public float PlacedDepthM { get; private set; }
        public string LastBlockReason { get; private set; } = "";

        private MeshFilter sheathMf;
        private MeshRenderer sheathMr;
        private Mesh sheathMesh;
        private Material sheathMat;
        private GameObject visualGo;
        private bool hasSavedBasketLimit;
        private float savedBasketMaxExtractableM;

        private void Awake()
        {
            if (scope == null) scope = GetComponent<ScopeController>();
            if (basket == null) basket = GetComponent<BasketController>();
            if (guidewire == null) guidewire = GetComponent<GuidewireController>();
            ValidateDimensions();
            BuildVisual();
        }

        private void OnDisable()
        {
            RestoreBasketLimit();
        }

        private void OnDestroy()
        {
            RestoreBasketLimit();
            if (sheathMesh != null) Destroy(sheathMesh);
            if (sheathMat != null) Destroy(sheathMat);
        }

        private void Update()
        {
            Keyboard kb = Keyboard.current;
            if (inputEnabled && kb != null && kb[toggleKey].wasPressedThisFrame)
            {
                Toggle();
            }
        }

        public bool ValidateDimensions()
        {
            if (settings.sheathInnerDiameterM <= settings.scopeOuterDiameterM)
            {
                Debug.LogWarning($"[AccessSheath] Sheath inner diameter ({settings.sheathInnerDiameterM * 1000f:F2} mm) " +
                                 $"must exceed scope outer diameter ({settings.scopeOuterDiameterM * 1000f:F2} mm) (UNCALIBRATED).");
                return false;
            }
            return true;
        }

        public bool Toggle()
        {
            return IsPlaced ? Remove() : Place();
        }

        public bool Place()
        {
            if (IsPlaced) return true;
            LastBlockReason = "";

            if (requireGuidewireForSheath && (guidewire == null || !guidewire.IsPlaced))
            {
                LastBlockReason = "Guidewire required before placing access sheath.";
                Debug.LogWarning("[AccessSheath] " + LastBlockReason);
                return false;
            }

            if (!ValidateDimensions())
            {
                LastBlockReason = "Invalid sheath inner diameter <= scope diameter.";
                return false;
            }

            CenterlinePath trunk = ResolveTrunkPath();
            if (trunk == null || !trunk.IsValid)
            {
                LastBlockReason = "No valid main centerline path available.";
                Debug.LogWarning("[AccessSheath] " + LastBlockReason);
                return false;
            }

            float hubDepth = scope != null && scope.network != null ? scope.network.JunctionDepth(trunk) : trunk.Length;
            PlacedDepthM = Mathf.Max(0.01f, Mathf.Min(trunk.Length, hubDepth - settings.sheathHubShortfallM));

            ApplyBasketLimit();
            RebuildVisualMesh(trunk, PlacedDepthM);
            if (visualGo != null) visualGo.SetActive(true);

            IsPlaced = true;
            Debug.Log($"[AccessSheath] Placed (simulated) to depth {PlacedDepthM * 100f:F1} cm; " +
                      $"basket max extractable {(basket != null ? basket.maxExtractableSizeM * 1000f : 0f):F2} mm.");
            AccessoryPlaced?.Invoke(AccessoryId);
            return true;
        }

        public bool Remove()
        {
            if (!IsPlaced) return false;
            IsPlaced = false;
            PlacedDepthM = 0f;
            if (visualGo != null) visualGo.SetActive(false);
            RestoreBasketLimit();
            Debug.Log("[AccessSheath] Removed (simulated).");
            AccessoryRemoved?.Invoke(AccessoryId);
            return true;
        }

        private CenterlinePath ResolveTrunkPath()
        {
            if (scope == null) return null;
            if (scope.network != null && scope.network.trunk != null) return scope.network.trunk;
            return scope.path;
        }

        private void ApplyBasketLimit()
        {
            if (basket == null) return;
            if (!hasSavedBasketLimit)
            {
                savedBasketMaxExtractableM = basket.maxExtractableSizeM;
                hasSavedBasketLimit = true;
            }
            float allowed = Mathf.Max(0.001f, settings.sheathInnerDiameterM - settings.sheathExtractionMarginM);
            basket.maxExtractableSizeM = allowed;
        }

        private void RestoreBasketLimit()
        {
            if (hasSavedBasketLimit && basket != null)
            {
                basket.maxExtractableSizeM = savedBasketMaxExtractableM;
            }
            hasSavedBasketLimit = false;
        }

        private void BuildVisual()
        {
            visualGo = new GameObject("AccessSheathVisual");
            visualGo.transform.SetParent(transform, false);
            int scopeLayer = LayerMask.NameToLayer("Scope");
            visualGo.layer = scopeLayer >= 0 ? scopeLayer : 0;

            sheathMf = visualGo.AddComponent<MeshFilter>();
            sheathMr = visualGo.AddComponent<MeshRenderer>();

            Shader sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            sheathMat = new Material(sh) { name = "AccessSheath_Runtime" };
            sheathMat.color = new Color(0.28f, 0.58f, 0.90f, 0.55f);
            sheathMr.sharedMaterial = sheathMat;
            sheathMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            sheathMr.receiveShadows = false;

            sheathMesh = new Mesh { name = "AccessSheathMesh" };
            sheathMf.sharedMesh = sheathMesh;
            visualGo.SetActive(false);
        }

        private void RebuildVisualMesh(CenterlinePath trunk, float depth)
        {
            if (sheathMesh == null) return;
            int rings = Mathf.Clamp(Mathf.CeilToInt(depth / 0.005f) + 1, 2, 40);
            float radius = Mathf.Max(0.001f, settings.sheathOuterDiameterM * 0.5f);

            var verts = new Vector3[rings * TubeSides];
            var norms = new Vector3[rings * TubeSides];
            var tris = new int[(rings - 1) * TubeSides * 6];

            for (int r = 0; r < rings; r++)
            {
                float d = depth * r / (rings - 1);
                trunk.Sample(d, out Vector3 wp, out Quaternion wq);
                Vector3 localCentre = transform.InverseTransformPoint(wp);
                Vector3 right = transform.InverseTransformDirection(wq * Vector3.right);
                Vector3 up = transform.InverseTransformDirection(wq * Vector3.up);

                for (int s = 0; s < TubeSides; s++)
                {
                    float ang = 2f * Mathf.PI * s / TubeSides;
                    Vector3 radial = Mathf.Cos(ang) * right + Mathf.Sin(ang) * up;
                    int idx = r * TubeSides + s;
                    verts[idx] = localCentre + radial * radius;
                    norms[idx] = radial.normalized;
                }
            }

            int ti = 0;
            for (int r = 0; r < rings - 1; r++)
            {
                for (int s = 0; s < TubeSides; s++)
                {
                    int a = r * TubeSides + s;
                    int b = r * TubeSides + (s + 1) % TubeSides;
                    int c = (r + 1) * TubeSides + s;
                    int d = (r + 1) * TubeSides + (s + 1) % TubeSides;
                    tris[ti++] = a; tris[ti++] = c; tris[ti++] = b;
                    tris[ti++] = b; tris[ti++] = c; tris[ti++] = d;
                }
            }

            sheathMesh.Clear();
            sheathMesh.vertices = verts;
            sheathMesh.normals = norms;
            sheathMesh.triangles = tris;
            sheathMesh.RecalculateBounds();
        }
    }
}
