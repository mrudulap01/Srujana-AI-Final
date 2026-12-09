using System.Collections.Generic;
using UnityEngine;

namespace SurgiTwin.Simulation.Anatomy
{
    /// <summary>
    /// The set of lumen parts (tubes along the centerlines + the hub sphere).
    /// A wall triangle is thrown away when it lies INSIDE another part, so the parts form one connected lumen.
    /// </summary>
    public sealed class LumenField
    {
        public readonly List<Vector3[]> tubePts = new List<Vector3[]>();
        public readonly List<float[]> tubeRad = new List<float[]>();
        public Vector3 hub;
        public float hubRadius;
        public float margin = 0.0002f;      // 0.2 mm

        bool InsideTube(Vector3 p, int k)
        {
            Vector3[] pts = tubePts[k];
            float[] rad = tubeRad[k];
            for (int i = 0; i < pts.Length - 1; i++)
            {
                Vector3 a = pts[i];
                Vector3 ab = pts[i + 1] - a;
                float den = ab.sqrMagnitude;
                if (den < 1e-14f) continue;
                float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / den);
                float lim = Mathf.Lerp(rad[i], rad[i + 1], t) - margin;
                if (lim > 0f && (p - (a + ab * t)).sqrMagnitude < lim * lim) return true;
            }
            return false;
        }

        bool InsideHub(Vector3 p)
        {
            float lim = hubRadius - margin;
            return lim > 0f && (p - hub).sqrMagnitude < lim * lim;
        }

