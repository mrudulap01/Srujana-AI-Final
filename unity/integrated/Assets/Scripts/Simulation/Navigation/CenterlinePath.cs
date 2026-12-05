using System.Collections.Generic;
using UnityEngine;

namespace SurgiTwin.Simulation.Navigation
{
    /// <summary>
    /// A smooth curve through the middle of the ureter. Instruments move along it.
    /// Control points are stored in this object's LOCAL space.
    /// Keep the scale of this object at (1,1,1) so distances stay in metres.
    /// Distance 0 = start of the path. Distances outside the path continue in a straight line.
    /// </summary>
    public class CenterlinePath : MonoBehaviour
    {
        public List<Vector3> localPoints = new List<Vector3>();
        [Min(2)] public int samplesPerSegment = 16;

        Vector3[] pos, tan, nrm;
        float[] cum;
        bool built;

        public bool IsValid { get { return localPoints != null && localPoints.Count >= 2; } }

        public float Length
        {
            get
            {
                EnsureBuilt();
                return (cum != null && cum.Length > 0) ? cum[cum.Length - 1] : 0f;
            }
        }

        /// <summary>Path distance at which the given control point lies.</summary>
        public float ControlPointDistance(int controlIndex)
        {
            EnsureBuilt();
            if (cum == null || localPoints == null || localPoints.Count == 0) return 0f;
            int spp = Mathf.Max(2, samplesPerSegment);
            int i = Mathf.Clamp(controlIndex, 0, localPoints.Count - 1);
            int k = Mathf.Clamp(i * spp, 0, cum.Length - 1);
            return cum[k];
        }
        void OnValidate() { built = false; }

        public void SetLocalPoints(List<Vector3> points)
        {
            localPoints = new List<Vector3>(points);
            built = false;
            EnsureBuilt();
        }

        /// <summary>World position and orientation at a distance along the path.
        /// Rotation: forward = path direction, up = a smoothly twisting reference.</summary>
        public void Sample(float distance, out Vector3 worldPos, out Quaternion worldRot)
        {
            EnsureBuilt();
            if (pos == null)
            {
                worldPos = transform.position;
                worldRot = transform.rotation;
                return;
            }
            Vector3 p, t, n;
            SampleLocal(distance, out p, out t, out n);
            worldPos = transform.TransformPoint(p);
            worldRot = Quaternion.LookRotation(transform.TransformDirection(t), transform.TransformDirection(n));
        }

        void SampleLocal(float d, out Vector3 p, out Vector3 t, out Vector3 n)
        {
            int last = pos.Length - 1;
            float total = cum[last];

            if (d <= 0f)
            {
                p = pos[0] + tan[0] * d; t = tan[0]; n = nrm[0];
                return;
            }
            if (d >= total)
            {
                p = pos[last] + tan[last] * (d - total); t = tan[last]; n = nrm[last];
                return;
            }

            int idx = System.Array.BinarySearch(cum, d);
            if (idx < 0) idx = ~idx - 1;
            idx = Mathf.Clamp(idx, 0, last - 1);

            float seg = cum[idx + 1] - cum[idx];
            float f = seg > 1e-9f ? (d - cum[idx]) / seg : 0f;

            p = Vector3.Lerp(pos[idx], pos[idx + 1], f);
            t = Vector3.Lerp(tan[idx], tan[idx + 1], f).normalized;
            n = Vector3.Lerp(nrm[idx], nrm[idx + 1], f);
            n = (n - Vector3.Dot(n, t) * t).normalized;
        }

        void EnsureBuilt()
        {
            if (built) return;
            built = true;
            pos = null;
            if (!IsValid) return;

            int spp = Mathf.Max(2, samplesPerSegment);
            var pts = new List<Vector3>();
            int c = localPoints.Count;
            for (int i = 0; i < c - 1; i++)
            {
                Vector3 p0 = localPoints[Mathf.Max(i - 1, 0)];
                Vector3 p1 = localPoints[i];
                Vector3 p2 = localPoints[i + 1];
                Vector3 p3 = localPoints[Mathf.Min(i + 2, c - 1)];
                for (int s = 0; s < spp; s++)
                    pts.Add(CatmullRom(p0, p1, p2, p3, (float)s / spp));
            }
            pts.Add(localPoints[c - 1]);

            int n = pts.Count;
            pos = pts.ToArray();
            tan = new Vector3[n];
            nrm = new Vector3[n];
            cum = new float[n];

            for (int i = 0; i < n; i++)
            {
                cum[i] = i == 0 ? 0f : cum[i - 1] + Vector3.Distance(pos[i], pos[i - 1]);

                Vector3 d;
                if (i == 0) d = pos[1] - pos[0];
                else if (i == n - 1) d = pos[n - 1] - pos[n - 2];
                else d = pos[i + 1] - pos[i - 1];
                tan[i] = d.sqrMagnitude > 1e-12f ? d.normalized : (i > 0 ? tan[i - 1] : Vector3.up);
            }

            // Parallel-transport frame: a reference "up" that twists smoothly along the path.
            Vector3 nn = Vector3.Cross(tan[0], Vector3.forward);
            if (nn.sqrMagnitude < 1e-6f) nn = Vector3.Cross(tan[0], Vector3.right);
            nrm[0] = nn.normalized;
            for (int i = 1; i < n; i++)
            {
                Vector3 m = nrm[i - 1] - Vector3.Dot(nrm[i - 1], tan[i]) * tan[i];
                if (m.sqrMagnitude < 1e-9f) m = nrm[i - 1];
                nrm[i] = m.normalized;
            }
        }

        static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * ((2f * p1) + (-p0 + p2) * t
                         + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2
                         + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        void OnDrawGizmosSelected()
        {
            EnsureBuilt();
            if (pos == null) return;
            Gizmos.color = Color.cyan;
            for (int i = 0; i < pos.Length - 1; i++)
                Gizmos.DrawLine(transform.TransformPoint(pos[i]), transform.TransformPoint(pos[i + 1]));
        }
    }
}