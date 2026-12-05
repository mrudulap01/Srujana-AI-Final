using UnityEngine;
using SurgiTwin.Simulation.Navigation;

namespace SurgiTwin.Simulation.Instruments
{
    /// <summary>
    /// Shape of the bending section. It FOLLOWS the centerline curvature, and the tip bend is added on top.
    /// With articulation = 0 the tip is exactly on the path.
    /// Positive articulation bends toward the (rolled) local +Y of the path frame.
    /// Output arrays hold steps+1 entries: index 0 = start of the bending section, index steps = tip.
    /// </summary>
    public static class ScopeKinematics
    {
        public static void ComputeBendSection(CenterlinePath path, float basePathDistance, float bendLength,
                                              float articulationDeg, float rollDeg, int steps,
                                              Vector3[] pos, Quaternion[] rot)
        {
            steps = Mathf.Max(1, steps);
            float ds = bendLength / steps;
            float degPerMetre = articulationDeg / bendLength;
            Quaternion rollQ = Quaternion.AngleAxis(rollDeg, Vector3.forward);

            Vector3 p;
            Quaternion q;
            path.Sample(basePathDistance, out p, out q);
            pos[0] = p;
            rot[0] = q * rollQ;

            Vector3 delta = Vector3.zero;   // extra displacement caused by bending
            for (int k = 0; k < steps; k++)
            {
                float sMid = (k + 0.5f) * ds;
                Vector3 pm;
                Quaternion qm;
                path.Sample(basePathDistance + sMid, out pm, out qm);
                Quaternion frame = qm * rollQ;
                // In Unity a positive rotation about X tilts forward DOWN, so we negate to bend UP.
                Quaternion bend = Quaternion.AngleAxis(-degPerMetre * sMid, Vector3.right);
                delta += ((frame * bend * Vector3.forward) - (frame * Vector3.forward)) * ds;

                float sEnd = (k + 1) * ds;
                Vector3 pe;
                Quaternion qe;
                path.Sample(basePathDistance + sEnd, out pe, out qe);
                pos[k + 1] = pe + delta;
                rot[k + 1] = qe * rollQ * Quaternion.AngleAxis(-degPerMetre * sEnd, Vector3.right);
            }
        }
    }
}