        /// <summary>True when p lies inside the union of all tubes and the hub (with a small tolerance).</summary>
        public bool Contains(Vector3 p, float tolerance)
        {
            if (hubRadius > 0f)
            {
                float hr = hubRadius + tolerance;
                if ((p - hub).sqrMagnitude <= hr * hr) return true;
            }
            for (int k = 0; k < tubePts.Count; k++)
            {
                Vector3[] pts = tubePts[k];
                float[] rad = tubeRad[k];
                for (int i = 0; i < pts.Length - 1; i++)
                {
                    Vector3 a = pts[i];
                    Vector3 ab = pts[i + 1] - a;
                    float den = ab.sqrMagnitude;
                    if (den < 1e-14f) continue;
                    float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / den);
                    float lim = Mathf.Lerp(rad[i], rad[i + 1], t) + tolerance;
                    if ((p - (a + ab * t)).sqrMagnitude <= lim * lim) return true;
                }
            }
            return false;
        }

        /// <summary>Is p inside any part other than 'self' (self = -1 means the hub sphere itself)?</summary>
        public bool InsideOther(Vector3 p, int self)
        {
            if (self >= 0 && InsideHub(p)) return true;
            for (int k = 0; k < tubePts.Count; k++)
            {
                if (k == self) continue;
                if (InsideTube(p, k)) return true;
            }
            return false;
        }
    }

    public static class LumenBuilder
    {
        /// <summary>Resamples a polyline (and its radii) to an even spacing. Both end points are kept exactly.</summary>
        public static void Resample(Vector3[] pts, float[] rad, float spacing, out Vector3[] outPts, out float[] outRad)
        {
            int n = pts.Length;
            var cum = new float[n];
            for (int i = 1; i < n; i++) cum[i] = cum[i - 1] + Vector3.Distance(pts[i], pts[i - 1]);
            float total = cum[n - 1];

            int m = Mathf.Max(2, Mathf.CeilToInt(total / Mathf.Max(spacing, 1e-4f)) + 1);
            outPts = new Vector3[m];
            outRad = new float[m];

            int seg = 0;
            for (int k = 0; k < m; k++)
            {
                float s = total * k / (m - 1);
                while (seg < n - 2 && cum[seg + 1] < s) seg++;
                float len = cum[seg + 1] - cum[seg];
                float f = len > 1e-9f ? Mathf.Clamp01((s - cum[seg]) / len) : 0f;
                outPts[k] = Vector3.Lerp(pts[seg], pts[seg + 1], f);
                outRad[k] = Mathf.Lerp(rad[seg], rad[seg + 1], f);
            }
        }

        /// <summary>
        /// Makes a calyx tube (hub -> tip) swallow the stone sitting at its tip: the last stretch is widened to
        /// 'enclose' and the tube continues past the end by 'enclose', so the whole stone lies inside the lumen.
        /// </summary>
        public static void EncloseStone(ref Vector3[] pts, ref float[] rad, float enclose)
        {
            int n = pts.Length;
            if (n < 2 || enclose <= 0f) return;
            Vector3 tangent = pts[n - 1] - pts[n - 2];
            if (tangent.sqrMagnitude < 1e-12f) return;
            tangent.Normalize();

            var r = (float[])rad.Clone();
            float fromEnd = 0f;
            for (int i = n - 1; i >= 0; i--)
            {
                if (i < n - 1) fromEnd += Vector3.Distance(pts[i], pts[i + 1]);
                if (fromEnd > 2f * enclose) break;
                r[i] = Mathf.Max(r[i], enclose);
            }

            var np = new List<Vector3>(pts);
            var nr = new List<float>(r);
            int extra = Mathf.CeilToInt(enclose / 0.002f);
            for (int k = 1; k <= extra; k++)
            {
                float d = Mathf.Min(k * 0.002f, enclose);
                np.Add(pts[n - 1] + tangent * d);
                nr.Add(enclose);
            }
            pts = np.ToArray();
            rad = nr.ToArray();
        }

        /// <summary>Tube along a centerline. Walls face INWARD. capEnd closes the far end (calyx tip).</summary>
        public static Mesh BuildTube(LumenField field, int tubeIndex, bool capEnd, string meshName, int sides)
        {
            Vector3[] pts = field.tubePts[tubeIndex];
            float[] radii = field.tubeRad[tubeIndex];
            int n = pts.Length;
            if (n < 2) throw new System.ArgumentException("A tube needs at least 2 points.");
            sides = Mathf.Max(8, sides);

            var verts = new Vector3[n * sides + (capEnd ? 1 : 0)];

            Vector3 t0 = (pts[1] - pts[0]).normalized;
            Vector3 normal = Vector3.Cross(t0, Vector3.up);
            if (normal.sqrMagnitude < 1e-6f) normal = Vector3.Cross(t0, Vector3.right);
            normal.Normalize();

            Vector3 tLast = t0;
            for (int i = 0; i < n; i++)
            {
                Vector3 t;
                if (i == 0) t = pts[1] - pts[0];
                else if (i == n - 1) t = pts[n - 1] - pts[n - 2];
                else t = pts[i + 1] - pts[i - 1];
                if (t.sqrMagnitude < 1e-14f) t = tLast;
                t.Normalize();
                tLast = t;

                Vector3 nn = normal - Vector3.Dot(normal, t) * t;      // parallel transport
                if (nn.sqrMagnitude < 1e-10f)
                {
                    nn = Vector3.Cross(t, Vector3.up);
                    if (nn.sqrMagnitude < 1e-6f) nn = Vector3.Cross(t, Vector3.right);
                }
                normal = nn.normalized;
                Vector3 binormal = Vector3.Cross(t, normal);

                for (int j = 0; j < sides; j++)
                {
                    float a = (float)j / sides * Mathf.PI * 2f;
                    verts[i * sides + j] = pts[i] + (Mathf.Cos(a) * normal + Mathf.Sin(a) * binormal) * radii[i];
                }
            }

            var tris = new List<int>(n * sides * 6);
            for (int i = 0; i < n - 1; i++)
            {
                for (int j = 0; j < sides; j++)
                {
                    int a = i * sides + j;
                    int b = i * sides + (j + 1) % sides;
                    int c = (i + 1) * sides + j;
                    int d = (i + 1) * sides + (j + 1) % sides;
                    AddIfKept(tris, verts, field, tubeIndex, a, c, b);     // inward-facing winding
                    AddIfKept(tris, verts, field, tubeIndex, b, c, d);
                }
            }

            if (capEnd)
            {
                int centre = n * sides;
                verts[centre] = pts[n - 1];
                int ring = (n - 1) * sides;
                for (int j = 0; j < sides; j++)
                    AddIfKept(tris, verts, field, tubeIndex, centre, ring + (j + 1) % sides, ring + j);
            }

            return MakeMesh(meshName, verts, tris);
        }

        /// <summary>The renal pelvis hub: a sphere whose walls face inward; triangles inside the tubes are removed.</summary>
        public static Mesh BuildHub(LumenField field, string meshName)
        {
            const int S = 64, L = 48;
            int stride = S + 1;
            var verts = new Vector3[stride * (L + 1)];
            for (int lat = 0; lat <= L; lat++)
            {
                float th = Mathf.PI * lat / L;
                for (int lon = 0; lon <= S; lon++)
                {
                    float ph = 2f * Mathf.PI * lon / S;
                    var d = new Vector3(Mathf.Sin(th) * Mathf.Cos(ph), Mathf.Cos(th), Mathf.Sin(th) * Mathf.Sin(ph));
                    verts[lat * stride + lon] = field.hub + d * field.hubRadius;
                }
            }

            var tris = new List<int>();
            for (int lat = 0; lat < L; lat++)
            {
                for (int lon = 0; lon < S; lon++)
                {
                    int i0 = lat * stride + lon;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    AddIfKept(tris, verts, field, -1, i0, i2, i1);         // inward-facing winding
                    AddIfKept(tris, verts, field, -1, i1, i2, i3);
                }
            }
            return MakeMesh(meshName, verts, tris);
        }

        static void AddIfKept(List<int> tris, Vector3[] v, LumenField f, int self, int a, int b, int c)
        {
            Vector3 pa = v[a], pb = v[b], pc = v[c];
            if ((pa - pb).sqrMagnitude < 1e-14f || (pb - pc).sqrMagnitude < 1e-14f || (pa - pc).sqrMagnitude < 1e-14f)
                return;     // degenerate (sphere poles)
            if (f.InsideOther((pa + pb + pc) / 3f, self) || f.InsideOther(pa, self) ||
                f.InsideOther(pb, self) || f.InsideOther(pc, self))
                return;     // this piece of wall is inside another part of the lumen
            tris.Add(a); tris.Add(b); tris.Add(c);
        }

        static Mesh MakeMesh(string meshName, Vector3[] verts, List<int> tris)
        {
            var mesh = new Mesh { name = meshName };
            if (verts.Length > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}