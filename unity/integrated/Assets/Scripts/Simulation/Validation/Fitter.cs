using System;
using System.Collections.Generic;
using SurgiTwin.Simulation.Fragmentation;
using UnityEngine;

namespace SurgiTwin.Simulation.Validation
{
    [Serializable]
    public class FitterOptions
    {
        public float minAblationMm3PerJoule = 0.05f;
        public float maxAblationMm3PerJoule = 5.0f;
        public float minSplitEnergyJ = 1.0f;
        public float maxSplitEnergyJ = 60.0f;
        public int coarseSteps = 24;
        public int refineIterations = 12;
        public int voxelResolution = 16;
    }

    [Serializable]
    public class FitRowResult
    {
        public string stoneType;
        public string repeatId;
        public float observedVolumeLossMm3;
        public float predictedVolumeLossMm3;
        public float observedMassLossMg;
        public float predictedMassLossMg;
        public float observedTimeToFirstFragS;
        public float predictedTimeToFirstFragS;
    }

    [Serializable]
    public class FitResult
    {
        public string validationStatus;
        public string label;
        public float fittedAblationMm3PerJoule;
        public float fittedSplitEnergyJ;
        public double volumeLossRmseMm3;
        public double volumeLossBiasMm3;
        public double massLossRmseMg;
        public double massLossBiasMg;
        public double timeToFragRmseS;
        public double timeToFragBiasS;
        public int rowCount;
        public int fragRowCount;
        public List<FitRowResult> rows = new List<FitRowResult>();
    }

    /// <summary>
    /// Deterministic grid-search + local refinement parameter fitter recovering
    /// FragmentationSettings.ablationMm3PerJoule and splitEnergyJ from ExperimentRecord CSV data.
    /// </summary>
    public static class Fitter
    {
        public static FitResult Fit(
            IList<ExperimentRecord> records,
            FragmentationSettings baseSettings = null,
            FitterOptions options = null)
        {
            if (records == null || records.Count == 0)
                throw new ArgumentException("At least one ExperimentRecord is required.", nameof(records));

            FragmentationSettings settings = ProtocolRunner.CloneSettings(baseSettings ?? new FragmentationSettings());
            options = options ?? new FitterOptions();

            // 1. Fit ablationMm3PerJoule by coarse grid search + golden-style bracketing
            float bestAblation = FitAblation(records, settings, options);
            settings.ablationMm3PerJoule = bestAblation;

            // 2. Fit splitEnergyJ against time_to_first_fragmentation_s where observed
            float bestSplit = FitSplitEnergy(records, settings, options);
            settings.splitEnergyJ = bestSplit;

            // 3. Evaluate final metrics with coupled VoxelGrid protocol
            return Evaluate(records, settings, options.voxelResolution);
        }

