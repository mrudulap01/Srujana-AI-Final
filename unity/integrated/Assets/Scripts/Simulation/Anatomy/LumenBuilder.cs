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
                    float rawT = Vector3.Dot(p - a, ab) / den;
                    if (rawT > 1f && i < pts.Length - 2 && rad[i + 1] < rad[i] - 1e-4f) continue;
                    float t = Mathf.Clamp01(rawT);
                    float lim = Mathf.Lerp(rad[i], rad[i + 1], t) + tolerance;
                    if ((p - (a + ab * t)).sqrMagnitude <= lim * lim) return true;
                }
            }
            return false;
        }

        /// <summary>Signed distance (m) from p to the lumen wall boundary: positive inside, negative outside.</summary>
        public float SignedClearance(Vector3 p)
        {
            float best = float.NegativeInfinity;
            if (hubRadius > 0f)
            {
                float c = hubRadius - Vector3.Distance(p, hub);
                if (c > best) best = c;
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
                    float rawT = Vector3.Dot(p - a, ab) / den;
                    if (rawT > 1f && i < pts.Length - 2 && rad[i + 1] < rad[i] - 1e-4f) continue;
                    float t = Mathf.Clamp01(rawT);
                    float lim = Mathf.Lerp(rad[i], rad[i + 1], t);
                    float c = lim - Vector3.Distance(p, a + ab * t);
                    if (c > best) best = c;
                }
            }
            return best;
        }

        /// <summary>True when a sphere of radius around p fits inside the lumen.</summary>
        public bool ContainsSphere(Vector3 p, float radius)
        {
            return SignedClearance(p) >= radius;
        }

        /// <summary>
        /// Pulls p radially inward toward the nearest lumen axis/hub so a sphere of radius fits inside
        /// (or rests on the centerline if the local lumen radius is smaller than radius).
        /// </summary>
        public Vector3 ClampInsideSphere(Vector3 p, float radius)
        {
            Vector3 bestCenter = p;
            float bestClearance = float.NegativeInfinity;
            float bestR = 0f;

            if (hubRadius > 0f)
            {
                float c = hubRadius - Vector3.Distance(p, hub);
                if (c > bestClearance)
                {
                    bestClearance = c;
                    bestCenter = hub;
                    bestR = hubRadius;
                }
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
                    float rawT = Vector3.Dot(p - a, ab) / den;
                    if (rawT > 1f && i < pts.Length - 2 && rad[i + 1] < rad[i] - 1e-4f) continue;
                    float t = Mathf.Clamp01(rawT);
                    Vector3 closest = a + ab * t;
                    float r = Mathf.Lerp(rad[i], rad[i + 1], t);
                    float c = r - Vector3.Distance(p, closest);
                    if (c > bestClearance)
                    {
                        bestClearance = c;
                        bestCenter = closest;
                        bestR = r;
                    }
                }
            }

            if (bestClearance >= radius || bestClearance == float.NegativeInfinity) return p;

            float maxOffset = Mathf.Max(0f, bestR - radius);
            Vector3 radial = p - bestCenter;
            float dist = radial.magnitude;
            if (dist <= 1e-7f) return bestCenter;
            return bestCenter + radial * (maxOffset / dist);
        }

        /// <summary>
        /// Unit vector pointing toward the ureter opening (index 0 of tubePts[0]) along the nearest lumen centerline.
        /// Returns Vector3.zero if no path points exist. Zero heap allocations.
        /// </summary>
        public Vector3 OutflowDirection(Vector3 p)
        {
            float bestDistSq = float.MaxValue;
            Vector3 bestDir = Vector3.zero;
            int bestTube = -1;

            for (int k = 0; k < tubePts.Count; k++)
            {
                Vector3[] pts = tubePts[k];
                for (int i = 0; i < pts.Length - 1; i++)
                {
                    Vector3 a = pts[i];
                    Vector3 ab = pts[i + 1] - a;
                    float den = ab.sqrMagnitude;
                    if (den < 1e-14f) continue;
                    float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / den);
                    float dSq = (p - (a + ab * t)).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestTube = k;
                        bestDir = -ab.normalized; // points from proximal/tip toward index 0 (hub or ureter opening)
                    }
                }
            }

            // If in a calyx near the pelvis hub, blend/steer down the ureter tube (tube 0) toward index 0.
            if (bestTube > 0 && tubePts.Count > 0 && tubePts[0].Length >= 2)
            {
                float hubDistSq = (p - hub).sqrMagnitude;
                if (hubRadius > 0f && hubDistSq <= hubRadius * hubRadius * 1.44f)
                {
                    Vector3[] u = tubePts[0];
                    Vector3 dirU = u[u.Length - 2] - u[u.Length - 1];
                    if (dirU.sqrMagnitude > 1e-14f) bestDir = dirU.normalized;
                }
            }

            return bestDir;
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
        /// <summary>When true, uses smooth tapered calyceal dome enclosure and seamless centroid junction culling.</summary>
        public static bool smoothLumenGeometry = true;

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

            if (!smoothLumenGeometry)
            {
                var rLegacy = (float[])rad.Clone();
                float fromEndLegacy = 0f;
                for (int i = n - 1; i >= 0; i--)
                {
                    if (i < n - 1) fromEndLegacy += Vector3.Distance(pts[i], pts[i + 1]);
                    if (fromEndLegacy > 2f * enclose) break;
                    rLegacy[i] = Mathf.Max(rLegacy[i], enclose);
                }

                var npLegacy = new List<Vector3>(pts);
                var nrLegacy = new List<float>(rLegacy);
                int extraLegacy = Mathf.CeilToInt(enclose / 0.002f);
                for (int k = 1; k <= extraLegacy; k++)
                {
                    float d = Mathf.Min(k * 0.002f, enclose);
                    npLegacy.Add(pts[n - 1] + tangent * d);
                    nrLegacy.Add(enclose);
                }
                pts = npLegacy.ToArray();
                rad = nrLegacy.ToArray();
                return;
            }

            float totalLen = 0f;
            var fromEnd = new float[n];
            for (int i = n - 2; i >= 0; i--)
            {
                totalLen += Vector3.Distance(pts[i], pts[i + 1]);
                fromEnd[i] = totalLen;
            }

            float flareLen = Mathf.Max(0.002f, Mathf.Min(totalLen * 0.78f, 1.5f * enclose));
            var r = (float[])rad.Clone();
            for (int i = n - 1; i >= 0; i--)
            {
                float d = fromEnd[i];
                float sphereR = d < enclose ? Mathf.Sqrt(Mathf.Max(0f, enclose * enclose - d * d)) : 0f;
                float taperR = 0f;
                if (d < flareLen)
                {
                    float u = 1f - d / flareLen;
                    float s = u * u * (3f - 2f * u);
                    taperR = Mathf.Lerp(rad[i], enclose, s);
                }
                r[i] = Mathf.Max(r[i], sphereR, taperR);
            }

            var np = new List<Vector3>(pts);
            var nr = new List<float>(r);
            int extra = Mathf.Max(8, Mathf.CeilToInt(enclose / 0.001f));
            for (int k = 1; k <= extra; k++)
            {
                float angle = (Mathf.PI * 0.5f) * k / extra;
                float d = Mathf.Sin(angle) * enclose;
                float domeR = Mathf.Max(0.0003f, Mathf.Cos(angle) * enclose);
                np.Add(pts[n - 1] + tangent * d);
                nr.Add(domeR);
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
            if (smoothLumenGeometry)
            {
                if (f.InsideOther((pa + pb + pc) / 3f, self))
                    return; // centroid culling prevents black gaps at junctions while still trimming interior overlaps
            }
            else
            {
                if (f.InsideOther((pa + pb + pc) / 3f, self) || f.InsideOther(pa, self) ||
                    f.InsideOther(pb, self) || f.InsideOther(pc, self))
                    return; // this piece of wall is inside another part of the lumen
            }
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