using UnityEngine;
using SurgiTwin.Simulation.Laser;

namespace SurgiTwin.Simulation.Fragmentation
{
    /// <summary>Connects the real LaserMachine to the stone damage model.
    /// Add this component to the same GameObject as LaserMachine (the Scope).</summary>
    [RequireComponent(typeof(LaserMachine))]
    public class LaserStoneBridge : MonoBehaviour
    {
        public LaserMachine laser;

        void Awake()
        {
            if (laser == null) laser = GetComponent<LaserMachine>();
        }

        void OnEnable()
        {
            if (laser == null) laser = GetComponent<LaserMachine>();
            if (laser != null) laser.PulsesDelivered += OnPulses;
        }

        void OnDisable()
        {
            if (laser != null) laser.PulsesDelivered -= OnPulses;
        }

        void Start()
        {
            // the fibre must also "see" fragments, not only the original stones and the wall
            int frag = LayerMask.GetMask("Fragment");
            if (laser != null) laser.targetMask = laser.targetMask.value | frag;
        }

        void OnPulses(LaserPulseBatch b)
        {
            if (!b.inRange || b.target == null) return;
            StoneBody body = b.target.GetComponent<StoneBody>();
            if (body == null) return;                       // wall / tissue: no stone damage
            body.ReceivePulses(b.count, b.energyPerPulseJ, b.fibreTip);
        }
    }
}