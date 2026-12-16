using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using SurgiTwin.Simulation.Core;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Navigation;

namespace SurgiTwin.Simulation.Anatomy
{
    public enum KidneySide { Right, Left }

    /// <summary>
    /// Builds the navigable anatomy from Member 2's package at Play time:
    /// path network (ureter + one path per calyx), lumen walls with colliders, and the stones.
    /// Calyces that hold a stone are lengthened and widened so the whole stone lies inside the lumen.
    /// Keep this object at position 0, rotation 0, scale 1, and keep it EMPTY (it owns its children).
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class PatientModelLoader : MonoBehaviour, ISphereLumenBounds
    {
        [Header("Package")]
        [Tooltip("Folder with centerlines.json + metadata.json. Relative to Assets/, or an absolute path.")]
        public string packageFolder = "PatientModels/TEST";
        public KidneySide side = KidneySide.Right;
        public bool loadOnAwake = true;

        [Header("Build options")]
        public float resampleSpacing = 0.002f;
        [Range(8, 48)] public int tubeSides = 24;
        public bool buildStones = true;
        public bool disableTestAnatomy = true;
        public bool assignToScope = true;
        public bool showBanner = true;

        [Header("Stone enclosure")]
        [Tooltip("Member 2's calyx path ends exactly at the stone centre. This lengthens/widens that calyx so the whole stone fits inside.")]
        public bool encloseStones = true;
        public float enclosureMarginM = 0.001f;

        [Header("Loaded (read only)")]
        public string patientId;
        public bool isSynthetic;
        [TextArea(2, 6)] public string summary;

        public PathNetwork Network { get; private set; }
        public LumenField Lumen { get; private set; }

        struct StoneExtent
        {
            public Vector3 centre;
            public float radius;
        }

        readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();

        void Awake()
        {
            if (loadOnAwake) Load();
        }

        void OnDestroy()
        {
            Clear();
        }

        /// <summary>Is this world point inside the navigable lumen? Fragments use it to stay inside.</summary>
        public bool IsInsideLumen(Vector3 worldPoint)
        {
            if (Lumen == null) return true;
            return Lumen.Contains(transform.InverseTransformPoint(worldPoint), 0.0003f);
        }

        /// <summary>True when a sphere of radiusM around worldPoint fits inside the navigable lumen.</summary>
        public bool IsSphereInsideLumen(Vector3 worldPoint, float radiusM)
        {
            if (Lumen == null) return true;
            return Lumen.ContainsSphere(transform.InverseTransformPoint(worldPoint), radiusM);
        }

        /// <summary>Pulls worldPoint radially inward so a sphere of radiusM remains inside the lumen.</summary>
        public Vector3 ClampInsideLumen(Vector3 worldPoint, float radiusM)
        {
            if (Lumen == null) return worldPoint;
            Vector3 localClamped = Lumen.ClampInsideSphere(transform.InverseTransformPoint(worldPoint), radiusM);
            return transform.TransformPoint(localClamped);
        }

        /// <summary>World unit direction pointing toward the ureter opening along the nearest lumen segment.</summary>
        public Vector3 GetOutflowDirection(Vector3 worldPoint)
        {
            if (Lumen == null) return Vector3.zero;
            Vector3 localDir = Lumen.OutflowDirection(transform.InverseTransformPoint(worldPoint));
            return localDir.sqrMagnitude > 1e-12f ? transform.TransformDirection(localDir).normalized : Vector3.zero;
        }

        [ContextMenu("Load Patient Model (Play mode only)")]
        public void Load()
        {
            if (!Application.isPlaying)
            {
                Debug.LogWarning("PatientModelLoader builds the anatomy at runtime. Press Play.");
                return;
            }
            try { LoadInternal(); }
            catch (Exception e) { Debug.LogError("PatientModelLoader failed: " + e.Message + "\n" + e); }
        }

        public void Clear()
        {
            for (int i = transform.childCount - 1; i >= 0; i--) Destroy(transform.GetChild(i).gameObject);
            for (int i = 0; i < owned.Count; i++) if (owned[i] != null) Destroy(owned[i]);
            owned.Clear();
            Network = null;
            Lumen = null;
            if (ReferenceEquals(LumenGuard.Current, this)) LumenGuard.Current = null;
        }

        // ------------------------------------------------------------------
        void LoadInternal()
        {
            Clear();

            string dir = Path.IsPathRooted(packageFolder) ? packageFolder : Path.Combine(Application.dataPath, packageFolder);
            string clPath = Path.Combine(dir, "centerlines.json");
            if (!File.Exists(clPath)) throw new FileNotFoundException("centerlines.json not found. Looked in: " + dir);

            CenterlineFile cf = CenterlineFile.Parse(File.ReadAllText(clPath));
            string sideKey = side == KidneySide.Right ? "right" : "left";
            SideData sd;
            if (!cf.sides.TryGetValue(sideKey, out sd)) throw new InvalidDataException("centerlines.json has no '" + sideKey + "' side.");

            patientId = cf.patientId;
            isSynthetic = cf.isSynthetic;

            if (disableTestAnatomy)
                foreach (TestAnatomyBuilder b in FindObjectsByType<TestAnatomyBuilder>(FindObjectsSortMode.None))
                    b.gameObject.SetActive(false);

            int anatomyLayer = LayerOrDefault("Anatomy");
            int stoneLayer = LayerOrDefault("Stone");

            // ---- stone sizes first, so the calyces can be made to contain them ----
            Dictionary<string, StoneExtent> extents = ReadStoneExtents(dir, sideKey, cf.unityFlip);

            // ---- resample every path to an even spacing ----
            Vector3[] up;
            float[] ur;
            LumenBuilder.Resample(sd.ureter.points, sd.ureter.radii, resampleSpacing, out up, out ur);
            Vector3 hub = up[up.Length - 1];
            float hubR = ur[ur.Length - 1];

            var field = new LumenField { hub = hub, hubRadius = hubR };
            field.tubePts.Add(up);
            field.tubeRad.Add(ur);

            var calyxPts = new List<Vector3[]>();
            var labels = new List<string>();
            for (int i = 0; i < sd.calyces.Count; i++)
            {
                Vector3[] cp;
                float[] cr;
                LumenBuilder.Resample(sd.calyces[i].points, sd.calyces[i].radii, resampleSpacing, out cp, out cr);
                if (Vector3.Distance(cp[0], hub) > 0.001f)
                    Debug.LogWarning("Calyx '" + sd.calyces[i].id + "' does not start at the pelvis hub (gap " +
                                     (Vector3.Distance(cp[0], hub) * 1000f).ToString("F1") + " mm).");

                string label = BranchLabel(sd.calyces[i].id, sideKey);

                Vector3[] tubeP = cp;       // the lumen walls may be enlarged around a stone ...
                float[] tubeR = cr;
                StoneExtent ext;
                string target = sd.calyces[i].targetStone;
                if (encloseStones && !string.IsNullOrEmpty(target) && extents.TryGetValue(target, out ext))
                {
                    float enclose = Vector3.Distance(ext.centre, cp[cp.Length - 1]) + ext.radius + enclosureMarginM;
                    LumenBuilder.EncloseStone(ref tubeP, ref tubeR, enclose);
                    Debug.Log("Enclosed " + target + ": calyx '" + label + "' lengthened by " + (enclose * 1000f).ToString("F1") +
                              " mm and widened to " + (enclose * 1000f).ToString("F1") + " mm radius around the stone.");
                }

                field.tubePts.Add(tubeP);
                field.tubeRad.Add(tubeR);
                calyxPts.Add(cp);           // ... but the scope's path keeps Member 2's original centerline
                labels.Add(label);
            }

            Lumen = field;
            LumenGuard.Current = this;

            // ---- path network for the scope ----
            var netGo = new GameObject("PathNetwork");
            netGo.transform.SetParent(transform, false);
            PathNetwork net = netGo.AddComponent<PathNetwork>();
            net.trunk = MakePath("Path_Trunk", new List<Vector3>(up));
            net.junctionIndex = up.Length - 1;
            net.branches = new List<CenterlinePath>();
            net.branchNames = new List<string>();
            for (int i = 0; i < calyxPts.Count; i++)
            {
                var pts = new List<Vector3>(up);
                for (int k = 1; k < calyxPts[i].Length; k++) pts.Add(calyxPts[i][k]);   // skip the duplicate hub point
                net.branches.Add(MakePath("Path_Calyx_" + labels[i], pts));
                net.branchNames.Add(labels[i]);
            }
            Network = net;

            // ---- lumen walls (inward-facing, with colliders) ----
            Material wall = MakeMaterial("Lumen_Runtime", new Color(0.85f, 0.45f, 0.40f), 0.6f);
            AddPart("Lumen_Ureter", LumenBuilder.BuildTube(field, 0, false, "Lumen_Ureter", tubeSides), wall, anatomyLayer);
            for (int i = 0; i < calyxPts.Count; i++)
                AddPart("Lumen_" + labels[i], LumenBuilder.BuildTube(field, i + 1, true, "Lumen_" + labels[i], tubeSides), wall, anatomyLayer);
            AddPart("Lumen_Hub", LumenBuilder.BuildHub(field, "Lumen_Hub"), wall, anatomyLayer);

            // ---- stones ----
            int stoneCount = 0;
            if (buildStones) stoneCount = BuildStones(dir, sideKey, cf.unityFlip, stoneLayer, cf.isSynthetic);

            // ---- is every stone really inside the lumen? ----
            foreach (KeyValuePair<string, StoneExtent> kv in extents)
            {
                StoneExtent e = kv.Value;
                float r = e.radius * 0.8f;
                Vector3[] probes =
                {
                    e.centre, e.centre + Vector3.right * r, e.centre - Vector3.right * r,
                    e.centre + Vector3.up * r, e.centre - Vector3.up * r,
                    e.centre + Vector3.forward * r, e.centre - Vector3.forward * r
                };
                foreach (Vector3 p in probes)
                {
                    if (!field.Contains(p, 0.0002f))
                    {
                        Debug.LogWarning("Stone " + kv.Key + " is not fully inside the lumen (Member 2's anatomy does not enclose it). " +
                                         "Pieces of it may leave the anatomy; the wall guard will put them back.");
                        break;
                    }
                }
            }

            // ---- connect the scope ----
            if (assignToScope)
            {
                ScopeController scope = FindFirstObjectByType<ScopeController>();
                if (scope != null)
                {
                    scope.network = net;
                    scope.path = net.trunk;
                }
                else Debug.LogWarning("No ScopeController found in the scene.");
            }

            Physics.SyncTransforms();

            Vector3 hubW = transform.TransformPoint(hub);
            summary = string.Format("{0} ({1}) - {2} kidney: ureter {3:F0} mm, {4} calyx paths, {5} stone(s), hub at ({6:F4}, {7:F4}, {8:F4}) m. Radii source: {9}; provenance: {10}",
                cf.patientId, cf.isSynthetic ? "SYNTHETIC" : "real", sideKey, PathLength(up) * 1000f, calyxPts.Count, stoneCount,
                hubW.x, hubW.y, hubW.z, sd.ureter.radiusSource, sd.ureter.provenance);
            Debug.Log("Patient model loaded: " + summary);
            foreach (string l in cf.limitations) Debug.Log("Data limitation (from Member 2): " + l);
        }

        // ------------------------------------------------------------------
        /// <summary>Reads each stone's centre and farthest-vertex radius (anatomy frame), without creating objects.</summary>
        Dictionary<string, StoneExtent> ReadStoneExtents(string dir, string sideKey, Vector3 flip)
        {
            var result = new Dictionary<string, StoneExtent>();
            string metaPath = Path.Combine(dir, "metadata.json");
            if (!File.Exists(metaPath)) return result;

            JObject meta = JObject.Parse(File.ReadAllText(metaPath));
            JArray structures = meta["structures"] as JArray;
            if (structures == null) return result;

            foreach (JToken s in structures)
            {
                if ((string)s["type"] != "stone" || (string)s["side"] != sideKey) continue;
                string id = (string)s["id"];
                string file = (string)s["file"];
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(file)) continue;
                string full = Path.Combine(dir, file);
                if (!File.Exists(full)) continue;

                Mesh m = GlbMeshReader.Read(File.ReadAllBytes(full), id, flip);
                Vector3 c = m.bounds.center;
                float r2 = 0f;
                foreach (Vector3 v in m.vertices) r2 = Mathf.Max(r2, (v - c).sqrMagnitude);
                result[id] = new StoneExtent { centre = c, radius = Mathf.Sqrt(r2) };
                Destroy(m);
            }
            return result;
        }

