using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using SurgiTwin.Simulation.Anatomy;
using SurgiTwin.Simulation.Fragmentation;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SurgiTwin.Tests.EditMode
{
    public class PolishAndSmoothMeshTests
    {
        private readonly List<UnityEngine.Object> cleanup = new List<UnityEngine.Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = cleanup.Count - 1; i >= 0; i--)
            {
                if (cleanup[i] != null) UnityEngine.Object.DestroyImmediate(cleanup[i]);
            }
            cleanup.Clear();
        }

        private Mesh MakeSphereMesh(float radiusM)
        {
            GameObject prim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh m = UnityEngine.Object.Instantiate(prim.GetComponent<MeshFilter>().sharedMesh);
            UnityEngine.Object.DestroyImmediate(prim);
            float diam = radiusM * 2f;
            Vector3[] v = m.vertices;
            for (int i = 0; i < v.Length; i++) v[i] *= diam;
            m.vertices = v;
            m.RecalculateBounds();
            cleanup.Add(m);
            return m;
        }

        [Test]
        public void BuildSmoothMesh_TenThousandVoxels_Watertight_NoNaN_VolumeWithinTenPercent()
        {
            // Resolution 27 across sphere diameter yields ~10,300 voxels (approx 10k benchmark)
            Mesh sphere = MakeSphereMesh(0.005f);
            VoxelGrid grid = VoxelGrid.Voxelize(sphere, 27, 0f, out HashSet<int> filled);
            Assert.That(filled.Count, Is.InRange(8500, 12500), "Expected ~10k filled voxels for benchmark.");

            var sw = Stopwatch.StartNew();
            Mesh smooth = grid.BuildSmoothMesh(filled, Vector3.zero, "Smooth10kBench");
            sw.Stop();
            cleanup.Add(smooth);

            double rebuildMs = sw.Elapsed.TotalMilliseconds;
            Debug.Log($"[Phase6SmoothBench] voxels={filled.Count} verts={smooth.vertexCount} tris={smooth.triangles.Length / 3} rebuildMs={rebuildMs:F3}");

            Vector3[] verts = smooth.vertices;
            Vector3[] norms = smooth.normals;
            Assert.That(verts.Length, Is.GreaterThan(0));
            for (int i = 0; i < verts.Length; i++)
            {
                Assert.IsFalse(float.IsNaN(verts[i].x) || float.IsNaN(verts[i].y) || float.IsNaN(verts[i].z), "Smooth vertex contains NaN.");
                Assert.IsFalse(float.IsInfinity(verts[i].x) || float.IsInfinity(verts[i].y) || float.IsInfinity(verts[i].z), "Smooth vertex is infinite.");
                Assert.IsFalse(float.IsNaN(norms[i].x) || float.IsNaN(norms[i].y) || float.IsNaN(norms[i].z), "Smooth normal contains NaN.");
            }

            // Verify closed / watertight: every directed half-edge (u, v) must have its twin (v, u)
            int[] tris = smooth.triangles;
            var directedCounts = new Dictionary<long, int>(tris.Length);
            for (int i = 0; i < tris.Length; i += 3)
            {
                AddEdge(directedCounts, tris[i], tris[i + 1]);
                AddEdge(directedCounts, tris[i + 1], tris[i + 2]);
                AddEdge(directedCounts, tris[i + 2], tris[i]);
            }

            int unmatched = 0;
            foreach (KeyValuePair<long, int> kv in directedCounts)
            {
                int u = (int)(kv.Key >> 32);
                int v = (int)(kv.Key & 0xffffffffL);
                long twinKey = ((long)v << 32) | (uint)u;
                if (!directedCounts.TryGetValue(twinKey, out int twinCount) || twinCount != kv.Value)
                {
                    unmatched++;
                }
            }
            Assert.AreEqual(0, unmatched, "Smooth display mesh has open/unmatched boundary half-edges.");

            double voxelVolMm3 = grid.VolumeM3(filled.Count) * 1e9;
            float smoothVolMm3 = (float)GlbMeshReader.VolumeMm3(smooth);
            Assert.That(smoothVolMm3, Is.GreaterThan(0f), "Smooth mesh signed volume should be positive (outward normals).");

            double relErrPct = System.Math.Abs(smoothVolMm3 - voxelVolMm3) / voxelVolMm3 * 100.0;
            Debug.Log($"[Phase6SmoothVol] voxelVolMm3={voxelVolMm3:F2} smoothVolMm3={smoothVolMm3:F2} relErrPct={relErrPct:F2}");
            Assert.That(relErrPct, Is.LessThanOrEqualTo(10.0), "Smooth mesh volume must stay within 10% of voxel volume.");
        }

        [Test]
        public void TaubinDisplaySmoother_SmoothsDisplayMeshUnder300MsWithZeroNaN()
        {
            var smootherType = System.Type.GetType("SurgiTwin.Visualization.TaubinDisplaySmoother, Assembly-CSharp");
            Assert.NotNull(smootherType, "TaubinDisplaySmoother type not found in Assembly-CSharp.");

            Mesh sphere = MakeSphereMesh(0.05f);
            VoxelGrid grid = VoxelGrid.Voxelize(sphere, 24, 0f, out HashSet<int> filled);
            Mesh src = grid.BuildSmoothMesh(filled, Vector3.zero, "TaubinInput");
            cleanup.Add(src);
            int origVertCount = src.vertexCount;

            var createMethod = smootherType.GetMethod("CreateSmoothedDisplayMesh");
            Assert.NotNull(createMethod);

            var sw = Stopwatch.StartNew();
            var smoothed = (Mesh)createMethod.Invoke(null, new object[] { src, 0.5f, -0.53f, 15 });
            sw.Stop();
            cleanup.Add(smoothed);

            Debug.Log($"[L5TaubinBench] verts={smoothed.vertexCount} timeMs={sw.Elapsed.TotalMilliseconds:F2}");
            Assert.AreEqual(origVertCount, smoothed.vertexCount, "Original source mesh vertex count preserved.");
            Assert.Less(sw.Elapsed.TotalMilliseconds, 300.0, "Taubin display smoothing must stay under 300 ms.");

            Vector3[] verts = smoothed.vertices;
            Vector3[] norms = smoothed.normals;
            for (int i = 0; i < verts.Length; i++)
            {
                Assert.IsFalse(float.IsNaN(verts[i].x) || float.IsNaN(verts[i].y) || float.IsNaN(verts[i].z));
                Assert.IsFalse(float.IsNaN(norms[i].x) || float.IsNaN(norms[i].y) || float.IsNaN(norms[i].z));
            }
        }

        private static void AddEdge(Dictionary<long, int> counts, int u, int v)
        {
            long key = ((long)u << 32) | (uint)v;
            counts[key] = counts.TryGetValue(key, out int c) ? c + 1 : 1;
        }
    }
}
