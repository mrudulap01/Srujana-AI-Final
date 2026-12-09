using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using SurgiTwin.Simulation.Anatomy;
using SurgiTwin.Simulation.Fragmentation;
using UnityEngine;

namespace SurgiTwin.Tests.EditMode
{
    public class VoxelAndGeometryTests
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
        public void VoxelGrid_SphereVolumeComponentsRemoveNearestVoronoiAndSingleVoxelMesh()
        {
            // 1. Sphere voxelisation within 2% of discrete mesh volume
            Mesh sphere = MakeSphereMesh(0.004f);
            double meshVolMm3 = GlbMeshReader.VolumeMm3(sphere);
            HashSet<int> filled;
            VoxelGrid g = VoxelGrid.Voxelize(sphere, 40, 0f, out filled);
            double voxVolMm3 = g.VolumeM3(filled.Count) * 1e9;
            double relErr = Math.Abs(voxVolMm3 - meshVolMm3) / meshVolMm3;
            Assert.Less(relErr, 0.02, $"Sphere voxel volume {voxVolMm3:F2} mm3 vs mesh {meshVolMm3:F2} mm3 (err={relErr:P2})");

            // 2. Components + RemoveNearest on a small test grid
            var sg = new VoxelGrid
            {
                nx = 6,
                ny = 6,
                nz = 6,
                origin = Vector3.zero,
                voxel = 0.001f,
                volumeScale = 1f
            };
            var disconn = new HashSet<int>
            {
                sg.Index(1, 1, 1), sg.Index(2, 1, 1),
                sg.Index(4, 4, 4)
            };
            List<HashSet<int>> comps = sg.Components(disconn);
            Assert.AreEqual(2, comps.Count);

            int removed = sg.RemoveNearest(disconn, sg.Center(sg.Index(4, 4, 4)), 1);
            Assert.AreEqual(1, removed);
            Assert.IsFalse(disconn.Contains(sg.Index(4, 4, 4)));
            Assert.AreEqual(1, sg.Components(disconn).Count);

            // 3. Voronoi split keeps every voxel exactly once
            var beforeSplit = new HashSet<int>(filled);
            List<HashSet<int>> parts = g.VoronoiSplit(filled, 3, new System.Random(42));
            Assert.GreaterOrEqual(parts.Count, 2);
            var union = new HashSet<int>();
            int sumCount = 0;
            foreach (HashSet<int> p in parts)
            {
                sumCount += p.Count;
                foreach (int id in p) Assert.IsTrue(union.Add(id), "Duplicate voxel in Voronoi split.");
            }
            Assert.AreEqual(beforeSplit.Count, sumCount);
            Assert.IsTrue(union.SetEquals(beforeSplit));

            // 4. BuildMesh on a single 1 mm voxel: 24 vertices, 36 indices, +1.0 mm3 outward volume
            var singleSet = new HashSet<int> { sg.Index(2, 2, 2) };
            Mesh cube = sg.BuildMesh(singleSet, Vector3.zero, "SingleVoxel");
            cleanup.Add(cube);
            Assert.AreEqual(24, cube.vertexCount);
            Assert.AreEqual(36, cube.triangles.Length);
            Assert.AreEqual(1.0, GlbMeshReader.VolumeMm3(cube), 1e-4, "Single 1 mm voxel must have outward +1.0 mm3 volume.");
        }

