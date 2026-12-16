using System.Collections.Generic;
using UnityEngine;

namespace SurgiTwin.Visualization
{
    /// <summary>
    /// Display-only Taubin surface smoother (lambda = 0.5, mu = -0.53, 15 iterations) that builds
    /// welded vertex adjacency once, preserves colliders/physics meshes completely untouched, and
    /// recomputes smooth vertex normals across welded seams.
    /// </summary>
    public static class TaubinDisplaySmoother
    {
        public const float DefaultLambda = 0.5f;
        public const float DefaultMu = -0.53f;
        public const int DefaultIterations = 15;

        public static Mesh CreateSmoothedDisplayMesh(
            Mesh sourceMesh,
            float lambda = DefaultLambda,
            float mu = DefaultMu,
            int iterations = DefaultIterations)
        {
            if (sourceMesh == null) return null;

            Mesh clone = Object.Instantiate(sourceMesh);
            clone.name = sourceMesh.name + "_SmoothedDisplay";
            SmoothInPlace(clone, lambda, mu, iterations);
            return clone;
        }

        public static void SmoothInPlace(
            Mesh mesh,
            float lambda = DefaultLambda,
            float mu = DefaultMu,
            int iterations = DefaultIterations)
        {
            if (mesh == null) return;
            Vector3[] rawVerts = mesh.vertices;
            int nVerts = rawVerts.Length;
            if (nVerts < 4 || iterations <= 0) return;

            int[] triangles = mesh.triangles;
            if (triangles == null || triangles.Length < 3) return;

            // Weld split/duplicate vertices by quantized spatial key so seam normals & Taubin don't crack
            var keyToCanon = new Dictionary<(int, int, int), int>(nVerts);
            int[] rawToCanon = new int[nVerts];
            var canonPositionsList = new List<Vector3>(nVerts);

            for (int i = 0; i < nVerts; i++)
            {
                Vector3 v = rawVerts[i];
                var key = (
                    Mathf.RoundToInt(v.x * 100000f),
                    Mathf.RoundToInt(v.y * 100000f),
                    Mathf.RoundToInt(v.z * 100000f)
                );
                if (!keyToCanon.TryGetValue(key, out int cid))
                {
                    cid = canonPositionsList.Count;
                    keyToCanon[key] = cid;
                    canonPositionsList.Add(v);
                }
                rawToCanon[i] = cid;
            }

            int nCanon = canonPositionsList.Count;
            if (nCanon < 4) return;

            Vector3[] pos = canonPositionsList.ToArray();
            var adjSets = new HashSet<int>[nCanon];
            for (int i = 0; i < nCanon; i++) adjSets[i] = new HashSet<int>(6);

            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int a = rawToCanon[triangles[t]];
                int b = rawToCanon[triangles[t + 1]];
                int c = rawToCanon[triangles[t + 2]];
                if (a != b) { adjSets[a].Add(b); adjSets[b].Add(a); }
                if (b != c) { adjSets[b].Add(c); adjSets[c].Add(b); }
                if (c != a) { adjSets[c].Add(a); adjSets[a].Add(c); }
            }

            // Build flat CSR adjacency once for zero per-iteration GC allocation
            int[] offsets = new int[nCanon + 1];
            int totalEdges = 0;
            for (int i = 0; i < nCanon; i++)
            {
                offsets[i] = totalEdges;
                totalEdges += adjSets[i].Count;
            }
            offsets[nCanon] = totalEdges;

            int[] neighbors = new int[totalEdges];
            for (int i = 0; i < nCanon; i++)
            {
                int write = offsets[i];
                foreach (int nb in adjSets[i]) neighbors[write++] = nb;
            }

            var buf = new Vector3[nCanon];
            for (int iter = 0; iter < iterations; iter++)
            {
                LaplacianStep(pos, buf, offsets, neighbors, lambda);
                LaplacianStep(buf, pos, offsets, neighbors, mu);
            }

            for (int i = 0; i < nVerts; i++)
            {
                rawVerts[i] = pos[rawToCanon[i]];
            }

            mesh.vertices = rawVerts;
            mesh.RecalculateBounds();
            ComputeWeldedSmoothNormals(mesh, rawVerts, rawToCanon, nCanon);
        }

        private static void LaplacianStep(
            Vector3[] src,
            Vector3[] dst,
            int[] offsets,
            int[] neighbors,
            float weight)
        {
            int n = src.Length;
            for (int i = 0; i < n; i++)
            {
                int start = offsets[i];
                int end = offsets[i + 1];
                int count = end - start;
                if (count == 0)
                {
                    dst[i] = src[i];
                    continue;
                }

                Vector3 avg = Vector3.zero;
                for (int e = start; e < end; e++)
                {
                    avg += src[neighbors[e]];
                }
                avg /= count;
                dst[i] = src[i] + weight * (avg - src[i]);
            }
        }

        private static void ComputeWeldedSmoothNormals(
            Mesh mesh,
            Vector3[] verts,
            int[] rawToCanon,
            int nCanon)
        {
            mesh.RecalculateNormals();
            Vector3[] rawNormals = mesh.normals;
            if (rawNormals == null || rawNormals.Length != verts.Length) return;

            var accum = new Vector3[nCanon];
            for (int i = 0; i < verts.Length; i++)
            {
                accum[rawToCanon[i]] += rawNormals[i];
            }
            for (int c = 0; c < nCanon; c++)
            {
                float sq = accum[c].sqrMagnitude;
                accum[c] = sq > 1e-12f ? accum[c] / Mathf.Sqrt(sq) : Vector3.up;
            }
            for (int i = 0; i < verts.Length; i++)
            {
                rawNormals[i] = accum[rawToCanon[i]];
            }
            mesh.normals = rawNormals;
        }
    }
}
