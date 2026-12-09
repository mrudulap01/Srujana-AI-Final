using System;
using System.Collections.Generic;
using NUnit.Framework;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Validation;
using UnityEngine;

namespace SurgiTwin.Tests.EditMode
{
    public class ValidationUnitTests
    {
        [Test]
        public void ValidationStatus_DefaultsToUncalibrated()
        {
            Assert.AreEqual("uncalibrated", ValidationStatus.ReadStatus());
            Assert.AreEqual("simulated, uncalibrated", ValidationStatus.ReadDisplayLabel());
        }

        [Test]
        public void ExperimentCsvLoader_ParsesMassAndVolume_AndRejectsInvalidCsv()
        {
            const string csv =
                "# Synthetic phantom dataset\n" +
                "stone_type,mean_hu,density_kg_m3,initial_mass_mg,laser_profile,pulse_energy_j,frequency_hz,pulse_duration_us,energy_delivered_j,mass_loss_mg,time_to_first_fragmentation_s,repeat_id\n" +
                "com_synthetic,1300,2000,120.0,Ho:YAG,0.8,10,300,24.0,15.2,2.1,R1\n" +
                "uric_synthetic,450,1500,90.0,Thulium,0.5,15,200,10.0,8.5,NA,R2\n";

            List<ExperimentRecord> parsed = ExperimentCsvLoader.Parse(csv);
            Assert.AreEqual(2, parsed.Count);
            Assert.AreEqual("com_synthetic", parsed[0].stoneType);
            Assert.AreEqual(60.0f, parsed[0].initialVolumeMm3, 0.01f); // 120 mg / 2.0 mg/mm3
            Assert.AreEqual(7.6f, parsed[0].volumeLossMm3, 0.01f);
            Assert.AreEqual(2.1f, parsed[0].timeToFirstFragmentationS, 0.001f);

            Assert.AreEqual("uric_synthetic", parsed[1].stoneType);
            Assert.AreEqual(60.0f, parsed[1].initialVolumeMm3, 0.01f); // 90 mg / 1.5 mg/mm3
            Assert.Less(parsed[1].timeToFirstFragmentationS, 0f);

            const string badCsv = "stone_type,energy_delivered_j\ncom,10\n";
            Assert.Throws<FormatException>(() => ExperimentCsvLoader.Parse(badCsv));
        }

        [Test]
        public void Fitter_SynchronousSelfTest_RecoversParametersWithNoiseWithinTenPercent()
        {
            const float trueAblation = 0.85f;
            const float trueSplit = 9.5f;

            var truthSettings = new FragmentationSettings
            {
                ablationMm3PerJoule = trueAblation,
                splitEnergyJ = trueSplit,
                voxelsAcrossLongestAxis = 20,
                refreshInterval = 0f
            };

            float[] huList = { 550f, 850f, 1000f, 1250f, 700f, 1100f };
            float[] volList = { 45f, 65f, 55f, 80f, 50f, 70f };
            float[] noisePct = { -0.04f, +0.03f, -0.02f, +0.04f, -0.03f, +0.02f };

            var records = new List<ExperimentRecord>();
            for (int i = 0; i < huList.Length; i++)
            {
                var exp = new ExperimentRecord
                {
                    stoneType = "SYN_" + i,
                    meanHu = huList[i],
                    densityKgM3 = 2000f,
                    initialVolumeMm3 = volList[i],
                    initialMassMg = volList[i] * 2f,
                    pulseEnergyJ = 0.8f,
                    frequencyHz = 10f,
                    energyDeliveredJ = 24f,
                    repeatId = "R" + (i + 1)
                };

                ProtocolRunResult sim = ProtocolRunner.RunSynchronous(exp, truthSettings, 20);
                Assert.IsTrue(sim.didSplit, $"Synthetic case {i} should split before 24 J.");
                exp.volumeLossMm3 = sim.predictedVolumeLossMm3 * (1f + noisePct[i]);
                exp.massLossMg = exp.volumeLossMm3 * 2f;
                exp.timeToFirstFragmentationS = sim.predictedTimeToFirstFragS * (1f - noisePct[i]);
                records.Add(exp);
            }

            string csv = ExperimentCsvLoader.ToCsv(records);
            List<ExperimentRecord> reloaded = ExperimentCsvLoader.Parse(csv);

            var initSettings = new FragmentationSettings
            {
                ablationMm3PerJoule = 0.5f,
                splitEnergyJ = 15f
            };
            FitResult fit = Fitter.Fit(reloaded, initSettings);

            float ablErrPct = Mathf.Abs(fit.fittedAblationMm3PerJoule - trueAblation) / trueAblation * 100f;
            float splitErrPct = Mathf.Abs(fit.fittedSplitEnergyJ - trueSplit) / trueSplit * 100f;

            Debug.Log($"[Phase7SyncFit] status={fit.validationStatus} abl={fit.fittedAblationMm3PerJoule:F3} (err={ablErrPct:F2}%) " +
                      $"split={fit.fittedSplitEnergyJ:F3} (err={splitErrPct:F2}%) volRmse={fit.volumeLossRmseMm3:F3} timeRmse={fit.timeToFragRmseS:F3}");

            Assert.AreEqual("uncalibrated", fit.validationStatus);
            Assert.AreEqual("simulated, uncalibrated", fit.label);
            Assert.That(ablErrPct, Is.LessThanOrEqualTo(10f), "Ablation parameter recovery exceeded 10% tolerance.");
            Assert.That(splitErrPct, Is.LessThanOrEqualTo(10f), "Split energy recovery exceeded 10% tolerance.");

            string outCsv = ValidationReportWriter.BuildCsv(fit);
            string outJson = ValidationReportWriter.BuildJson(fit);
            Assert.IsTrue(outCsv.Contains("simulated, uncalibrated"));
            Assert.IsTrue(outCsv.Contains("uncalibrated"));
            Assert.IsTrue(outJson.Contains("simulated, uncalibrated"));
            Assert.IsTrue(outJson.Contains("volumeLossRmseMm3"));
        }
    }
}
