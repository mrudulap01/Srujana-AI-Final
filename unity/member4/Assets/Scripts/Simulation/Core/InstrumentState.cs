using System;
using UnityEngine;

namespace SurgiTwin.Simulation.Core
{
    /// <summary>
    /// Shared snapshot of an instrument. This is the contract with Member 3 (camera/UI).
    /// Units: metres and degrees. Positions/rotations are in WORLD space.
    /// position/rotation = where the instrument enters the anatomy (the entry point).
    /// tipPosition/tipRotation = the distal tip. tipRotation.forward points where the tip looks.
    /// articulation = tip bend angle in degrees (0 = straight). Used from Step 4.
    /// </summary>
    [Serializable]
    public struct InstrumentState
    {
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 tipPosition;
        public Quaternion tipRotation;
        public float insertionDepth;
        public float articulation;
        public bool isActive;
    }

    /// <summary>Anything that can report its InstrumentState (scope, basket, laser fibre...).</summary>
    public interface IInstrumentStateProvider
    {
        InstrumentState State { get; }
    }
}