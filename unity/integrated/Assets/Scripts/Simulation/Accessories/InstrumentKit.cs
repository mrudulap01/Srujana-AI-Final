using System;
using System.Collections.Generic;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Instruments;
using UnityEngine;

namespace SurgiTwin.Simulation.Accessories
{
    /// <summary>
    /// Aggregates remaining RIRS instruments/accessories mounted alongside the Scope:
    /// GuidewireController, AccessSheathController, DJStentController, and IrrigationSystem.
    /// Exposes unified placement events and local-only event notifications for SessionRecorder.
    /// </summary>
    [RequireComponent(typeof(ScopeController))]
    public class InstrumentKit : MonoBehaviour
    {
        [Header("Shared Settings (UNCALIBRATED placeholders)")]
        public AccessorySettings settings = new AccessorySettings();

        [Header("Optional Preconditions (default false for quick testing)")]
        public bool requireGuidewireForSheath = false;
        public bool requireScopeWithdrawnForStent = false;

        [Header("Accessories (auto-wired)")]
        public ScopeController scope;
        public BasketController basket;
        public GuidewireController guidewire;
        public AccessSheathController accessSheath;
        public DJStentController djStent;
        public IrrigationSystem irrigation;

        public event Action<string> AccessoryPlaced;
        public event Action<string> AccessoryRemoved;
        public event Action<string, string, Vector3, Dictionary<string, object>> LocalTelemetryEmitted;

        private readonly Dictionary<string, object> sharedParamBuf = new Dictionary<string, object>(4);

        private void Awake()
        {
            EnsureAccessories();
            SyncPreconditions();
            HookEvents(true);
        }

        private void OnDestroy()
        {
            HookEvents(false);
        }

        private void OnValidate()
        {
            SyncPreconditions();
        }

        public void EnsureAccessories()
        {
            if (scope == null) scope = GetComponent<ScopeController>();
            if (basket == null) basket = GetComponent<BasketController>();

            if (guidewire == null) guidewire = GetComponent<GuidewireController>() ?? gameObject.AddComponent<GuidewireController>();
            if (accessSheath == null) accessSheath = GetComponent<AccessSheathController>() ?? gameObject.AddComponent<AccessSheathController>();
            if (djStent == null) djStent = GetComponent<DJStentController>() ?? gameObject.AddComponent<DJStentController>();
            if (irrigation == null) irrigation = GetComponent<IrrigationSystem>() ?? gameObject.AddComponent<IrrigationSystem>();

            guidewire.scope = scope;
            guidewire.settings = settings;

            accessSheath.scope = scope;
            accessSheath.basket = basket;
            accessSheath.guidewire = guidewire;
            accessSheath.settings = settings;

            djStent.scope = scope;
            djStent.settings = settings;

            irrigation.settings = settings;
        }

        public void SyncPreconditions()
        {
            if (accessSheath != null) accessSheath.requireGuidewireForSheath = requireGuidewireForSheath;
            if (djStent != null) djStent.requireScopeWithdrawnForStent = requireScopeWithdrawnForStent;
        }

        private void HookEvents(bool subscribe)
        {
            if (guidewire != null)
            {
                if (subscribe)
                {
                    guidewire.AccessoryPlaced += OnGuidewirePlaced;
                    guidewire.AccessoryRemoved += OnGuidewireRemoved;
                }
                else
                {
                    guidewire.AccessoryPlaced -= OnGuidewirePlaced;
                    guidewire.AccessoryRemoved -= OnGuidewireRemoved;
                }
            }
            if (accessSheath != null)
            {
                if (subscribe)
                {
                    accessSheath.AccessoryPlaced += OnSheathPlaced;
                    accessSheath.AccessoryRemoved += OnSheathRemoved;
                }
                else
                {
                    accessSheath.AccessoryPlaced -= OnSheathPlaced;
                    accessSheath.AccessoryRemoved -= OnSheathRemoved;
                }
            }
            if (djStent != null)
            {
                if (subscribe)
                {
                    djStent.AccessoryPlaced += OnStentPlaced;
                    djStent.AccessoryRemoved += OnStentRemoved;
                }
                else
                {
                    djStent.AccessoryPlaced -= OnStentPlaced;
                    djStent.AccessoryRemoved -= OnStentRemoved;
                }
            }
            if (irrigation != null)
            {
                if (subscribe)
                {
                    irrigation.AccessoryPlaced += OnIrrigationPlaced;
                    irrigation.AccessoryRemoved += OnIrrigationRemoved;
                    irrigation.IrrigationChanged += OnIrrigationChanged;
                }
                else
                {
                    irrigation.AccessoryPlaced -= OnIrrigationPlaced;
                    irrigation.AccessoryRemoved -= OnIrrigationRemoved;
                    irrigation.IrrigationChanged -= OnIrrigationChanged;
                }
            }
        }

        private Vector3 TipPos => scope != null && scope.tip != null ? scope.tip.position : transform.position;

        private void EmitLocal(string eventType, string instrumentId, string k1 = null, object v1 = null, string k2 = null, object v2 = null)
        {
            sharedParamBuf.Clear();
            if (!string.IsNullOrEmpty(k1)) sharedParamBuf[k1] = v1;
            if (!string.IsNullOrEmpty(k2)) sharedParamBuf[k2] = v2;
            LocalTelemetryEmitted?.Invoke(eventType, instrumentId, TipPos, new Dictionary<string, object>(sharedParamBuf));
        }

        private void OnGuidewirePlaced(string id)
        {
            AccessoryPlaced?.Invoke(id);
            EmitLocal("guidewire_placement", id, "depth_cm", guidewire.Depth * 100f);
        }

        private void OnGuidewireRemoved(string id)
        {
            AccessoryRemoved?.Invoke(id);
            EmitLocal("guidewire_removal", id, "depth_cm", 0f);
        }

        private void OnSheathPlaced(string id)
        {
            AccessoryPlaced?.Invoke(id);
            EmitLocal("sheath_placement", id, "depth_cm", accessSheath.PlacedDepthM * 100f,
                "inner_diameter_mm", settings.sheathInnerDiameterM * 1000f);
        }

        private void OnSheathRemoved(string id)
        {
            AccessoryRemoved?.Invoke(id);
            EmitLocal("sheath_removal", id);
        }

        private void OnStentPlaced(string id)
        {
            AccessoryPlaced?.Invoke(id);
            EmitLocal("stent_placement", id, "diameter_mm", settings.stentDiameterM * 1000f);
        }

        private void OnStentRemoved(string id)
        {
            AccessoryRemoved?.Invoke(id);
        }

        private void OnIrrigationPlaced(string id)
        {
            AccessoryPlaced?.Invoke(id);
        }

        private void OnIrrigationRemoved(string id)
        {
            AccessoryRemoved?.Invoke(id);
        }

        private void OnIrrigationChanged(bool on, float pressureCmH2O)
        {
            EmitLocal("irrigation_change", IrrigationSystem.AccessoryId, "pump_on", on, "pressure_cmh2o", pressureCmH2O);
        }
    }
}
