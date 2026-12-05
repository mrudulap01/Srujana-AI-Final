using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SurgiTwin.EditorTools
{
    /// <summary>
    /// EditMode / menu verification of centerlines.json -> Unity (-x, y, z) coordinate mapping,
    /// kidney bbox bounds containment, and lumen radius / scope clearance for model_packages.
    /// </summary>
    public static class PackageScopeAnatomyCheck
    {
        private const float ScopeDiameterMm = 2.8f; // ScopeShaftMesh default radius 0.0014 m * 2

        [MenuItem("SurgiTwin/Verify Centerline Packages")]
        [Test]
        public static void VerifySyntheticAndKitsNavPackages()
        {
            string repoRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", ".."));
            string[] packages = { "m2_synthetic", "kits23_real_nav_v2" };

            foreach (string pkg in packages)
            {
                string pkgDir = Path.Combine(repoRoot, "model_packages", pkg);
                if (!Directory.Exists(pkgDir))
                {
                    Assert.Fail($"Package folder missing: {pkgDir}");
                }

                JObject meta = JObject.Parse(File.ReadAllText(Path.Combine(pkgDir, "metadata.json")));
                JObject cl = JObject.Parse(File.ReadAllText(Path.Combine(pkgDir, "centerlines.json")));

                JArray mcArr = (JArray)meta["coordinate_system"]["model_centroid_m"];
                Vector3 modelCentroid = new Vector3((float)mcArr[0], (float)mcArr[1], (float)mcArr[2]);

                // Map kidney bounds in Unity metres from RAS bbox_min_mm / bbox_max_mm * 0.001:
                // Unity = (x_R, z_S, y_A) * 0.001
                var kidneyBounds = new Dictionary<string, Bounds>(StringComparer.Ordinal);
                foreach (JToken st in (JArray)meta["structures"])
                {
                    if ((string)st["type"] != "kidney") continue;
                    string kid = (string)st["id"];
                    JArray bmin = (JArray)st["measurements"]["bbox_min_mm"];
                    JArray bmax = (JArray)st["measurements"]["bbox_max_mm"];
                    Vector3 minU = new Vector3((float)bmin[0], (float)bmin[2], (float)bmin[1]) * 0.001f;
                    Vector3 maxU = new Vector3((float)bmax[0], (float)bmax[2], (float)bmax[1]) * 0.001f;
                    var b = new Bounds();
                    b.SetMinMax(Vector3.Min(minU, maxU), Vector3.Max(minU, maxU));
                    kidneyBounds[kid] = b;
                }

                JObject sides = (JObject)cl["sides"];
                Vector3 rightHub = GetHubUnity((JObject)sides["right"]);
                Vector3 leftHub = GetHubUnity((JObject)sides["left"]);

                // (a) Centered sign flip check: right hub +X, left hub -X relative to model_centroid_m (and raw for centered m2_synthetic)
                Assert.Greater(rightHub.x, leftHub.x, $"{pkg}: right hub x must exceed left hub x");
                Assert.Greater(rightHub.x - modelCentroid.x, 0f, $"{pkg}: centered right hub must be +X");
                Assert.Less(leftHub.x - modelCentroid.x, 0f, $"{pkg}: centered left hub must be -X");
                if (Mathf.Abs(modelCentroid.x) < 0.02f)
                {
                    Assert.Greater(rightHub.x, 0f, $"{pkg}: raw centered right hub must have x > 0");
                    Assert.Less(leftHub.x, 0f, $"{pkg}: raw centered left hub must have x < 0");
                }

                foreach (string side in new[] { "right", "left" })
                {
                    JObject sObj = (JObject)sides[side];
                    string kid = (string)sObj["kidney_id"];
                    Bounds expBounds = kidneyBounds[kid];
                    expBounds.Expand(new Vector3(0.022f, 0.022f, 0.022f)); // +10 mm on each side + 1 mm tol

                    float minRadiusM = float.MaxValue;
                    foreach (float r in (JArray)sObj["ureter"]["radii_m"])
                    {
                        if (r < minRadiusM) minRadiusM = r;
                    }

                    // Ureter proximal hub lies inside expanded kidney bounds
                    Assert.IsTrue(expBounds.Contains(GetHubUnity(sObj)), $"{pkg}/{side}: pelvis hub outside kidney bbox+10mm");

                    float maxCalyxExcessMm = 0f;
                    foreach (JToken cTok in (JArray)sObj["calyces"])
                    {
                        foreach (float r in (JArray)cTok["radii_m"])
                        {
                            if (r < minRadiusM) minRadiusM = r;
                        }
                        foreach (JArray p in (JArray)cTok["points_m"])
                        {
                            Vector3 pu = new Vector3(-(float)p[0], (float)p[1], (float)p[2]);
                            Vector3 closest = expBounds.ClosestPoint(pu);
                            float distMm = Vector3.Distance(pu, closest) * 1000f;
                            if (distMm > maxCalyxExcessMm) maxCalyxExcessMm = distMm;
                            Assert.LessOrEqual(distMm, 1.0f, $"{pkg}/{side}: calyx point {distMm:F2} mm outside kidney bbox+10mm");
                        }
                    }

                    float minRadiusMm = minRadiusM * 1000f;
                    float clearanceMm = minRadiusMm - (ScopeDiameterMm * 0.5f);
                    Debug.Log(
                        $"[PackageScopeAnatomyCheck] {pkg}/{side}: hub=({(side == "right" ? rightHub : leftHub).x:F4}m raw, "
                        + $"{((side == "right" ? rightHub : leftHub).x - modelCentroid.x):F4}m centered), "
                        + $"max_calyx_outside_10mm={maxCalyxExcessMm:F4}mm, min_r={minRadiusMm:F2}mm, clearance={clearanceMm:F2}mm");
                }
            }
        }

        private static Vector3 GetHubUnity(JObject sideObj)
        {
            foreach (JObject lm in (JArray)sideObj["landmarks"])
            {
                if ((string)lm["name"] == "pelvis_hub")
                {
                    JArray pt = (JArray)lm["point_m"];
                    return new Vector3(-(float)pt[0], (float)pt[1], (float)pt[2]);
                }
            }
            JArray pts = (JArray)sideObj["ureter"]["points_m"];
            JArray last = (JArray)pts[pts.Count - 1];
            return new Vector3(-(float)last[0], (float)last[1], (float)last[2]);
        }
    }
}
