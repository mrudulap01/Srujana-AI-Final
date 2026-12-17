using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Simulation.Tissue;
using TMPro;
using UnityEngine;

namespace SurgiTwin.Surgical
{
    /// <summary>
    /// Compact non-overlapping uGUI telemetry bar replacing Member 4's temporary IMGUI panels
    /// inside SurgicalEnvironment (positioned safely above ScopeControlsHint).
    /// </summary>
    public class SimulationInstrumentHud : MonoBehaviour
    {
        [SerializeField] private TMP_Text statusLineText;
        [SerializeField] private PackageScopeAnatomy scopeAnatomy;

        private float nextRefreshTime;

        private void Awake()
        {
            if (scopeAnatomy == null)
            {
                scopeAnatomy = FindFirstObjectByType<PackageScopeAnatomy>();
            }
        }

        private void Update()
        {
            if (statusLineText == null || Time.unscaledTime < nextRefreshTime)
            {
                return;
            }
            nextRefreshTime = Time.unscaledTime + 0.15f;

            ScopeController sc = scopeAnatomy != null && scopeAnatomy.BuiltScope != null
                ? scopeAnatomy.BuiltScope
                : FindFirstObjectByType<ScopeController>();

            if (sc == null || !sc.gameObject.activeInHierarchy)
            {
                statusLineText.text = "Simulation: standby (no navigable lumen loaded)";
                return;
            }

            LaserMachine laser = sc.GetComponent<LaserMachine>();
            BasketController basket = sc.GetComponent<BasketController>();
            InstrumentKit kit = sc.GetComponent<InstrumentKit>();
            FragmentManager fm = FragmentManager.Existing ?? FindFirstObjectByType<FragmentManager>();

            string scopePart = $"Scope {sc.Depth * 100f:F1}cm ({sc.ActivePathName}) | Bend {sc.Articulation:F0}/{sc.EffectiveMaxArticulation:F0}deg";
            string laserPart = laser == null
                ? "Laser: n/a"
                : (laser.IsFiring ? "Laser: FIRING" : (laser.IsReady ? "Laser: READY" : "Laser: STANDBY"))
                  + $" ({laser.settings.energyJ:F2}J/{laser.settings.frequencyHz:F0}Hz, {laser.TotalPulses}p)";
            string fragPart = fm == null
                ? "Frags: 0"
                : $"Frags: {fm.FragmentCount} | Resid {fm.ResidualVolumeMm3:F1}mm3 | Retr {fm.RetrievedVolumeMm3:F1}mm3";
            string basketPart = basket == null
                ? "Basket: n/a"
                : (basket.IsBasketActive ? $"Basket: ACTIVE (held {basket.HeldCount}, retr {basket.RetrievedCount})" : $"Basket: stowed (retr {basket.RetrievedCount})");
            string kitPart = kit == null ? ""
                : $" | Kit G:{(kit.guidewire != null && kit.guidewire.IsPlaced ? "Y" : "-")} Sh:{(kit.accessSheath != null && kit.accessSheath.IsPlaced ? "Y" : "-")} St:{(kit.djStent != null && kit.djStent.IsPlaced ? "Y" : "-")} P:{(kit.irrigation != null && kit.irrigation.IsPumpOn ? kit.irrigation.PumpPressureCmH2O.ToString("F0") : "OFF")}";

            string alert = "";
            if (kit != null && kit.guidewire != null && kit.guidewire.IsModeActive)
                alert = "  [GW MODE: press K for Scope]";
            else if (basket != null && basket.HasOversizedHeld)
                alert = $"  [LOCKED >{basket.maxExtractableSizeM * 1000f:F1}mm: press R]";

            TissueSystem tissue = sc.GetComponent<TissueSystem>();
            string tissuePart = tissue == null
                ? ""
                : $"\nBleed {tissue.TotalBleedMm3:F1} mm3 | Irritation {tissue.IrritationScore:F2} (simulated)";

            statusLineText.text = $"{scopePart}  |  {laserPart}\n{fragPart}  |  {basketPart}{kitPart}{alert}{tissuePart}";
        }
    }
}
