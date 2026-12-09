using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using SurgiTwin.Simulation.Fragmentation;
using UnityEngine;
using UnityEngine.TestTools;

namespace SurgiTwin.Tests.PlayMode
{
    public class FragmentationPlayModeTests
    {
        private readonly List<GameObject> cleanup = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            if (FragmentManager.Existing != null)
            {
                UnityEngine.Object.DestroyImmediate(FragmentManager.Existing.gameObject);
            }
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = cleanup.Count - 1; i >= 0; i--)
            {
                if (cleanup[i] != null) UnityEngine.Object.DestroyImmediate(cleanup[i]);
            }
            cleanup.Clear();
            if (FragmentManager.Existing != null)
            {
                UnityEngine.Object.DestroyImmediate(FragmentManager.Existing.gameObject);
            }
        }

        private StoneBody SpawnSphereStone(float radiusM, int seed, out float expectedSplitThresholdJ)
        {
            var fmGo = new GameObject("FragTestManager");
            cleanup.Add(fmGo);
            var fm = fmGo.AddComponent<FragmentManager>();
            fm.showHud = false;
            fm.settings = new FragmentationSettings
            {
                randomSeed = seed,
                refreshInterval = 0.02f,
                voxelsAcrossLongestAxis = 22
            };

            GameObject prim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh m = UnityEngine.Object.Instantiate(prim.GetComponent<MeshFilter>().sharedMesh);
            UnityEngine.Object.DestroyImmediate(prim);
            float diam = radiusM * 2f;
            Vector3[] verts = m.vertices;
            for (int i = 0; i < verts.Length; i++) verts[i] *= diam;
            m.vertices = verts;
            m.RecalculateBounds();

            var go = new GameObject("TestLaserStone");
            cleanup.Add(go);
            int stoneLayer = LayerMask.NameToLayer("Stone");
            go.layer = stoneLayer >= 0 ? stoneLayer : 0;
            go.AddComponent<MeshFilter>().sharedMesh = m;
            go.AddComponent<MeshRenderer>().sharedMaterial =
                new Material(Shader.Find("Standard") ?? Shader.Find("Universal Render Pipeline/Lit"));
            go.AddComponent<MeshCollider>().convex = true;

            var info = go.AddComponent<StoneInfo>();
            info.stoneId = "test_stone";
            info.meanHu = 1000f;
            float volMm3 = (4f / 3f) * Mathf.PI * Mathf.Pow(radiusM * 1000f, 3f);
            info.meshVolumeMm3 = volMm3;

            expectedSplitThresholdJ = fm.settings.SplitThresholdJ(volMm3, fm.settings.Hardness(info.meanHu));
            return go.AddComponent<StoneBody>();
        }

        [UnityTest]
        public IEnumerator LaserAblationAndSplit_ConservesVolumeAndRepeatsWithSameSeed()
        {
            // Run 1: deliver enough energy to split, check conservation and record child volumes
            StoneBody stone1 = SpawnSphereStone(0.003f, 777, out float threshold1);
            yield return null; // StoneBody.Start()

            FragmentManager fm1 = FragmentManager.Instance;
            double init1 = fm1.InitialVolumeMm3;
            Assert.Greater(init1, 20.0);

            int pulsesNeeded = Mathf.CeilToInt((threshold1 + 5f) / 0.8f);
            stone1.ReceivePulses(pulsesNeeded, 0.8f, stone1.transform.position + Vector3.back * 0.003f);
            yield return new WaitForSeconds(0.08f);

            double res1 = fm1.ResidualVolumeMm3;
            double dust1 = fm1.DustVolumeMm3;
            double retr1 = fm1.RetrievedVolumeMm3;
            Assert.Greater(fm1.FragmentCount, 1, "Stone should split when delivered energy exceeds SplitThresholdJ.");
            Assert.Greater(dust1, 0.0, "Ablation should produce dust volume.");
            Assert.LessOrEqual(Math.Abs(init1 - (res1 + dust1 + retr1)), 0.01,
                $"Conservation violated: init={init1:F4} vs total={res1 + dust1 + retr1:F4}");

            var vols1 = new List<float>();
            foreach (StoneBody b in fm1.Bodies)
            {
                if (b != null && b.isFragment) vols1.Add(b.VolumeMm3);
            }
            vols1.Sort();

            // Clean up Run 1
            TearDown();
            yield return null;

            // Run 2: identical seed must produce identical fragment volumes
            StoneBody stone2 = SpawnSphereStone(0.003f, 777, out _);
            yield return null;

            FragmentManager fm2 = FragmentManager.Instance;
            stone2.ReceivePulses(pulsesNeeded, 0.8f, stone2.transform.position + Vector3.back * 0.003f);
            yield return new WaitForSeconds(0.08f);

            var vols2 = new List<float>();
            foreach (StoneBody b in fm2.Bodies)
            {
                if (b != null && b.isFragment) vols2.Add(b.VolumeMm3);
            }
            vols2.Sort();

            Assert.AreEqual(vols1.Count, vols2.Count, "Same seed must produce identical fragment count.");
            for (int i = 0; i < vols1.Count; i++)
            {
                Assert.AreEqual(vols1[i], vols2[i], 1e-4f, $"Same seed fragment {i} volume mismatch.");
            }
        }
    }
}
