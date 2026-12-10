using System;
using System.Collections.Generic;
using UnityEngine;

namespace SurgiTwin.Simulation.Fragmentation
{
    /// <summary>
    /// Shared voxel grid of one stone. Fragments are subsets (HashSet of flat indices) of this grid.
    /// Grid space = the original stone's local space (metres). Filled voxels never touch the grid border.
    /// </summary>
    public sealed class VoxelGrid
    {
        public int nx, ny, nz;
        public Vector3 origin;
        public float voxel;
        public float volumeScale = 1f;      // makes voxel volume add up to the real mesh volume

        // Reusable stamped scratch buffers for lock-free single-thread fast BuildSmoothMesh
        int[] occStamp;
        int occEpoch;
        int[] dualStamp;
        int[] dualToIdx;
        int dualEpoch;
        readonly List<DualCellAcc> dualScratch = new List<DualCellAcc>(4096);
        readonly List<int> quadScratch = new List<int>(16384);

        public float VoxelVolumeM3 { get { return voxel * voxel * voxel * volumeScale; } }
        public float VolumeM3(int count) { return count * VoxelVolumeM3; }

        public int Index(int ix, int iy, int iz) { return ix + nx * (iy + ny * iz); }

        public void Decode(int idx, out int ix, out int iy, out int iz)
        {
            ix = idx % nx;
            int r = idx / nx;
            iy = r % ny;
            iz = r / ny;
        }

        public Vector3 Center(int idx)
        {
            int ix, iy, iz;
            Decode(idx, out ix, out iy, out iz);
            return origin + new Vector3(ix + 0.5f, iy + 0.5f, iz + 0.5f) * voxel;
        }

        public Vector3 Centroid(HashSet<int> set)
        {
            Vector3 sum = Vector3.zero;
            foreach (int i in set) sum += Center(i);
            return set.Count > 0 ? sum / set.Count : Vector3.zero;
        }

