using System;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Navigation;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SurgiTwin.Simulation.Accessories
{
    /// <summary>
    /// ~0.9 mm safety guidewire along the active path.
    /// Key K toggles guidewire control mode (avoiding G used by EndoscopeCameraRig effects).
    /// While in guidewire mode, W/S advances/withdraws the wire without blocking the scope.
    /// All parameters are UNCALIBRATED placeholders.
    /// </summary>
    public class GuidewireController : MonoBehaviour
    {
        public const string AccessoryId = "guidewire";
        private const int MaxLinePoints = 64;

        [Header("References")]
        public ScopeController scope;
        public AccessorySettings settings = new AccessorySettings();

        [Header("Input")]
        public Key toggleKey = Key.K;
        public bool inputEnabled = true;

        public event Action<string> AccessoryPlaced;
        public event Action<string> AccessoryRemoved;
        public event Action<float> DepthChanged;

        public bool IsModeActive { get; private set; }
        public bool IsPlaced { get; private set; }
        public float Depth { get; private set; }

        public float MaxDepth
        {
            get
            {
                CenterlinePath p = ActivePath;
                if (p == null || !p.IsValid) return 0f;
                if (settings.guidewireCanEnterCalyx) return p.Length;
                return scope != null && scope.network != null ? scope.network.JunctionDepth(p) : p.Length;
            }
        }

        private CenterlinePath ActivePath
        {
            get
            {
                if (scope == null) return null;
                if (settings.guidewireCanEnterCalyx && scope.network != null &&
                    scope.ActiveBranch >= 0 && scope.ActiveBranch < scope.network.branches.Count)
                {
                    return scope.network.branches[scope.ActiveBranch];
                }
                return scope.path != null ? scope.path : (scope.network != null ? scope.network.trunk : null);
            }
        }

        private LineRenderer wireLine;
        private Material lineMat;
        private readonly Vector3[] posBuf = new Vector3[MaxLinePoints];
        private bool prevScopeInputEnabled = true;
        private bool savedScopeInput;
        private float lastLoggedDepth = -1f;
        private float nextDepthLogTime;

        private void Awake()
        {
            if (scope == null) scope = GetComponent<ScopeController>();
            BuildVisual();
        }

        private void OnDisable()
        {
            RestoreScopeInput();
        }

        private void OnDestroy()
        {
            RestoreScopeInput();
            if (lineMat != null) Destroy(lineMat);
        }

        private void Update()
        {
            if (scope == null) return;
            Keyboard kb = Keyboard.current;
            if (inputEnabled && kb != null)
            {
                if (kb[toggleKey].wasPressedThisFrame)
                {
                    ToggleMode();
                }

                if (IsModeActive)
                {
                    float move = 0f;
                    if (kb[scope.advanceKey].isPressed) move += 1f;
                    if (kb[scope.retractKey].isPressed) move -= 1f;
                    if (move != 0f)
                    {
                        float mult = kb[scope.fineKey].isPressed ? scope.fineMultiplier : 1f;
                        SetDepth(Depth + move * settings.guidewireAdvanceSpeed * mult * Time.deltaTime);
                    }
                }
            }

            UpdateVisual();
        }

        public void ToggleMode()
        {
            SetMode(!IsModeActive);
        }

        public void SetMode(bool active)
        {
            if (IsModeActive == active) return;
            IsModeActive = active;
            if (active && scope != null)
            {
                prevScopeInputEnabled = scope.inputEnabled;
                savedScopeInput = true;
                scope.inputEnabled = false;
                if (!IsPlaced && MaxDepth > 0.001f && Depth <= 0.0001f)
                {
                    // Slight initial insertion at ureteric orifice when entering guidewire mode
                    SetDepth(Mathf.Min(0.01f, MaxDepth));
                }
                Debug.Log($"[Guidewire] Mode ACTIVE (simulated, depth {Depth * 100f:F1} cm). W/S move wire, {toggleKey} returns to scope.");
            }
            else
            {
                RestoreScopeInput();
                Debug.Log($"[Guidewire] Mode exited (depth {Depth * 100f:F1} cm).");
            }
        }

        public void SetDepth(float metres)
        {
            float max = MaxDepth;
            float clamped = max > 0f ? Mathf.Clamp(metres, 0f, max) : 0f;
            if (Mathf.Abs(clamped - Depth) <= 1e-6f && IsPlaced == (clamped > 0.001f)) return;

            Depth = clamped;
            bool nowPlaced = Depth > 0.001f;

            if (nowPlaced && !IsPlaced)
            {
                IsPlaced = true;
                AccessoryPlaced?.Invoke(AccessoryId);
                Debug.Log($"[Guidewire] Placed (simulated) at depth {Depth * 100f:F1} cm.");
            }
            else if (!nowPlaced && IsPlaced)
            {
                IsPlaced = false;
                AccessoryRemoved?.Invoke(AccessoryId);
                Debug.Log("[Guidewire] Removed (simulated).");
            }
            else if (nowPlaced && Mathf.Abs(Depth - lastLoggedDepth) >= 0.015f && Time.time >= nextDepthLogTime)
            {
                lastLoggedDepth = Depth;
                nextDepthLogTime = Time.time + 0.5f;
                Debug.Log($"[Guidewire] Depth {Depth * 100f:F1} / {max * 100f:F1} cm (simulated).");
            }

            DepthChanged?.Invoke(Depth);
            UpdateVisual();
        }

        public void PlaceToHub()
        {
            CenterlinePath p = ActivePath;
            if (p == null || !p.IsValid) return;
            float hub = scope != null && scope.network != null ? scope.network.JunctionDepth(p) : p.Length;
            SetDepth(hub);
        }

        public void Remove()
        {
            SetMode(false);
            SetDepth(0f);
        }

        private void RestoreScopeInput()
        {
            if (savedScopeInput && scope != null)
            {
                scope.inputEnabled = prevScopeInputEnabled;
                savedScopeInput = false;
            }
            IsModeActive = false;
        }

        private void BuildVisual()
        {
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Unlit");
            lineMat = new Material(sh) { name = "GuidewireLine_Runtime" };

            var go = new GameObject("GuidewireVisual");
            go.transform.SetParent(transform, false);
            int scopeLayer = LayerMask.NameToLayer("Scope");
            go.layer = scopeLayer >= 0 ? scopeLayer : 0;

            wireLine = go.AddComponent<LineRenderer>();
            wireLine.useWorldSpace = true;
            wireLine.numCapVertices = 3;
            wireLine.alignment = LineAlignment.View;
            wireLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            wireLine.receiveShadows = false;
            wireLine.sharedMaterial = lineMat;
            wireLine.startColor = new Color(0.25f, 0.90f, 1.0f, 0.95f);
            wireLine.endColor = new Color(0.25f, 0.90f, 1.0f, 0.95f);
            wireLine.enabled = false;
        }

        private void UpdateVisual()
        {
            if (wireLine == null) return;
            CenterlinePath p = ActivePath;
            if (!IsPlaced || p == null || !p.IsValid || Depth <= 0.0005f)
            {
                wireLine.enabled = false;
                return;
            }

            float diam = Mathf.Max(0.0002f, settings.guidewireDiameterM);
            wireLine.startWidth = diam;
            wireLine.endWidth = diam;

            int count = Mathf.Clamp(Mathf.CeilToInt(Depth / 0.004f) + 1, 2, MaxLinePoints);
            for (int i = 0; i < count; i++)
            {
                float d = Depth * i / (count - 1);
                p.Sample(d, out Vector3 wp, out Quaternion wq);
                // Slight offset inside ureteral lumen so it sits cleanly alongside scope
                posBuf[i] = wp + (wq * new Vector3(-0.0007f, 0f, 0f));
            }

            wireLine.positionCount = count;
            for (int i = 0; i < count; i++) wireLine.SetPosition(i, posBuf[i]);
            wireLine.enabled = true;
        }
    }
}