        public static FitResult Evaluate(
            IList<ExperimentRecord> records,
            FragmentationSettings settings,
            int voxelResolution = 16)
        {
            var result = new FitResult
            {
                validationStatus = ValidationStatus.ReadStatus(),
                label = ValidationStatus.ReadDisplayLabel(),
                fittedAblationMm3PerJoule = settings.ablationMm3PerJoule,
                fittedSplitEnergyJ = settings.splitEnergyJ,
                rowCount = records.Count
            };

            double sumSqVol = 0.0, sumErrVol = 0.0;
            double sumSqMass = 0.0, sumErrMass = 0.0;
            double sumSqTime = 0.0, sumErrTime = 0.0;
            int fragCount = 0;

            for (int i = 0; i < records.Count; i++)
            {
                ExperimentRecord r = records[i];
                ProtocolRunResult sim = ProtocolRunner.RunSynchronous(r, settings, voxelResolution);

                double errVol = sim.predictedVolumeLossMm3 - r.volumeLossMm3;
                double errMass = sim.predictedMassLossMg - r.massLossMg;
                sumSqVol += errVol * errVol;
                sumErrVol += errVol;
                sumSqMass += errMass * errMass;
                sumErrMass += errMass;

                if (r.timeToFirstFragmentationS >= 0f && sim.predictedTimeToFirstFragS >= 0f)
                {
                    double errT = sim.predictedTimeToFirstFragS - r.timeToFirstFragmentationS;
                    sumSqTime += errT * errT;
                    sumErrTime += errT;
                    fragCount++;
                }

                result.rows.Add(new FitRowResult
                {
                    stoneType = r.stoneType,
                    repeatId = r.repeatId,
                    observedVolumeLossMm3 = r.volumeLossMm3,
                    predictedVolumeLossMm3 = sim.predictedVolumeLossMm3,
                    observedMassLossMg = r.massLossMg,
                    predictedMassLossMg = sim.predictedMassLossMg,
                    observedTimeToFirstFragS = r.timeToFirstFragmentationS,
                    predictedTimeToFirstFragS = sim.predictedTimeToFirstFragS
                });
            }

            int n = Math.Max(1, records.Count);
            result.volumeLossRmseMm3 = Math.Sqrt(sumSqVol / n);
            result.volumeLossBiasMm3 = sumErrVol / n;
            result.massLossRmseMg = Math.Sqrt(sumSqMass / n);
            result.massLossBiasMg = sumErrMass / n;
            result.fragRowCount = fragCount;
            result.timeToFragRmseS = fragCount > 0 ? Math.Sqrt(sumSqTime / fragCount) : 0.0;
            result.timeToFragBiasS = fragCount > 0 ? sumErrTime / fragCount : 0.0;

            return result;
        }

        private static float FitAblation(IList<ExperimentRecord> records, FragmentationSettings baseSettings, FitterOptions opt)
        {
            // Closed-form weighted least-squares starting estimate: volLoss ~ E / H * ablation
            double num = 0.0, den = 0.0;
            for (int i = 0; i < records.Count; i++)
            {
                ExperimentRecord r = records[i];
                float h = Mathf.Max(0.01f, baseSettings.Hardness(r.meanHu));
                double x = r.energyDeliveredJ / h;
                num += x * r.volumeLossMm3;
                den += x * x;
            }
            float analyticEst = den > 1e-9 ? (float)(num / den) : baseSettings.ablationMm3PerJoule;
            float lo = Mathf.Min(opt.minAblationMm3PerJoule, Mathf.Max(0.01f, analyticEst * 0.5f));
            float hi = Mathf.Max(opt.maxAblationMm3PerJoule, analyticEst * 1.5f);

            float bestVal = Mathf.Clamp(analyticEst, lo, hi);
            double bestLoss = AblationObjective(records, baseSettings, bestVal, opt.voxelResolution);

            int steps = Math.Max(6, opt.coarseSteps);
            for (int s = 0; s <= steps; s++)
            {
                float cand = Mathf.Lerp(lo, hi, (float)s / steps);
                double loss = AblationObjective(records, baseSettings, cand, opt.voxelResolution);
                if (loss < bestLoss) { bestLoss = loss; bestVal = cand; }
            }

            float halfWidth = (hi - lo) / steps * 1.5f;
            for (int it = 0; it < opt.refineIterations; it++)
            {
                float left = Mathf.Max(lo, bestVal - halfWidth);
                float right = Mathf.Min(hi, bestVal + halfWidth);
                for (int k = 0; k <= 4; k++)
                {
                    float cand = Mathf.Lerp(left, right, k / 4f);
                    double loss = AblationObjective(records, baseSettings, cand, opt.voxelResolution);
                    if (loss < bestLoss) { bestLoss = loss; bestVal = cand; }
                }
                halfWidth *= 0.45f;
            }

            return bestVal;
        }

        private static double AblationObjective(IList<ExperimentRecord> records, FragmentationSettings baseSettings, float ablation, int res)
        {
            FragmentationSettings probe = ProtocolRunner.CloneSettings(baseSettings);
            probe.ablationMm3PerJoule = ablation;
            double sse = 0.0;
            for (int i = 0; i < records.Count; i++)
            {
                ProtocolRunResult sim = ProtocolRunner.RunSynchronous(records[i], probe, res);
                double d = sim.predictedVolumeLossMm3 - records[i].volumeLossMm3;
                sse += d * d;
            }
            return sse;
        }

