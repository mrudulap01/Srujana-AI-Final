using UnityEngine;

namespace SurgiTwin.Simulation.Fragmentation
{
    /// <summary>Lets fragments ask whether a point is inside the navigable lumen.</summary>
    public interface ILumenBounds
    {
        bool IsInsideLumen(Vector3 worldPoint);
    }

    public static class LumenGuard
    {
        public static ILumenBounds Current;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset() { Current = null; }
    }
}