using System.Collections.Generic;
using NUnit.Framework;
using SurgiTwin.Simulation.Events;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Laser;
using UnityEngine;

namespace SurgiTwin.Tests.EditMode
{
    public class SimulationMathAndSettingsTests
    {
        private readonly List<UnityEngine.Object> cleanup = new List<UnityEngine.Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = cleanup.Count - 1; i >= 0; i--)
            {
                if (cleanup[i] != null) Object.DestroyImmediate(cleanup[i]);
            }
            cleanup.Clear();
        }

        [Test]
        public void LaserMath_6JLimitsFrequencyTo20HzWith120W()
        {
            LaserProfile ho = LaserProfile.CreateHolmium();
            cleanup.Add(ho);
            Assert.AreEqual(20f, LaserMath.MaxFrequencyHz(ho, 6f), 1e-4f);
        }

        [Test]
        public void LaserMath_NearestFibreSnaps300To273()
        {
            LaserProfile ho = LaserProfile.CreateHolmium();
            cleanup.Add(ho);
            Assert.AreEqual(273f, LaserMath.NearestFibre(ho, 300f), 1e-4f);
        }

        [Test]
        public void LaserProfile_DefaultsAreWithinAllowedLimits()
        {
            LaserProfile[] profiles = { LaserProfile.CreateHolmium(), LaserProfile.CreateThulium() };
            foreach (LaserProfile p in profiles)
            {
                cleanup.Add(p);
                Assert.GreaterOrEqual(p.defaultEnergyJ, p.minEnergyJ);
                Assert.LessOrEqual(p.defaultEnergyJ, p.maxEnergyJ);
                Assert.GreaterOrEqual(p.defaultFrequencyHz, p.minFrequencyHz);
                Assert.LessOrEqual(p.defaultFrequencyHz, p.maxFrequencyHz);
                Assert.LessOrEqual(p.defaultEnergyJ * p.defaultFrequencyHz, p.maxAveragePowerW + 1e-3f);
                Assert.GreaterOrEqual(p.defaultPulseDurationUs, p.minPulseDurationUs);
                Assert.LessOrEqual(p.defaultPulseDurationUs, p.maxPulseDurationUs);
                Assert.GreaterOrEqual(p.defaultFibreIndex, 0);
                Assert.Less(p.defaultFibreIndex, p.fibreDiametersUm.Length);
            }
        }

        [Test]
        public void LaserMachine_SettersClampToProfileBounds()
        {
            var go = new GameObject("LaserClampTest");
            cleanup.Add(go);
            LaserProfile ho = LaserProfile.CreateHolmium();
            cleanup.Add(ho);

            var lm = go.AddComponent<LaserMachine>();
            lm.profiles = new List<LaserProfile> { ho };
            lm.SelectProfile(0);

            lm.SetEnergy(999f);
            Assert.AreEqual(ho.maxEnergyJ, lm.settings.energyJ, 1e-4f);
            lm.SetEnergy(-10f);
            Assert.AreEqual(ho.minEnergyJ, lm.settings.energyJ, 1e-4f);

            lm.SetEnergy(6f);
            lm.SetFrequency(999f);
            Assert.AreEqual(20f, lm.settings.frequencyHz, 1e-4f);
            lm.SetFrequency(-5f);
            Assert.AreEqual(ho.minFrequencyHz, lm.settings.frequencyHz, 1e-4f);

            lm.SetPulseDurationUs(9999f);
            Assert.AreEqual(ho.maxPulseDurationUs, lm.settings.pulseDurationUs, 1e-4f);
            lm.SetPulseDurationUs(1f);
            Assert.AreEqual(ho.minPulseDurationUs, lm.settings.pulseDurationUs, 1e-4f);

            lm.SetFibreDiameterUm(300f);
            Assert.AreEqual(273f, lm.settings.fibreDiameterUm, 1e-4f);
        }

        [Test]
        public void MovementTracker_SmoothMoveReversalJitterAndStill()
        {
            var tracker = new MovementTracker(jitterThresholdM: 0.0005f);

            // Standing still = 0
            for (int i = 0; i < 10; i++) tracker.Record(Vector3.zero);
            Assert.AreEqual(0, tracker.SegmentCount, "Standing still must yield 0 segments.");

            // Sub-0.5 mm jitter around origin = 0
            for (int i = 0; i < 10; i++)
            {
                float j = (i % 2 == 0 ? 1f : -1f) * 0.0002f;
                tracker.Record(new Vector3(j, 0f, 0f));
            }
            Assert.AreEqual(0, tracker.SegmentCount, "Jitter below 0.5 mm must yield 0 segments.");

            // One smooth move = 1
            tracker.Reset();
            for (int i = 0; i <= 10; i++)
            {
                tracker.Record(new Vector3(0f, 0f, i * 0.002f));
            }
            Assert.AreEqual(1, tracker.SegmentCount, "One smooth forward move must yield 1 segment.");

            // Reversal = 2
            for (int i = 9; i >= 0; i--)
            {
                tracker.Record(new Vector3(0f, 0f, i * 0.002f));
            }
            Assert.AreEqual(2, tracker.SegmentCount, "Forward then reverse move must yield 2 segments.");
        }

        [Test]
        public void FragmentationSettings_HardnessEfficiencyThresholdAndParts()
        {
            var s = new FragmentationSettings();

            Assert.AreEqual(1f, s.Hardness(0f), 1e-5f);
            Assert.AreEqual(s.minHardness, s.Hardness(100f), 1e-5f);
            Assert.AreEqual(1f, s.Hardness(s.referenceHu), 1e-5f);
            Assert.AreEqual(s.maxHardness, s.Hardness(5000f), 1e-5f);

            Assert.AreEqual(1f, s.Efficiency(0f), 1e-5f);
            Assert.AreEqual(1f, s.Efficiency(s.contactRangeM), 1e-5f);
            float mid = 0.5f * (s.contactRangeM + s.effectiveRangeM);
            Assert.AreEqual(0.5f, s.Efficiency(mid), 1e-5f);
            Assert.AreEqual(0f, s.Efficiency(s.effectiveRangeM), 1e-5f);
            Assert.AreEqual(0f, s.Efficiency(s.effectiveRangeM + 0.01f), 1e-5f);

            float tBase = s.SplitThresholdJ(10f, 1f);
            float tHard2 = s.SplitThresholdJ(10f, 2f);
            float tVol8 = s.SplitThresholdJ(80f, 1f);
            Assert.AreEqual(2f, tHard2 / tBase, 1e-4f, "SplitThresholdJ must scale linearly with hardness.");
            Assert.AreEqual(2f, tVol8 / tBase, 1e-4f, "SplitThresholdJ must scale with cube-root of volume.");

            Assert.AreEqual(2, s.PartsFor(s.largeStoneVolumeMm3));
            Assert.AreEqual(3, s.PartsFor(s.largeStoneVolumeMm3 + 1f));
        }
    }
}