        private static float FitSplitEnergy(IList<ExperimentRecord> records, FragmentationSettings baseSettings, FitterOptions opt)
        {
            var estimates = new List<float>();
            for (int i = 0; i < records.Count; i++)
            {
                ExperimentRecord r = records[i];
                if (r.timeToFirstFragmentationS <= 0f) continue;
                float powerW = Mathf.Max(0.1f, r.pulseEnergyJ * Mathf.Max(0.1f, r.frequencyHz));
                float eSplit = powerW * r.timeToFirstFragmentationS;
                float h = Mathf.Max(0.01f, baseSettings.Hardness(r.meanHu));
                float vFactor = Mathf.Pow(Mathf.Max(0.1f, r.initialVolumeMm3) / Mathf.Max(0.1f, baseSettings.splitReferenceVolumeMm3), 1f / 3f);
                estimates.Add(eSplit / Mathf.Max(0.01f, h * vFactor));
            }

            if (estimates.Count == 0) return baseSettings.splitEnergyJ;

            double sumEst = 0.0;
            for (int i = 0; i < estimates.Count; i++) sumEst += estimates[i];
            float analyticEst = (float)(sumEst / estimates.Count);

            float lo = Mathf.Min(opt.minSplitEnergyJ, Mathf.Max(0.1f, analyticEst * 0.4f));
            float hi = Mathf.Max(opt.maxSplitEnergyJ, analyticEst * 1.8f);

            float bestVal = Mathf.Clamp(analyticEst, lo, hi);
            double bestLoss = SplitObjective(records, baseSettings, bestVal, opt.voxelResolution);

            int steps = Math.Max(6, opt.coarseSteps);
            for (int s = 0; s <= steps; s++)
            {
                float cand = Mathf.Lerp(lo, hi, (float)s / steps);
                double loss = SplitObjective(records, baseSettings, cand, opt.voxelResolution);
                if (loss < bestLoss) { bestLoss = loss; bestVal = cand; }
            }

            float halfWidth = (hi - lo) / steps * 1.5f;
            for (int it = 0; it < opt.refineIterations; it++)
            {
                float left = Mathf.Max(lo, bestVal - halfWidth);
                float right = Mathf.Min(hi, bestVal + halfWidth);
                for (int k = 0; k <= 4; k++)
                {
                    float cand = Mathf.Lerp(left, right, k / 4f);
                    double loss = SplitObjective(records, baseSettings, cand, opt.voxelResolution);
                    if (loss < bestLoss) { bestLoss = loss; bestVal = cand; }
                }
                halfWidth *= 0.45f;
            }

            return bestVal;
        }

        private static double SplitObjective(IList<ExperimentRecord> records, FragmentationSettings baseSettings, float splitEnergyJ, int res)
        {
            FragmentationSettings probe = ProtocolRunner.CloneSettings(baseSettings);
            probe.splitEnergyJ = splitEnergyJ;
            double sse = 0.0;
            for (int i = 0; i < records.Count; i++)
            {
                ExperimentRecord r = records[i];
                if (r.timeToFirstFragmentationS <= 0f) continue;
                ProtocolRunResult sim = ProtocolRunner.RunSynchronous(r, probe, res);
                if (sim.didSplit && sim.predictedTimeToFirstFragS >= 0f)
                {
                    double d = sim.predictedTimeToFirstFragS - r.timeToFirstFragmentationS;
                    sse += d * d;
                }
                else
                {
                    float powerW = Mathf.Max(0.1f, r.pulseEnergyJ * Mathf.Max(0.1f, r.frequencyHz));
                    double minErr = (r.energyDeliveredJ / powerW - r.timeToFirstFragmentationS) + 5.0;
                    sse += minErr * minErr;
                }
            }
            return sse;
        }
    }
}