        private static byte[] BuildCubeGlbBytes(float halfSideM)
        {
            Vector3[] corners =
            {
                new Vector3(-halfSideM, -halfSideM, -halfSideM), // 0
                new Vector3(+halfSideM, -halfSideM, -halfSideM), // 1
                new Vector3(+halfSideM, +halfSideM, -halfSideM), // 2
                new Vector3(-halfSideM, +halfSideM, -halfSideM), // 3
                new Vector3(-halfSideM, -halfSideM, +halfSideM), // 4
                new Vector3(+halfSideM, -halfSideM, +halfSideM), // 5
                new Vector3(+halfSideM, +halfSideM, +halfSideM), // 6
                new Vector3(-halfSideM, +halfSideM, +halfSideM), // 7
            };
            // Outward CCW triangles
            ushort[] idx =
            {
                0, 3, 2,  0, 2, 1, // -Z
                4, 5, 6,  4, 6, 7, // +Z
                0, 4, 7,  0, 7, 3, // -X
                1, 2, 6,  1, 6, 5, // +X
                0, 1, 5,  0, 5, 4, // -Y
                3, 7, 6,  3, 6, 2  // +Y
            };

            int vertBytes = corners.Length * 12; // 96
            int idxBytes = idx.Length * 2;       // 72
            int binLen = vertBytes + idxBytes;   // 168 (already 4-byte aligned)

            string json = "{"
                + "\"asset\":{\"version\":\"2.0\"},"
                + "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"indices\":1}]}],"
                + "\"accessors\":["
                + "{\"bufferView\":0,\"componentType\":5126,\"count\":8,\"type\":\"VEC3\"},"
                + "{\"bufferView\":1,\"componentType\":5123,\"count\":36,\"type\":\"SCALAR\"}"
                + "],"
                + "\"bufferViews\":["
                + "{\"buffer\":0,\"byteOffset\":0,\"byteLength\":96},"
                + "{\"buffer\":0,\"byteOffset\":96,\"byteLength\":72}"
                + "],"
                + "\"buffers\":[{\"byteLength\":168}]"
                + "}";

            byte[] rawJson = Encoding.UTF8.GetBytes(json);
            int paddedJsonLen = (rawJson.Length + 3) & ~3;
            int totalLen = 12 + 8 + paddedJsonLen + 8 + binLen;

            using (var ms = new MemoryStream(totalLen))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(0x46546C67u);
                bw.Write(2u);
                bw.Write((uint)totalLen);

                bw.Write((uint)paddedJsonLen);
                bw.Write(0x4E4F534Au);
                bw.Write(rawJson);
                for (int i = rawJson.Length; i < paddedJsonLen; i++) bw.Write((byte)0x20);

                bw.Write((uint)binLen);
                bw.Write(0x004E4942u);
                for (int i = 0; i < corners.Length; i++)
                {
                    bw.Write(corners[i].x);
                    bw.Write(corners[i].y);
                    bw.Write(corners[i].z);
                }
                for (int i = 0; i < idx.Length; i++) bw.Write(idx[i]);

                return ms.ToArray();
            }
        }

        [Test]
        public void GlbMeshReader_CubeVolumeWithAndWithoutFlip_MirrorsX_RejectsMalformed()
        {
            // Asymmetric vertex shift shouldn't affect test; use asymmetric offset cube to verify mirror!
            byte[] glb = BuildCubeGlbBytes(0.001f); // 2 mm cube -> 8 mm3
            Mesh noFlip = GlbMeshReader.Read(glb, "CubeNoFlip", Vector3.one);
            Mesh xFlip = GlbMeshReader.Read(glb, "CubeXFlip", new Vector3(-1f, 1f, 1f));
            cleanup.Add(noFlip);
            cleanup.Add(xFlip);

            Assert.AreEqual(8.0, GlbMeshReader.VolumeMm3(noFlip), 1e-3);
            Assert.AreEqual(8.0, GlbMeshReader.VolumeMm3(xFlip), 1e-3);

            Vector3[] v0 = noFlip.vertices;
            Vector3[] v1 = xFlip.vertices;
            Assert.AreEqual(v0.Length, v1.Length);
            for (int i = 0; i < v0.Length; i++)
            {
                Assert.AreEqual(-v0[i].x, v1[i].x, 1e-6f);
                Assert.AreEqual(v0[i].y, v1[i].y, 1e-6f);
                Assert.AreEqual(v0[i].z, v1[i].z, 1e-6f);
            }

            Assert.Throws<FormatException>(() => GlbMeshReader.Read(new byte[] { 1, 2, 3, 4 }, "Bad", Vector3.one));
            byte[] badMagic = (byte[])glb.Clone();
            badMagic[0] = 0;
            Assert.Throws<FormatException>(() => GlbMeshReader.Read(badMagic, "BadMagic", Vector3.one));
        }

        [Test]
        public void CenterlineFile_AppliesSingleXFlipAndRejectsInvalidSchemas()
        {
            const string validJson = @"{
                ""schema_version"": ""1.0"",
                ""patient_id"": ""P1"",
                ""study_id"": ""S1"",
                ""is_synthetic"": true,
                ""coordinate_system"": { ""unity_from_glb"": [-1, 1, 1] },
                ""sides"": {
                    ""right"": {
                        ""kidney_id"": ""kidney_right"",
                        ""ureter"": {
                            ""id"": ""u_r"",
                            ""points_m"": [[-0.02, 0.0, 0.0], [-0.02, 0.05, 0.0]],
                            ""radii_m"": [0.003, 0.003]
                        },
                        ""calyces"": []
                    }
                }
            }";

            CenterlineFile cf = CenterlineFile.Parse(validJson);
            Vector3[] pts = cf.sides["right"].ureter.points;
            Assert.AreEqual(+0.02f, pts[0].x, 1e-6f, "X flip must invert -0.02 -> +0.02 once.");
            Assert.AreEqual(+0.05f, pts[1].y, 1e-6f);

            string badSchema = validJson.Replace("\"1.0\"", "\"9.9\"");
            Assert.Throws<FormatException>(() => CenterlineFile.Parse(badSchema));

            string badRadii = validJson.Replace("[0.003, 0.003]", "[0.003]");
            Assert.Throws<FormatException>(() => CenterlineFile.Parse(badRadii));
        }

        [Test]
        public void Member2PackageSmokeTest_HubSignsCalyxAttachmentsAndStoneVolumes()
        {
            string pkgDir = Path.Combine(Application.dataPath, "PatientModels", "TEST");
            string clPath = Path.Combine(pkgDir, "centerlines.json");
            if (!Directory.Exists(pkgDir) || !File.Exists(clPath))
            {
                Assert.Ignore("Assets/PatientModels/TEST not present; skipping Member 2 package smoke test.");
            }

            CenterlineFile cf = CenterlineFile.Parse(File.ReadAllText(clPath));
            Assert.IsTrue(cf.sides.ContainsKey("right"), "TEST package missing right side.");
            Assert.IsTrue(cf.sides.ContainsKey("left"), "TEST package missing left side.");

            SideData right = cf.sides["right"];
            Vector3 rightHub = right.ureter.points[right.ureter.points.Length - 1];
            Assert.Greater(rightHub.x, 0f, "Right hub X in Unity patient frame must be > 0.");
            foreach (PathData calyx in right.calyces)
            {
                Assert.LessOrEqual(Vector3.Distance(calyx.points[0], rightHub), 1e-4f, $"Right calyx '{calyx.id}' must start at hub.");
            }

            SideData left = cf.sides["left"];
            Vector3 leftHub = left.ureter.points[left.ureter.points.Length - 1];
            Assert.Less(leftHub.x, 0f, "Left hub X in Unity patient frame must be < 0.");
            foreach (PathData calyx in left.calyces)
            {
                Assert.LessOrEqual(Vector3.Distance(calyx.points[0], leftHub), 1e-4f, $"Left calyx '{calyx.id}' must start at hub.");
            }

            string[] stoneFiles = Directory.GetFiles(pkgDir, "stone_*.glb");
            Assert.Greater(stoneFiles.Length, 0, "Expected stone_*.glb meshes in Assets/PatientModels/TEST.");
            foreach (string sf in stoneFiles)
            {
                Mesh sm = GlbMeshReader.Read(File.ReadAllBytes(sf), Path.GetFileNameWithoutExtension(sf), cf.unityFlip);
                cleanup.Add(sm);
                Assert.Greater(GlbMeshReader.VolumeMm3(sm), 0.1, $"Stone mesh '{sf}' must have positive volume.");
            }
        }

        [Test]
        public void LumenFieldAndBuilder_TubeTrimmingAndContains()
        {
            var field = new LumenField
            {
                hub = new Vector3(0f, 0f, 0.04f),
                hubRadius = 0.008f
            };
            field.tubePts.Add(new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 0.04f) });
            field.tubeRad.Add(new[] { 0.004f, 0.004f });

            Assert.IsTrue(field.Contains(new Vector3(0f, 0f, 0.02f), 0f));
            Assert.IsTrue(field.Contains(new Vector3(0f, 0f, 0.04f), 0f));
            Assert.IsFalse(field.Contains(new Vector3(0.02f, 0f, 0.02f), 0f));

            // Tube alone keeps all triangles
            var soloField = new LumenField { hub = new Vector3(0f, 0f, 10f), hubRadius = 0f };
            soloField.tubePts.Add(new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 0.04f) });
            soloField.tubeRad.Add(new[] { 0.004f, 0.004f });
            Mesh soloTube = LumenBuilder.BuildTube(soloField, 0, false, "SoloTube", 12);
            cleanup.Add(soloTube);
            Assert.AreEqual(2 * 12 * 3, soloTube.triangles.Length);

            // Adding a second overlapping tube inside removes triangles that lie inside it
            soloField.tubePts.Add(new[] { new Vector3(0f, 0f, 0.015f), new Vector3(0f, 0.02f, 0.015f) });
            soloField.tubeRad.Add(new[] { 0.006f, 0.006f });
            Mesh trimmedTube = LumenBuilder.BuildTube(soloField, 0, false, "TrimmedTube", 12);
            cleanup.Add(trimmedTube);
            Assert.Less(trimmedTube.triangles.Length, soloTube.triangles.Length);
        }
    }
}
