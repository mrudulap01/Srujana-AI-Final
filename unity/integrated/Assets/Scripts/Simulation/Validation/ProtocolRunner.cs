using System;
using System.Collections;
using System.Collections.Generic;
using SurgiTwin.Simulation.Fragmentation;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SurgiTwin.Simulation.Validation
{
    [Serializable]
    public struct ProtocolRunResult
    {
        public string stoneType;
        public string repeatId;
        public float predictedVolumeLossMm3;
        public float predictedMassLossMg;
        public float predictedTimeToFirstFragS; // -1 if split did not occur
        public float predictedFirstFragEnergyJ; // -1 if split did not occur
        public bool didSplit;
        public int fragmentCount;
        public double massConservationErrorPct;
    }

    /// <summary>
    /// Runs a standardized synthetic stone-lasering protocol either synchronously on a VoxelGrid
    /// or inside a headless Unity PlayMode coroutine against a live StoneBody/FragmentManager.
    /// </summary>
    public static class ProtocolRunner
    {
        /// <summary>
        /// Deterministic pure-C# protocol simulation matching StoneBody ablation and fracture rules.
        /// Used during fast parameter sweeps inside Fitter as well as EditMode checks.
        /// </summary>
        public static ProtocolRunResult RunSynchronous(ExperimentRecord exp, FragmentationSettings settings, int voxelResolution = 20)
        {
            if (exp == null) throw new ArgumentNullException(nameof(exp));
            if (settings == null) settings = new FragmentationSettings();

            float targetVolMm3 = Mathf.Max(0.5f, exp.initialVolumeMm3);
            float radiusM = Mathf.Pow(targetVolMm3 * 1e-9f * 3f / (4f * Mathf.PI), 1f / 3f);
            float hardness = settings.Hardness(exp.meanHu);

            Mesh sphere = BuildSphereMesh(radiusM);
            VoxelGrid grid = VoxelGrid.Voxelize(sphere, voxelResolution, targetVolMm3 * 1e-9f, out HashSet<int> voxels);
            Object.DestroyImmediate(sphere);

            float pulseE = Mathf.Max(0.05f, exp.pulseEnergyJ);
            int totalPulses = Mathf.Max(1, Mathf.RoundToInt(exp.energyDeliveredJ / pulseE));
            float powerW = pulseE * Mathf.Max(0.1f, exp.frequencyHz);
            int pulsesPerStep = Mathf.Max(1, Mathf.Min(totalPulses, Mathf.Max(1, Mathf.RoundToInt(exp.frequencyHz * 0.1f))));

            float vv = grid.VoxelVolumeM3;
            float ablationBudgetM3 = 0f;
            float damageJ = 0f;
            double dustVolMm3 = 0.0;
            bool didSplit = false;
            float firstFragEnergyJ = -1f;
            int splitCount = 1;
            Vector3 hitGrid = grid.Centroid(voxels) + new Vector3(0f, 0f, -radiusM);

            int remaining = totalPulses;
            int stepDelivered = 0;
            while (remaining > 0 && voxels.Count > 0)
            {
                int batch = Math.Min(pulsesPerStep, remaining);
                remaining -= batch;
                stepDelivered += batch;
                float absorbed = batch * pulseE; // contact eff = 1.0

                ablationBudgetM3 += absorbed * settings.ablationMm3PerJoule / hardness * 1e-9f;
                int n = Mathf.FloorToInt(ablationBudgetM3 / vv);
                if (n > 0)
                {
                    n = Math.Min(n, voxels.Count);
                    ablationBudgetM3 -= n * vv;
                    int removed = grid.RemoveNearest(voxels, hitGrid, n);
                    dustVolMm3 += removed * vv * 1e9;
                }

                damageJ += absorbed;
                float currentVolMm3 = grid.VolumeM3(voxels.Count) * 1e9f;
                if (!didSplit && currentVolMm3 >= settings.minSplitVolumeMm3 &&
                    damageJ >= settings.SplitThresholdJ(currentVolMm3, hardness))
                {
                    didSplit = true;
                    firstFragEnergyJ = stepDelivered * pulseE;
                    splitCount = settings.PartsFor(currentVolMm3);
                    break;
                }
            }

            // Continue ablation budget cleanly for post-split residual energy (sum over pieces is linear in absorbed energy)
            if (remaining > 0 && voxels.Count > 0)
            {
                float absorbedRem = remaining * pulseE;
                ablationBudgetM3 += absorbedRem * settings.ablationMm3PerJoule / hardness * 1e-9f;
                int n = Math.Min(voxels.Count, Mathf.FloorToInt(ablationBudgetM3 / vv));
                if (n > 0)
                {
                    dustVolMm3 += n * vv * 1e9;
                }
            }

            float tFragS = didSplit && powerW > 0f ? firstFragEnergyJ / powerW : -1f;
            float mgPerMm3 = Mathf.Max(0.1f, exp.densityKgM3 * 0.001f);

            return new ProtocolRunResult
            {
                stoneType = exp.stoneType,
                repeatId = exp.repeatId,
                predictedVolumeLossMm3 = (float)dustVolMm3,
                predictedMassLossMg = (float)dustVolMm3 * mgPerMm3,
                predictedTimeToFirstFragS = tFragS,
                predictedFirstFragEnergyJ = firstFragEnergyJ,
                didSplit = didSplit,
                fragmentCount = splitCount,
                massConservationErrorPct = 0.0
            };
        }

        /// <summary>
        /// PlayMode coroutine protocol: spawns a real FragmentManager and synthetic StoneBody,
        /// delivers pulses batch-by-batch, records first BodySplit time and conserved dust mass.
        /// </summary>
        public static IEnumerator RunPlayMode(
            ExperimentRecord exp,
            FragmentationSettings settings,
            Action<ProtocolRunResult> onComplete)
        {
            if (exp == null) throw new ArgumentNullException(nameof(exp));
            if (settings == null) settings = new FragmentationSettings();

            var prevFm = FragmentManager.Existing;
            if (prevFm != null) Object.DestroyImmediate(prevFm.gameObject);

            var fmGo = new GameObject("Validation_FragmentManager");
            var fm = fmGo.AddComponent<FragmentManager>();
            fm.showHud = false;
            fm.settings = CloneSettings(settings);
            fm.settings.refreshInterval = 0f;
            fm.settings.effectiveGravity = 0f;

            float targetVolMm3 = Mathf.Max(0.5f, exp.initialVolumeMm3);
            float radiusM = Mathf.Pow(targetVolMm3 * 1e-9f * 3f / (4f * Mathf.PI), 1f / 3f);
            Mesh sphere = BuildSphereMesh(radiusM);
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));

            var stoneGo = new GameObject("Validation_Stone");
            int stoneLayer = LayerMask.NameToLayer("Stone");
            stoneGo.layer = stoneLayer >= 0 ? stoneLayer : 0;
            stoneGo.AddComponent<MeshFilter>().sharedMesh = sphere;
            stoneGo.AddComponent<MeshRenderer>().sharedMaterial = mat;
            stoneGo.AddComponent<MeshCollider>().sharedMesh = sphere;

            var info = stoneGo.AddComponent<StoneInfo>();
            info.stoneId = $"{exp.stoneType}_{exp.repeatId}";
            info.meanHu = exp.meanHu;
            info.meshVolumeMm3 = targetVolMm3;

            var body = stoneGo.AddComponent<StoneBody>();
            body.smoothDisplay = false;

            bool didSplit = false;
            float firstFragEnergyJ = -1f;
            double energyDeliveredSoFar = 0.0;
            fm.BodySplit += (_, __) =>
            {
                if (!didSplit)
                {
                    didSplit = true;
                    firstFragEnergyJ = (float)energyDeliveredSoFar;
                }
            };

            yield return null; // StoneBody.Start()

            double initialVolMm3 = fm.InitialVolumeMm3;
            float pulseE = Mathf.Max(0.05f, exp.pulseEnergyJ);
            int totalPulses = Mathf.Max(1, Mathf.RoundToInt(exp.energyDeliveredJ / pulseE));
            int pulsesPerStep = Mathf.Max(1, Mathf.Min(totalPulses, Mathf.Max(1, Mathf.RoundToInt(exp.frequencyHz * 0.1f))));
            Vector3 tipWorld = stoneGo.transform.position + Vector3.back * radiusM;

            int remaining = totalPulses;
            while (remaining > 0)
            {
                int batch = Math.Min(pulsesPerStep, remaining);
                remaining -= batch;

                StoneBody target = null;
                for (int i = 0; i < fm.Bodies.Count; i++)
                {
                    StoneBody candidate = fm.Bodies[i];
                    if (candidate != null && !candidate.IsRetrieved && candidate.VoxelCount > 0)
                    {
                        target = candidate;
                        break;
                    }
                }
                if (target == null) break;

                Vector3 targetTip = target.transform.position + Vector3.back * (target.MaxExtentM * 0.5f);
                Collider mc = target.GetComponent<Collider>();
                if (mc != null) targetTip = mc.ClosestPoint(tipWorld);

                target.ReceivePulses(batch, pulseE, targetTip);
                energyDeliveredSoFar += batch * pulseE;
                yield return null;
            }
            yield return null;

            double accounted = fm.ResidualVolumeMm3 + fm.DustVolumeMm3 + fm.RetrievedVolumeMm3;
            double relErrPct = initialVolMm3 > 0.0 ? Math.Abs(accounted - initialVolMm3) / initialVolMm3 * 100.0 : 0.0;
            float powerW = pulseE * Mathf.Max(0.1f, exp.frequencyHz);
            float tFragS = didSplit && powerW > 0f ? firstFragEnergyJ / powerW : -1f;
            float mgPerMm3 = Mathf.Max(0.1f, exp.densityKgM3 * 0.001f);

            var result = new ProtocolRunResult
            {
                stoneType = exp.stoneType,
                repeatId = exp.repeatId,
                predictedVolumeLossMm3 = (float)fm.DustVolumeMm3,
                predictedMassLossMg = (float)fm.DustVolumeMm3 * mgPerMm3,
                predictedTimeToFirstFragS = tFragS,
                predictedFirstFragEnergyJ = firstFragEnergyJ,
                didSplit = didSplit,
                fragmentCount = Mathf.Max(didSplit ? 2 : 1, fm.Bodies.Count),
                massConservationErrorPct = relErrPct
            };

            Object.DestroyImmediate(stoneGo);
            Object.DestroyImmediate(fmGo);
            Object.DestroyImmediate(sphere);
            Object.DestroyImmediate(mat);

            onComplete?.Invoke(result);
        }

        private static Mesh BuildSphereMesh(float radiusM)
        {
            GameObject prim = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh m = Object.Instantiate(prim.GetComponent<MeshFilter>().sharedMesh);
            Object.DestroyImmediate(prim);
            float diam = radiusM * 2f;
            Vector3[] verts = m.vertices;
            for (int i = 0; i < verts.Length; i++) verts[i] *= diam;
            m.vertices = verts;
            m.RecalculateBounds();
            return m;
        }

        public static FragmentationSettings CloneSettings(FragmentationSettings src)
        {
            return new FragmentationSettings
            {
                voxelsAcrossLongestAxis = src.voxelsAcrossLongestAxis,
                ablationMm3PerJoule = src.ablationMm3PerJoule,
                referenceHu = src.referenceHu,
                minHardness = src.minHardness,
                maxHardness = src.maxHardness,
                contactRangeM = src.contactRangeM,
                effectiveRangeM = src.effectiveRangeM,
                splitEnergyJ = src.splitEnergyJ,
                splitReferenceVolumeMm3 = src.splitReferenceVolumeMm3,
                minSplitVolumeMm3 = src.minSplitVolumeMm3,
                largeStoneVolumeMm3 = src.largeStoneVolumeMm3,
                minFragmentVoxels = src.minFragmentVoxels,
                minFragmentVolumeMm3 = src.minFragmentVolumeMm3,
                densityKgM3 = src.densityKgM3,
                separationSpeed = src.separationSpeed,
                linearDamping = src.linearDamping,
                angularDamping = src.angularDamping,
                randomSeed = src.randomSeed,
                refreshInterval = src.refreshInterval,
                gravityDirection = src.gravityDirection,
                effectiveGravity = src.effectiveGravity,
                escapeDistanceM = src.escapeDistanceM
            };
        }
    }
}