        int BuildStones(string dir, string sideKey, Vector3 flip, int stoneLayer, bool synthetic)
        {
            string metaPath = Path.Combine(dir, "metadata.json");
            if (!File.Exists(metaPath))
            {
                Debug.LogWarning("metadata.json not found - no stones loaded.");
                return 0;
            }
            JObject meta = JObject.Parse(File.ReadAllText(metaPath));
            JArray structures = meta["structures"] as JArray;
            if (structures == null) return 0;

            Material mat = MakeMaterial("Stone_Runtime", new Color(0.92f, 0.88f, 0.55f), 0.45f);
            int loaded = 0;

            foreach (JToken s in structures)
            {
                if ((string)s["type"] != "stone" || (string)s["side"] != sideKey) continue;
                string id = (string)s["id"];
                string file = (string)s["file"];
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(file)) continue;

                string full = Path.Combine(dir, file);
                if (!File.Exists(full))
                {
                    Debug.LogWarning("Stone file missing: " + full);
                    continue;
                }

                Mesh mesh = GlbMeshReader.Read(File.ReadAllBytes(full), id, flip);

                // put the pivot at the middle of the stone (needed for fragmentation)
                Vector3 centre = mesh.bounds.center;
                Vector3[] v = mesh.vertices;
                for (int i = 0; i < v.Length; i++) v[i] -= centre;
                mesh.vertices = v;
                mesh.RecalculateBounds();
                mesh.RecalculateNormals();
                owned.Add(mesh);

                var go = new GameObject(id);
                go.transform.SetParent(transform, false);
                go.transform.localPosition = centre;
                go.layer = stoneLayer;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial = mat;
                var col = go.AddComponent<MeshCollider>();
                col.convex = true;
                col.sharedMesh = mesh;

                JToken m = s["measurements"];
                var info = go.AddComponent<StoneInfo>();
                info.stoneId = id;
                info.side = sideKey;
                info.metadataVolumeMm3 = Num(m, "volume_mm3");
                info.meshVolumeMm3 = (float)GlbMeshReader.VolumeMm3(mesh);
                info.meanHu = Num(m, "mean_hu");
                info.maxDiameterMm = Num(m, "max_diameter_mm");
                info.composition = string.IsNullOrEmpty((string)s["composition"]) ? "unknown" : (string)s["composition"];
                info.provenance = (string)s["provenance"];
                info.patientSpecific = s["patient_specific"] != null && (bool)s["patient_specific"];
                info.isSynthetic = synthetic;
                go.AddComponent<StoneBody>();

                Debug.Log(string.Format("Stone {0}: mesh volume {1:F1} mm3 (metadata {2:F1} mm3), size {3:F1} mm, mean {4:F0} HU, composition {5}, centre ({6:F4}, {7:F4}, {8:F4}) m",
                    id, info.meshVolumeMm3, info.metadataVolumeMm3, info.maxDiameterMm, info.meanHu, info.composition, centre.x, centre.y, centre.z));

                if (info.metadataVolumeMm3 > 0f && Mathf.Abs(info.meshVolumeMm3 - info.metadataVolumeMm3) > 0.05f * info.metadataVolumeMm3)
                    Debug.LogWarning("Stone " + id + ": mesh volume differs from metadata by more than 5%. Check the axis flip / winding.");

                JArray cu = m != null ? m["centroid_unity_m"] as JArray : null;
                if (cu != null && cu.Count == 3)
                {
                    var expected = new Vector3((float)cu[0], (float)cu[1], (float)cu[2]);
                    float errMm = Vector3.Distance(expected, centre) * 1000f;
                    if (errMm > 2f)
                        Debug.LogWarning("Stone " + id + ": position is " + errMm.ToString("F1") + " mm from metadata centroid_unity_m. Possible mirror/axis problem.");
                }
                loaded++;
            }
            return loaded;
        }

        // ------------------------------------------------------------------
        CenterlinePath MakePath(string pathName, List<Vector3> pts)
        {
            var go = new GameObject(pathName);
            go.transform.SetParent(transform, false);
            var cp = go.AddComponent<CenterlinePath>();
            cp.samplesPerSegment = 4;
            cp.SetLocalPoints(pts);
            return cp;
        }

        void AddPart(string partName, Mesh mesh, Material mat, int layer)
        {
            owned.Add(mesh);
            if (mesh.GetIndexCount(0) == 0)
            {
                Debug.LogWarning("Lumen part '" + partName + "' has no triangles left after joining.");
                return;
            }
            var go = new GameObject(partName);
            go.transform.SetParent(transform, false);
            go.layer = layer;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            go.AddComponent<MeshCollider>().sharedMesh = mesh;
        }

        Material MakeMaterial(string matName, Color c, float smoothness)
        {
            Shader s = Shader.Find("Universal Render Pipeline/Lit");
            if (s == null) s = Shader.Find("Standard");
            var m = new Material(s) { name = matName };
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Smoothness", smoothness);
            owned.Add(m);
            return m;
        }

        static int LayerOrDefault(string layerName)
        {
            int l = LayerMask.NameToLayer(layerName);
            if (l < 0) Debug.LogWarning("Layer '" + layerName + "' does not exist (Project Settings > Tags and Layers).");
            return Mathf.Max(0, l);
        }

        static string BranchLabel(string id, string sideKey)
        {
            string s = id ?? "calyx";
            if (s.StartsWith("calyx_")) s = s.Substring(6);
            string suffix = "_" + sideKey;
            if (s.EndsWith(suffix)) s = s.Substring(0, s.Length - suffix.Length);
            if (s.Length > 0) s = char.ToUpper(s[0]) + s.Substring(1);
            return s;
        }

        static float Num(JToken parent, string key)
        {
            if (parent == null || parent[key] == null) return 0f;
            return (float)parent[key];
        }

        static float PathLength(Vector3[] p)
        {
            float l = 0f;
            for (int i = 1; i < p.Length; i++) l += Vector3.Distance(p[i], p[i - 1]);
            return l;
        }

        void OnGUI()
        {
            if (!showBanner || !isSynthetic || !Application.isPlaying) return;
            Color old = GUI.color;
            GUI.color = new Color(1f, 0.35f, 0.3f, 1f);
            GUI.Label(new Rect(10f, Screen.height - 28f, 1200f, 24f),
                "SYNTHETIC TEST DATA - generic placeholder anatomy, not a patient scan   [" + patientId + ", " + side + " kidney]");
            GUI.color = old;
        }
    }
}