        // ---------------------------------------------------------------- voxelise a closed mesh
        public static VoxelGrid Voxelize(Mesh mesh, int resolution, float targetVolumeM3, out HashSet<int> filled)
        {
            Vector3[] verts = mesh.vertices;
            int[] tri = mesh.triangles;
            Bounds b = mesh.bounds;
            float longest = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
            if (longest <= 0f || tri.Length < 3) throw new ArgumentException("Stone mesh is empty.");

            var g = new VoxelGrid();
            g.voxel = longest / Mathf.Max(8, resolution);
            g.origin = b.min - Vector3.one * g.voxel;
            g.nx = Mathf.CeilToInt(b.size.x / g.voxel) + 3;
            g.ny = Mathf.CeilToInt(b.size.y / g.voxel) + 3;
            g.nz = Mathf.CeilToInt(b.size.z / g.voxel) + 3;

            int tc = tri.Length / 3;
            var P = new double[tc * 9];
            var minY = new double[tc]; var maxY = new double[tc];
            var minZ = new double[tc]; var maxZ = new double[tc];
            for (int t = 0; t < tc; t++)
            {
                Vector3 a = verts[tri[t * 3]], bb = verts[tri[t * 3 + 1]], c = verts[tri[t * 3 + 2]];
                P[t * 9 + 0] = a.x; P[t * 9 + 1] = a.y; P[t * 9 + 2] = a.z;
                P[t * 9 + 3] = bb.x; P[t * 9 + 4] = bb.y; P[t * 9 + 5] = bb.z;
                P[t * 9 + 6] = c.x; P[t * 9 + 7] = c.y; P[t * 9 + 8] = c.z;
                minY[t] = Math.Min(a.y, Math.Min(bb.y, c.y)); maxY[t] = Math.Max(a.y, Math.Max(bb.y, c.y));
                minZ[t] = Math.Min(a.z, Math.Min(bb.z, c.z)); maxZ[t] = Math.Max(a.z, Math.Max(bb.z, c.z));
            }

            filled = new HashSet<int>();
            var xs = new List<double>(16);
            bool oddWarn = false;
            double vox = g.voxel;

            for (int iz = 0; iz < g.nz; iz++)
            {
                double z = g.origin.z + (iz + 0.5 + 0.0291) * vox;       // tiny offset: never hit an edge exactly
                for (int iy = 0; iy < g.ny; iy++)
                {
                    double y = g.origin.y + (iy + 0.5 + 0.0137) * vox;
                    xs.Clear();
                    for (int t = 0; t < tc; t++)
                    {
                        if (y < minY[t] || y > maxY[t] || z < minZ[t] || z > maxZ[t]) continue;
                        int o = t * 9;
                        double e1y = P[o + 4] - P[o + 1], e1z = P[o + 5] - P[o + 2];
                        double e2y = P[o + 7] - P[o + 1], e2z = P[o + 8] - P[o + 2];
                        double d = e1y * e2z - e2y * e1z;
                        if (Math.Abs(d) < 1e-18) continue;
                        double py = y - P[o + 1], pz = z - P[o + 2];
                        double u = (py * e2z - e2y * pz) / d;
                        double w = (e1y * pz - py * e1z) / d;
                        if (u < 0.0 || w < 0.0 || u + w > 1.0) continue;
                        xs.Add(P[o + 0] + u * (P[o + 3] - P[o + 0]) + w * (P[o + 6] - P[o + 0]));
                    }
                    if (xs.Count < 2) continue;
                    xs.Sort();
                    if ((xs.Count & 1) == 1) { oddWarn = true; xs.RemoveAt(xs.Count - 1); }

                    for (int k = 0; k + 1 < xs.Count; k += 2)
                    {
                        int i0 = Math.Max(0, (int)Math.Ceiling((xs[k] - g.origin.x) / vox - 0.5));
                        int i1 = Math.Min(g.nx - 1, (int)Math.Ceiling((xs[k + 1] - g.origin.x) / vox - 0.5) - 1);
                        for (int ix = i0; ix <= i1; ix++) filled.Add(g.Index(ix, iy, iz));
                    }
                }
            }

            if (oddWarn) Debug.LogWarning("Stone mesh may not be watertight (odd surface crossings). Volume could be slightly off.");
            if (filled.Count == 0) throw new InvalidOperationException("Voxelisation produced no voxels.");

            float raw = filled.Count * g.voxel * g.voxel * g.voxel;
            if (targetVolumeM3 > 0f)
            {
                float scale = targetVolumeM3 / raw;
                if (scale > 0.7f && scale < 1.4f) g.volumeScale = scale;
                else Debug.LogWarning("Voxel volume differs a lot from the mesh volume (factor " + scale.ToString("F2") + "). Using raw voxel volume.");
            }
            return g;
        }

        // ---------------------------------------------------------------- editing
        public int RemoveNearest(HashSet<int> set, Vector3 gridPoint, int count)
        {
            count = Mathf.Min(count, set.Count);
            if (count <= 0) return 0;
            int n = set.Count;
            var keys = new float[n];
            var items = new int[n];
            int i = 0;
            foreach (int idx in set)
            {
                items[i] = idx;
                keys[i] = (Center(idx) - gridPoint).sqrMagnitude;
                i++;
            }
            Array.Sort(keys, items);
            for (int k = 0; k < count; k++) set.Remove(items[k]);
            return count;
        }

        public List<HashSet<int>> Components(HashSet<int> set)
        {
            var result = new List<HashSet<int>>();
            var visited = new HashSet<int>();
            var stack = new Stack<int>();
            int[] offs = { 1, -1, nx, -nx, nx * ny, -nx * ny };

            foreach (int start in set)
            {
                if (!visited.Add(start)) continue;
                var comp = new HashSet<int>();
                comp.Add(start);
                stack.Push(start);
                while (stack.Count > 0)
                {
                    int c = stack.Pop();
                    for (int k = 0; k < 6; k++)
                    {
                        int n = c + offs[k];
                        if (set.Contains(n) && visited.Add(n)) { comp.Add(n); stack.Push(n); }
                    }
                }
                result.Add(comp);
            }
            return result;
        }

