using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using SurgiTwin.Simulation.Anatomy;
using SurgiTwin.Simulation.Fragmentation;
using UnityEngine;
using UnityEngine.TestTools;

namespace SurgiTwin.Tests.PlayMode
{
    public class LumenContainmentPlayTests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            for (int i = spawned.Count - 1; i >= 0; i--)
            {
                if (spawned[i] != null) Object.DestroyImmediate(spawned[i]);
            }
            spawned.Clear();
            LumenGuard.Current = null;
            if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);
        }

        [UnityTest]
        public IEnumerator LoadedStoneAndSplitFragments_StayInsideLumenEvenWhenPushedOutward()
        {
            string testPkg = Path.Combine(Application.dataPath, "PatientModels", "TEST");
            if (!Directory.Exists(testPkg))
            {
                Assert.Ignore("PatientModels/TEST missing.");
            }

            if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);
            var fmGo = new GameObject("LumenTest_FragMgr");
            spawned.Add(fmGo);
            var fm = fmGo.AddComponent<FragmentManager>();
            fm.showHud = false;

            var loaderGo = new GameObject("LumenTest_Loader");
            loaderGo.SetActive(false);
            spawned.Add(loaderGo);
            var loader = loaderGo.AddComponent<PatientModelLoader>();
            loader.packageFolder = "PatientModels/TEST";
            loader.side = KidneySide.Right;
            loader.disableTestAnatomy = false;
            loader.assignToScope = false;
            loader.showBanner = false;
            loader.loadOnAwake = false;
            loaderGo.SetActive(true);

            loader.Load();
            yield return null;

            Assert.IsNotNull(loader.Lumen);
            Assert.GreaterOrEqual(fm.Bodies.Count, 1);

            StoneBody stone = fm.Bodies[0];
            // Break the stone by sending enough pulses at the stone centre
            FragmentationSettings s = FragmentManager.Instance.settings;
            float energyNeed = s.SplitThresholdJ(stone.VolumeMm3, s.Hardness(stone.meanHu)) * 2f;
            int pulses = Mathf.Max(20, Mathf.CeilToInt(energyNeed / 0.5f));
            stone.ReceivePulses(pulses, 0.5f, stone.transform.position);

            float waitEnd = Time.realtimeSinceStartup + 2f;
            while (fm.Bodies.Count < 2 && Time.realtimeSinceStartup < waitEnd)
            {
                yield return null;
            }
            Assert.GreaterOrEqual(fm.Bodies.Count, 2, "Stone should split into >= 2 fragments.");

            // Try to fling every fragment radially outward past the lumen wall
            for (int i = 0; i < fm.Bodies.Count; i++)
            {
                StoneBody b = fm.Bodies[i];
                if (b == null) continue;
                Rigidbody rb = b.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    rb.linearVelocity = new Vector3(0.4f, 0.25f, 0.25f);
                }
            }

            for (int f = 0; f < 30; f++)
            {
                yield return new WaitForFixedUpdate();
            }

            for (int i = 0; i < fm.Bodies.Count; i++)
            {
                StoneBody b = fm.Bodies[i];
                if (b == null || b.IsRetrieved || !b.isFragment) continue;
                float r = Mathf.Clamp(b.MaxExtentM * 0.45f, 0.0002f, 0.005f);
                Vector3 localPos = loader.transform.InverseTransformPoint(b.transform.position);
                float clearance = loader.Lumen.SignedClearance(localPos);
                Assert.GreaterOrEqual(clearance + 0.0004f, r,
                    $"Fragment '{b.name}' poked outside lumen wall: clearance={clearance * 1000f:F2}mm < r={r * 1000f:F2}mm");
            }
        }
    }
}
