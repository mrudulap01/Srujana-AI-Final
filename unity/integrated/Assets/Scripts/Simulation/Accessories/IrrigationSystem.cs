using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SurgiTwin.Simulation.Accessories
{
    /// <summary>
    /// Irrigation pump / gravity bag control for RIRS fluid inflow (consumed by Phase 4 Fluid models).
    /// Key I toggles pump ON/OFF; keys [ and ] step pressure down/up within settings range.
    /// All numbers are UNCALIBRATED placeholders.
    /// </summary>
    public class IrrigationSystem : MonoBehaviour
    {
        public const string AccessoryId = "irrigation";

        [Header("Settings & Input")]
        public AccessorySettings settings = new AccessorySettings();
        public Key toggleKey = Key.I;
        public Key pressureDownKey = Key.LeftBracket;
        public Key pressureUpKey = Key.RightBracket;
        public bool inputEnabled = true;

        public event Action<string> AccessoryPlaced;
        public event Action<string> AccessoryRemoved;
        public event Action<bool, float> IrrigationChanged;

        public bool IsPumpOn { get; private set; }
        public float PumpPressureCmH2O { get; private set; }

        private void Awake()
        {
            PumpPressureCmH2O = Mathf.Clamp(
                settings.defaultPumpPressureCmH2O,
                settings.minPumpPressureCmH2O,
                settings.maxPumpPressureCmH2O);
        }

        private void Update()
        {
            Keyboard kb = Keyboard.current;
            if (!inputEnabled || kb == null) return;

            if (kb[toggleKey].wasPressedThisFrame)
            {
                TogglePump();
            }
            if (kb[pressureDownKey].wasPressedThisFrame)
            {
                StepPressure(-1);
            }
            if (kb[pressureUpKey].wasPressedThisFrame)
            {
                StepPressure(+1);
            }
        }

        public void TogglePump()
        {
            SetPump(!IsPumpOn);
        }

        public void SetPump(bool on)
        {
            if (IsPumpOn == on) return;
            IsPumpOn = on;
            if (on)
            {
                Debug.Log($"[Irrigation] Pump ON at {PumpPressureCmH2O:F0} cmH2O (simulated).");
                AccessoryPlaced?.Invoke(AccessoryId);
            }
            else
            {
                Debug.Log("[Irrigation] Pump OFF (simulated).");
                AccessoryRemoved?.Invoke(AccessoryId);
            }
            IrrigationChanged?.Invoke(IsPumpOn, PumpPressureCmH2O);
        }

        public void StepPressure(int steps)
        {
            SetPressureCmH2O(PumpPressureCmH2O + steps * settings.pressureStepCmH2O);
        }

        public void SetPressureCmH2O(float cmH2O)
        {
            float clamped = Mathf.Clamp(cmH2O, settings.minPumpPressureCmH2O, settings.maxPumpPressureCmH2O);
            if (Mathf.Approximately(clamped, PumpPressureCmH2O)) return;
            PumpPressureCmH2O = clamped;
            Debug.Log($"[Irrigation] Pressure {PumpPressureCmH2O:F0} cmH2O (simulated, pump {(IsPumpOn ? "ON" : "OFF")}).");
            IrrigationChanged?.Invoke(IsPumpOn, PumpPressureCmH2O);
        }
    }
}