        /// <summary>Splits a voxel set into 'parts' pieces (weighted Voronoi cells), then separates disconnected pieces.</summary>
        public List<HashSet<int>> VoronoiSplit(HashSet<int> set, int parts, System.Random rng)
        {
            var result = new List<HashSet<int>>();
            int n = set.Count;
            parts = Mathf.Clamp(parts, 2, 4);
            if (n < parts) { result.Add(set); return result; }

            var arr = new int[n];
            set.CopyTo(arr);
            var c = new Vector3[n];
            for (int i = 0; i < n; i++) c[i] = Center(arr[i]);

            var seeds = new List<Vector3>();
            seeds.Add(c[rng.Next(n)]);
            while (seeds.Count < parts)
            {
                int best = 0;
                float bestD = -1f;
                for (int s = 0; s < 48; s++)
                {
                    int i = rng.Next(n);
                    float dmin = float.MaxValue;
                    for (int k = 0; k < seeds.Count; k++) dmin = Mathf.Min(dmin, (c[i] - seeds[k]).sqrMagnitude);
                    if (dmin > bestD) { bestD = dmin; best = i; }
                }
                seeds.Add(c[best]);
            }

            float spread = 0f; int pairs = 0;
            for (int a = 0; a < seeds.Count; a++)
                for (int b = a + 1; b < seeds.Count; b++) { spread += (seeds[a] - seeds[b]).sqrMagnitude; pairs++; }
            spread = pairs > 0 ? spread / pairs : 0f;

            var w = new float[parts];
            for (int k = 0; k < parts; k++) w[k] = (float)rng.NextDouble() * 0.1f * spread;

            var groups = new HashSet<int>[parts];
            for (int k = 0; k < parts; k++) groups[k] = new HashSet<int>();
            for (int i = 0; i < n; i++)
            {
                int bk = 0;
                float bv = float.MaxValue;
                for (int k = 0; k < parts; k++)
                {
                    float v = (c[i] - seeds[k]).sqrMagnitude - w[k];
                    if (v < bv) { bv = v; bk = k; }
                }
                groups[bk].Add(arr[i]);
            }
            for (int k = 0; k < parts; k++)
                if (groups[k].Count > 0) result.AddRange(Components(groups[k]));
            return result;
        }

        // ---------------------------------------------------------------- mesh from voxels
        static readonly Vector3[] Dirs =
        {
            Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back
        };

        /// <summary>Blocky outer surface of a voxel set, positioned relative to frameOrigin (a point in grid space).</summary>
        public Mesh BuildMesh(HashSet<int> set, Vector3 frameOrigin, string meshName)
        {
            var verts = new List<Vector3>(set.Count * 2);
            var norms = new List<Vector3>(set.Count * 2);
            var tris = new List<int>(set.Count * 3);
            int[] offs = { 1, -1, nx, -nx, nx * ny, -nx * ny };
            float h = voxel * 0.5f;

            foreach (int idx in set)
            {
                Vector3 c = Center(idx) - frameOrigin;
                for (int k = 0; k < 6; k++)
                {
                    if (set.Contains(idx + offs[k])) continue;
                    Vector3 nrm = Dirs[k];
                    Vector3 u, v;
                    if (k < 2) { u = Vector3.up; v = Vector3.forward; }
                    else if (k < 4) { u = Vector3.right; v = Vector3.forward; }
                    else { u = Vector3.right; v = Vector3.up; }

                    Vector3 f = c + nrm * h;
                    int b = verts.Count;
                    verts.Add(f - u * h - v * h);
                    verts.Add(f + u * h - v * h);
                    verts.Add(f + u * h + v * h);
                    verts.Add(f - u * h + v * h);
                    norms.Add(nrm); norms.Add(nrm); norms.Add(nrm); norms.Add(nrm);

                    Vector3 cr = Vector3.Cross(verts[b + 1] - verts[b], verts[b + 2] - verts[b]);
                    if (Vector3.Dot(cr, nrm) > 0f)
                    {
                        tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
                        tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);
                    }
                    else
                    {
                        tris.Add(b); tris.Add(b + 2); tris.Add(b + 1);
                        tris.Add(b); tris.Add(b + 3); tris.Add(b + 2);
                    }
                }
            }

