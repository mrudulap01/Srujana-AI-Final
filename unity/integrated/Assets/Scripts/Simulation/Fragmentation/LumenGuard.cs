using UnityEngine;

namespace SurgiTwin.Simulation.Fragmentation
{
    /// <summary>Lets fragments ask whether a point is inside the navigable lumen.</summary>
    public interface ILumenBounds
    {
        bool IsInsideLumen(Vector3 worldPoint);
    }

    /// <summary>Optional extended bounds supporting sphere/fragment-radius containment inside the lumen.</summary>
    public interface ISphereLumenBounds : ILumenBounds
    {
        bool IsSphereInsideLumen(Vector3 worldPoint, float radiusM);
        Vector3 ClampInsideLumen(Vector3 worldPoint, float radiusM);
        Vector3 GetOutflowDirection(Vector3 worldPoint);
    }

    public static class LumenGuard
    {
        public static ILumenBounds Current;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset() { Current = null; }
    }
}