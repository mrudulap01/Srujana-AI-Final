using UnityEngine;
using UnityEngine.InputSystem;

namespace SurgiTwin.Simulation.Fragmentation
{
    /// <summary>TEMPORARY test tool: hold T to fire pulses from the scope tip at the nearest stone/fragment.
    /// Replaced by the real LaserMachine bridge.</summary>
    public class LaserTestDriver : MonoBehaviour
    {
        public Transform tip;
        public float fibreReach = 0.001f;     // fibre sticks out of the tip by this much
        public float pulseEnergyJ = 0.5f;
        public float frequencyHz = 10f;
        public float searchRadius = 0.004f;
        public Key fireKey = Key.T;

        float acc;

        void Start()
        {
            if (tip == null)
            {
                GameObject g = GameObject.Find("Tip");
                if (g != null) tip = g.transform;
            }
            if (tip == null) Debug.LogWarning("LaserTestDriver: drag the scope Tip object into the 'Tip' field.");
        }

        void Update()
        {
            if (tip == null || Keyboard.current == null) return;
            if (!Keyboard.current[fireKey].isPressed) { acc = 0f; return; }

            acc += frequencyHz * Time.deltaTime;
            int pulses = Mathf.FloorToInt(acc);
            if (pulses <= 0) return;
            acc -= pulses;

            Vector3 fibreTip = tip.position + tip.forward * fibreReach;
            StoneBody target = StoneBody.FindNearest(fibreTip, searchRadius);
            if (target != null) target.ReceivePulses(pulses, pulseEnergyJ, fibreTip);
        }
    }
}