            var mesh = new Mesh { name = meshName };
            if (verts.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        struct DualCellAcc
        {
            public int index;
            public int count;
            public Vector3 sum;
        }

        static readonly int[] Dx = { 1, -1, 0, 0, 0, 0 };
        static readonly int[] Dy = { 0, 0, 1, -1, 0, 0 };
        static readonly int[] Dz = { 0, 0, 0, 0, 1, -1 };

        /// <summary>
        /// Display-only Naive Surface Nets smooth mesh from the occupied voxel set.
        /// Uses reusable flat stamped arrays for O(1) lookup with minimal GC pressure.
        /// Keeps physics colliders separate and produces an outward-facing manifold surface.
        /// </summary>
        public Mesh BuildSmoothMesh(HashSet<int> set, Vector3 frameOrigin, string meshName)
        {
            if (set == null || set.Count == 0)
            {
                return new Mesh { name = meshName + "_SmoothEmpty" };
            }

            int totalVoxels = nx * ny * nz;
            if (occStamp == null || occStamp.Length < totalVoxels)
            {
                occStamp = new int[totalVoxels];
                occEpoch = 0;
            }
            if (++occEpoch == int.MaxValue)
            {
                Array.Clear(occStamp, 0, totalVoxels);
                occEpoch = 1;
            }
            int occMark = occEpoch;
            foreach (int idx in set)
            {
                if ((uint)idx < (uint)totalVoxels) occStamp[idx] = occMark;
            }

            int sx = nx + 1;
            int sy = ny + 1;
            int sz = nz + 1;
            int sxy = sx * sy;
            int totalDual = sx * sy * sz;
            if (dualStamp == null || dualStamp.Length < totalDual)
            {
                dualStamp = new int[totalDual];
                dualToIdx = new int[totalDual];
                dualEpoch = 0;
            }
            if (++dualEpoch == int.MaxValue)
            {
                Array.Clear(dualStamp, 0, totalDual);
                dualEpoch = 1;
            }
            int dualMark = dualEpoch;

            dualScratch.Clear();
            quadScratch.Clear();
            float h = voxel * 0.5f;

            foreach (int idx in set)
            {
                Decode(idx, out int ix, out int iy, out int iz);
                Vector3 cVoxel = origin + new Vector3(ix + 0.5f, iy + 0.5f, iz + 0.5f) * voxel;

                for (int k = 0; k < 6; k++)
                {
                    int nxIdx = ix + Dx[k];
                    int nyIdx = iy + Dy[k];
                    int nzIdx = iz + Dz[k];
                    if (nxIdx >= 0 && nxIdx < nx && nyIdx >= 0 && nyIdx < ny && nzIdx >= 0 && nzIdx < nz)
                    {
                        if (occStamp[nxIdx + nx * (nyIdx + ny * nzIdx)] == occMark) continue;
                    }

                    Vector3 crossingMid = cVoxel + new Vector3(Dx[k], Dy[k], Dz[k]) * h;

                    int c0, c1, c2, c3;
                    if (k == 0)
                    {
                        int cx = ix + 1;
                        c0 = cx + sx * (iy + sy * iz);
                        c1 = cx + sx * ((iy + 1) + sy * iz);
                        c2 = cx + sx * ((iy + 1) + sy * (iz + 1));
                        c3 = cx + sx * (iy + sy * (iz + 1));
                    }
                    else if (k == 1)
                    {
                        int cx = ix;
                        c0 = cx + sx * (iy + sy * iz);
                        c1 = cx + sx * (iy + sy * (iz + 1));
                        c2 = cx + sx * ((iy + 1) + sy * (iz + 1));
                        c3 = cx + sx * ((iy + 1) + sy * iz);
                    }
                    else if (k == 2)
                    {
                        int cy = iy + 1;
                        c0 = ix + sx * (cy + sy * iz);
                        c1 = ix + sx * (cy + sy * (iz + 1));
                        c2 = (ix + 1) + sx * (cy + sy * (iz + 1));
                        c3 = (ix + 1) + sx * (cy + sy * iz);
                    }
                    else if (k == 3)
                    {
                        int cy = iy;
                        c0 = ix + sx * (cy + sy * iz);
                        c1 = (ix + 1) + sx * (cy + sy * iz);
                        c2 = (ix + 1) + sx * (cy + sy * (iz + 1));
                        c3 = ix + sx * (cy + sy * (iz + 1));
                    }
                    else if (k == 4)
                    {
                        int cz = iz + 1;
                        c0 = ix + sx * (iy + sy * cz);
                        c1 = (ix + 1) + sx * (iy + sy * cz);
                        c2 = (ix + 1) + sx * ((iy + 1) + sy * cz);
                        c3 = ix + sx * ((iy + 1) + sy * cz);
                    }
                    else
                    {
                        int cz = iz;
                        c0 = ix + sx * (iy + sy * cz);
                        c1 = ix + sx * ((iy + 1) + sy * cz);
                        c2 = (ix + 1) + sx * ((iy + 1) + sy * cz);
                        c3 = (ix + 1) + sx * (iy + sy * cz);
                    }

                    int i0 = AccumulateDualFast(dualStamp, dualToIdx, dualMark, dualScratch, c0, crossingMid);
                    int i1 = AccumulateDualFast(dualStamp, dualToIdx, dualMark, dualScratch, c1, crossingMid);
                    int i2 = AccumulateDualFast(dualStamp, dualToIdx, dualMark, dualScratch, c2, crossingMid);
                    int i3 = AccumulateDualFast(dualStamp, dualToIdx, dualMark, dualScratch, c3, crossingMid);
                    quadScratch.Add(i0); quadScratch.Add(i1); quadScratch.Add(i2); quadScratch.Add(i3);
                }
            }

            var verts = new Vector3[dualScratch.Count];
            for (int i = 0; i < dualScratch.Count; i++)
            {
                DualCellAcc acc = dualScratch[i];
                Vector3 pos = acc.count > 0 ? (acc.sum / acc.count) - frameOrigin : Vector3.zero;
                if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsNaN(pos.z)) pos = Vector3.zero;
                verts[i] = pos;
            }

            var tris = new int[(quadScratch.Count / 4) * 6];
            int ti = 0;
            for (int q = 0; q < quadScratch.Count; q += 4)
            {
                int a = quadScratch[q];
                int b = quadScratch[q + 1];
                int c = quadScratch[q + 2];
                int d = quadScratch[q + 3];
                if ((verts[a] - verts[c]).sqrMagnitude <= (verts[b] - verts[d]).sqrMagnitude)
                {
                    tris[ti++] = a; tris[ti++] = b; tris[ti++] = c;
                    tris[ti++] = a; tris[ti++] = c; tris[ti++] = d;
                }
                else
                {
                    tris[ti++] = b; tris[ti++] = c; tris[ti++] = d;
                    tris[ti++] = b; tris[ti++] = d; tris[ti++] = a;
                }
            }

            var smooth = new Mesh { name = meshName + "_Smooth" };
            if (verts.Length > 65000) smooth.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            smooth.SetVertices(verts);
            smooth.SetTriangles(tris, 0);
            smooth.RecalculateNormals();
            smooth.RecalculateBounds();
            return smooth;
        }

        static int AccumulateDualFast(int[] stampArr, int[] toIdxArr, int mark, List<DualCellAcc> list, int dualKey, Vector3 mid)
        {
            if (stampArr[dualKey] != mark)
            {
                int idx = list.Count;
                stampArr[dualKey] = mark;
                toIdxArr[dualKey] = idx;
                list.Add(new DualCellAcc { index = idx, count = 1, sum = mid });
                return idx;
            }
            int existingIdx = toIdxArr[dualKey];
            DualCellAcc acc = list[existingIdx];
            acc.count++;
            acc.sum += mid;
            list[existingIdx] = acc;
            return existingIdx;
        }
    }
}