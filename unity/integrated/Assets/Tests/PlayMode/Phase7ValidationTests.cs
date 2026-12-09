using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Validation;
using UnityEngine;
using UnityEngine.TestTools;

namespace SurgiTwin.Tests.PlayMode
{
    public class Phase7ValidationTests
    {
        private readonly List<string> tempFiles = new List<string>();

        [TearDown]
        public void TearDown()
        {
            if (FragmentManager.Existing != null)
            {
                Object.DestroyImmediate(FragmentManager.Existing.gameObject);
            }
            for (int i = 0; i < tempFiles.Count; i++)
            {
                if (File.Exists(tempFiles[i])) File.Delete(tempFiles[i]);
            }
            tempFiles.Clear();
        }

        [UnityTest]
        public IEnumerator PlayModeValidationPipeline_GeneratesNoisySyntheticData_AndRecoversTrueParametersWithinTenPercent()
        {
            const float plantedAblation = 0.72f;
            const float plantedSplitEnergy = 11.5f;

            var plantedSettings = new FragmentationSettings
            {
                ablationMm3PerJoule = plantedAblation,
                splitEnergyJ = plantedSplitEnergy,
                voxelsAcrossLongestAxis = 18,
                refreshInterval = 0f,
                effectiveGravity = 0f
            };

            float[] huCases = { 500f, 800f, 1000f, 1200f, 950f, 1300f };
            float[] volCases = { 45f, 60f, 50f, 75f, 55f, 65f };
            float[] pulseCases = { 0.6f, 0.8f, 1.0f, 0.8f, 1.0f, 0.7f };
            float[] freqCases = { 10f, 10f, 12f, 8f, 10f, 12f };
            float[] noiseSign = { -0.035f, +0.040f, -0.025f, +0.030f, -0.020f, +0.015f };

            var syntheticRecords = new List<ExperimentRecord>();
            for (int i = 0; i < huCases.Length; i++)
            {
                var exp = new ExperimentRecord
                {
                    stoneType = "PLAY_SYN_" + i,
                    meanHu = huCases[i],
                    densityKgM3 = 2000f,
                    initialVolumeMm3 = volCases[i],
                    initialMassMg = volCases[i] * 2f,
                    laserProfile = "Ho:YAG",
                    pulseEnergyJ = pulseCases[i],
                    frequencyHz = freqCases[i],
                    pulseDurationUs = 300f,
                    energyDeliveredJ = 28f,
                    repeatId = "P" + (i + 1)
                };

                ProtocolRunResult runRes = default;
                yield return ProtocolRunner.RunPlayMode(exp, plantedSettings, r => runRes = r);

                Assert.IsTrue(runRes.didSplit, $"Synthetic PlayMode protocol {i} failed to split within 28 J.");
                Assert.That(runRes.massConservationErrorPct, Is.LessThanOrEqualTo(0.01),
                    $"PlayMode protocol {i} violated 0.01% mass conservation.");

                exp.volumeLossMm3 = runRes.predictedVolumeLossMm3 * (1f + noiseSign[i]);
                exp.massLossMg = exp.volumeLossMm3 * 2f;
                exp.timeToFirstFragmentationS = runRes.predictedTimeToFirstFragS * (1f - noiseSign[i]);
                syntheticRecords.Add(exp);
            }

            // Round-trip through ExperimentCsvLoader + write/verify ValidationReportWriter files
            string tempDir = Path.Combine(Path.GetTempPath(), "surgitwin_p7_val");
            Directory.CreateDirectory(tempDir);
            string inputCsvPath = Path.Combine(tempDir, "synthetic_experiments.csv");
            string reportCsvPath = Path.Combine(tempDir, "validation_fit_report.csv");
            string reportJsonPath = Path.Combine(tempDir, "validation_fit_report.json");
            tempFiles.Add(inputCsvPath);
            tempFiles.Add(reportCsvPath);
            tempFiles.Add(reportJsonPath);

            File.WriteAllText(inputCsvPath, ExperimentCsvLoader.ToCsv(syntheticRecords));
            List<ExperimentRecord> loaded = ExperimentCsvLoader.LoadFromFile(inputCsvPath);
            Assert.AreEqual(syntheticRecords.Count, loaded.Count);

            var uncalibratedInit = new FragmentationSettings
            {
                ablationMm3PerJoule = 0.5f,
                splitEnergyJ = 15f
            };
            FitResult fit = Fitter.Fit(loaded, uncalibratedInit);

            ValidationReportWriter.WriteCsv(fit, reportCsvPath);
            ValidationReportWriter.WriteJson(fit, reportJsonPath);
            Assert.IsTrue(File.Exists(reportCsvPath));
            Assert.IsTrue(File.Exists(reportJsonPath));

            float ablErrPct = Mathf.Abs(fit.fittedAblationMm3PerJoule - plantedAblation) / plantedAblation * 100f;
            float splitErrPct = Mathf.Abs(fit.fittedSplitEnergyJ - plantedSplitEnergy) / plantedSplitEnergy * 100f;

            Debug.Log($"[Phase7PlayFit] status={fit.validationStatus} label=\"{fit.label}\" " +
                      $"abl={fit.fittedAblationMm3PerJoule:F3} (true={plantedAblation:F3}, err={ablErrPct:F2}%) " +
                      $"split={fit.fittedSplitEnergyJ:F3} (true={plantedSplitEnergy:F3}, err={splitErrPct:F2}%) " +
                      $"volRmseMm3={fit.volumeLossRmseMm3:F3} massBiasMg={fit.massLossBiasMg:F3} timeRmseS={fit.timeToFragRmseS:F3}");

            Assert.AreEqual("uncalibrated", fit.validationStatus);
            Assert.AreEqual("simulated, uncalibrated", fit.label);
            Assert.That(ablErrPct, Is.LessThanOrEqualTo(10f), "Fitted ablationMm3PerJoule must be within 10% of synthetic ground truth.");
            Assert.That(splitErrPct, Is.LessThanOrEqualTo(10f), "Fitted splitEnergyJ must be within 10% of synthetic ground truth.");
        }
    }
}
