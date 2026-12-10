using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using SurgiTwin.Core;
using SurgiTwin.Integration;
using SurgiTwin.Simulation.Anatomy;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Simulation.Navigation;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SurgiTwin.Surgical
{
    /// <summary>
    /// Builds navigable lumen walls, PathNetwork branches, StoneBody stones, and Scope/Laser/Basket wiring
    /// from centerlines.json whenever PatientModelPackageLoader loads a navigable package in SurgicalEnvironment.
    /// Uses Member 4's PatientModelLoader by default (useMember4Loader = true) and falls back cleanly when disabled.
    /// Does nothing when no centerlines.json is present in the package folder.
    /// </summary>
    [DefaultExecutionOrder(-200)]
    public class PackageScopeAnatomy : MonoBehaviour
    {
        public enum SideSelectionMode
        {
            AutoByTargetStone,
            Right,
            Left
        }

        private const float ControlPointStepMetres = 0.0045f; // ~4.5 mm (4-5 mm spacing)
        private const float PelvisHubRadiusMetres = 0.007f;   // 7 mm hub sphere per Contract 4
        private const float MinClearanceWarnMm = 0.3f;
        private const float OverlapMetres = 0.0012f;
        private const int TubeSides = 24;
        private const int SphereSegments = 48;
        private const int SphereRings = 32;
        private const float HolePadDegrees = 2f;

        private const string GenericPlaceholderText = "GENERIC PLACEHOLDER lumen - not from the CT";
        public const string ControlsHintText =
            "W/S advance  |  A/D roll  |  Arrows bend  |  C straighten  |  Shift fine  |  Space stop  |  0-3 branch\n" +
            "L ready  |  E/Q fibre/basket  |  F fire/grip  |  B swap  |  R release/open  |  K wire  |  H sheath  |  I pump  |  Tab PIP  |  G fx";

        [Header("Loader Selection")]
        [SerializeField] private bool useMember4Loader = true;

        [Header("Dependencies")]
        [SerializeField] private PatientModelPackageLoader packageLoader;
        [SerializeField] private SimulationSessionRecorder sessionRecorder;
        [SerializeField] private EndoscopeCameraRig endoscopeRig;
        [SerializeField] private ScopeController sceneScope;

        [Header("Centerline Options")]
        [SerializeField] private SideSelectionMode sideOverride = SideSelectionMode.AutoByTargetStone;
        [SerializeField] private Material anatomyWallMaterial;

        [Header("Scene UI Labels (auto-created if null)")]
        [SerializeField] private TMP_Text placeholderBannerText;
        [SerializeField] private TMP_Text controlsHintText;

        private GameObject builtContainer;
        private PathNetwork builtNetwork;
        private ScopeController builtScope;
        private PatientModelLoader builtMember4Loader;
        private Material runtimeFallbackMaterial;
        private readonly List<Mesh> runtimeMeshes = new List<Mesh>();

        private struct Opening
        {
            public readonly Vector3 Dir;
            public readonly float Radius;

            public Opening(Vector3 dir, float radius)
            {
                Dir = dir;
                Radius = radius;
            }
        }

        public PathNetwork BuiltNetwork => builtNetwork;
        public ScopeController BuiltScope => builtScope;
        public PatientModelLoader BuiltMember4Loader => builtMember4Loader;
        public bool UseMember4Loader
        {
            get => useMember4Loader;
            set => useMember4Loader = value;
        }

        private void Awake()
        {
            if (packageLoader == null)
            {
                packageLoader = FindFirstObjectByType<PatientModelPackageLoader>();
            }
            if (sessionRecorder == null)
            {
                sessionRecorder = FindFirstObjectByType<SimulationSessionRecorder>();
            }
            if (endoscopeRig == null)
            {
                endoscopeRig = FindFirstObjectByType<EndoscopeCameraRig>();
            }
            if (sceneScope == null)
            {
                sceneScope = FindFirstObjectByType<ScopeController>(FindObjectsInactive.Include);
            }
            if (sceneScope != null && sceneScope.path == null && sceneScope.gameObject.activeSelf)
            {
                // Hold pre-placed scope inactive until PathNetwork is constructed after async package load.
                sceneScope.gameObject.SetActive(false);
            }
            SetPlaceholderVisible(false);
        }

        private void OnEnable()
        {
            if (packageLoader != null)
            {
                packageLoader.OnPackageFinished += HandlePackageFinished;
            }
        }

        private void OnDisable()
        {
            if (packageLoader != null)
            {
                packageLoader.OnPackageFinished -= HandlePackageFinished;
            }
        }

        private void Start()
        {
            if (packageLoader != null && packageLoader.State == PackageState.Loaded)
            {
                BuildFromLoadedPackage();
            }
        }

        private void OnDestroy()
        {
            ClearBuiltAnatomy();
            if (runtimeFallbackMaterial != null)
            {
                Destroy(runtimeFallbackMaterial);
                runtimeFallbackMaterial = null;
            }
        }

        private void HandlePackageFinished(bool success)
        {
            if (success)
            {
                BuildFromLoadedPackage();
                FrameLoadedAnatomy();
            }
        }

        private void FrameLoadedAnatomy()
        {
            var orbit = FindFirstObjectByType<SurgiTwin.CameraControl.OrbitCameraController>();
            if (orbit == null) return;

            bool hasBounds = false;
            Bounds combined = default;

            if (packageLoader != null && packageLoader.LoadedStructureRoots != null)
            {
                foreach (GameObject root in packageLoader.LoadedStructureRoots.Values)
                {
                    if (root == null || !root.activeInHierarchy) continue;
                    foreach (Renderer r in root.GetComponentsInChildren<Renderer>(false))
                    {
                        if (!r.enabled) continue;
                        if (!hasBounds) { combined = r.bounds; hasBounds = true; }
                        else combined.Encapsulate(r.bounds);
                    }
                }
            }

            if (!hasBounds && builtContainer != null)
            {
                foreach (Renderer r in builtContainer.GetComponentsInChildren<Renderer>(false))
                {
                    if (!r.enabled) continue;
                    if (!hasBounds) { combined = r.bounds; hasBounds = true; }
                    else combined.Encapsulate(r.bounds);
                }
            }

            if (hasBounds && combined.size.sqrMagnitude > 1e-6f)
            {
                orbit.FrameAsHome(combined);
            }
        }

        /// <summary>
        /// Inspects the loaded package folder for centerlines.json; if absent, leaves existing scene behaviour untouched.
        /// </summary>
        public void BuildFromLoadedPackage()
        {
            ClearBuiltAnatomy();

            if (packageLoader == null || packageLoader.Metadata == null)
            {
                SetPlaceholderVisible(false);
                return;
            }

            string folder = !string.IsNullOrWhiteSpace(packageLoader.LoadedFolder)
                ? packageLoader.LoadedFolder
                : SessionContext.ModelFolder;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                SetPlaceholderVisible(false);
                return;
            }

            string centerlinesFile = !string.IsNullOrWhiteSpace(packageLoader.Metadata.centerlines_file)
                ? packageLoader.Metadata.centerlines_file
                : "centerlines.json";
            string clPath = Path.Combine(folder, centerlinesFile);
            if (!File.Exists(clPath))
            {
                SetPlaceholderVisible(false);
                return;
            }

            JObject clDoc;
            try
            {
                clDoc = JObject.Parse(File.ReadAllText(clPath));
            }
            catch (Exception ex)
            {
                Debug.LogError($"[PackageScopeAnatomy] Failed to parse '{clPath}': {ex.Message}", this);
                SetPlaceholderVisible(false);
                return;
            }

            JObject sidesObj = clDoc["sides"] as JObject;
            if (sidesObj == null || !sidesObj.HasValues)
            {
                Debug.LogWarning("[PackageScopeAnatomy] centerlines.json contains no 'sides' entries; skipping scope setup.", this);
                SetPlaceholderVisible(false);
                return;
            }

            string chosenSide = ChooseSide(sidesObj);
            if (string.IsNullOrEmpty(chosenSide) || !(sidesObj[chosenSide] is JObject sideObj))
            {
                Debug.LogWarning("[PackageScopeAnatomy] No valid kidney side found in centerlines.json.", this);
                SetPlaceholderVisible(false);
                return;
            }

            if (useMember4Loader && TryBuildWithMember4Loader(folder, clDoc, sidesObj, chosenSide, sideObj))
            {
                return;
            }

            // Read and convert ureter points/radii (GLB -> Unity flip applied ONCE here).
            JObject ureterObj = sideObj["ureter"] as JObject;
            if (ureterObj == null || !TryReadPathArrays(ureterObj, out List<Vector3> ureterPts, out List<float> ureterRadii))
            {
                Debug.LogWarning($"[PackageScopeAnatomy] Side '{chosenSide}' ureter path is missing or invalid.", this);
                SetPlaceholderVisible(false);
                return;
            }

            Vector3 hubUnity = ResolvePelvisHub(sideObj, ureterPts[ureterPts.Count - 1]);
            // Ensure index 0 is ALWAYS the ureter end farthest from the kidney (pelvis_hub at last index).
            if (Vector3.Distance(ureterPts[0], hubUnity) < Vector3.Distance(ureterPts[ureterPts.Count - 1], hubUnity))
            {
                ureterPts.Reverse();
                ureterRadii.Reverse();
            }
            hubUnity = ureterPts[ureterPts.Count - 1];

            // Collect calyces for chosen side.
            var calyxDataList = new List<(string name, List<Vector3> pts, List<float> radii)>();
            JArray calycesArr = sideObj["calyces"] as JArray;
            if (calycesArr != null)
            {
                for (int i = 0; i < calycesArr.Count; i++)
                {
                    if (!(calycesArr[i] is JObject cObj))
                    {
                        continue;
                    }

                    if (!TryReadPathArrays(cObj, out List<Vector3> cPts, out List<float> cRadii))
                    {
                        continue;
                    }

                    if (Vector3.Distance(cPts[cPts.Count - 1], hubUnity) < Vector3.Distance(cPts[0], hubUnity))
                    {
                        cPts.Reverse();
                        cRadii.Reverse();
                    }

                    string rawId = cObj.Value<string>("id") ?? $"calyx_{i}";
                    calyxDataList.Add((FormatBranchName(rawId, i), cPts, cRadii));
                }
            }

            // Create identity container under scene root (so GlbToUnity (-x, y, z) coordinates remain in world space).
            builtContainer = new GameObject("PackageNavigableScope");
            builtContainer.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            builtContainer.transform.localScale = Vector3.one;

            var anatomyGo = new GameObject("NavigableAnatomy");
            anatomyGo.transform.SetParent(builtContainer.transform, false);

            int anatomyLayer = LayerMask.NameToLayer("Anatomy");
            if (anatomyLayer < 0)
            {
                Debug.LogWarning("[PackageScopeAnatomy] Layer 'Anatomy' not found in TagManager; falling back to layer 0.", this);
                anatomyLayer = 0;
            }

            int stoneLayer = LayerMask.NameToLayer("Stone");
            if (stoneLayer < 0)
            {
                Debug.LogWarning("[PackageScopeAnatomy] Layer 'Stone' not found in TagManager; falling back to layer 0.", this);
                stoneLayer = 0;
            }

            // 1. Build PathNetwork + subsampled (~4.5 mm) CenterlinePaths BEFORE ScopeController.Awake().
            List<Vector3> sampledUreter = SubsamplePolyline(ureterPts, ControlPointStepMetres);
            CenterlinePath trunkPath = anatomyGo.AddComponent<CenterlinePath>();
            trunkPath.SetLocalPoints(sampledUreter);

            builtNetwork = anatomyGo.AddComponent<PathNetwork>();
            builtNetwork.trunk = trunkPath;
            builtNetwork.branches = new List<CenterlinePath>();
            builtNetwork.branchNames = new List<string>();
            builtNetwork.junctionIndex = sampledUreter.Count - 1;

            for (int i = 0; i < calyxDataList.Count; i++)
            {
                var calyx = calyxDataList[i];
                List<Vector3> sampledCalyx = SubsamplePolyline(calyx.pts, ControlPointStepMetres);
                var branchPts = new List<Vector3>(sampledUreter.Count + sampledCalyx.Count);
                branchPts.AddRange(sampledUreter);
                for (int k = 1; k < sampledCalyx.Count; k++)
                {
                    branchPts.Add(sampledCalyx[k]);
                }

                var branchGo = new GameObject($"Path_{calyx.name}");
                branchGo.transform.SetParent(anatomyGo.transform, false);
                CenterlinePath branchPath = branchGo.AddComponent<CenterlinePath>();
                branchPath.SetLocalPoints(branchPts);
                builtNetwork.branches.Add(branchPath);
                builtNetwork.branchNames.Add(calyx.name);
            }

            // 2. Build double-sided lumen wall tubes + holed 7 mm hub sphere on layer Anatomy.
            Material wallMat = ResolveWallMaterial();
            var hubOpenings = new List<Opening>();

            BuildTrimmedTubeForUreter(anatomyGo.transform, ureterPts, ureterRadii, hubUnity, wallMat, anatomyLayer, hubOpenings);
            for (int i = 0; i < calyxDataList.Count; i++)
            {
                var calyx = calyxDataList[i];
                BuildTrimmedTubeForCalyx(anatomyGo.transform, $"CalyxTube_{calyx.name}", calyx.pts, calyx.radii, hubUnity, wallMat, anatomyLayer, hubOpenings);
            }

            Mesh hubMesh = BuildHoledSphereMesh(PelvisHubRadiusMetres, hubOpenings);
            MakeLumenPart(anatomyGo.transform, "RenalPelvisHub", hubMesh, wallMat, anatomyLayer, hubUnity);

            // 3. Configure stones on layer Stone with centered pivot and convex MeshCollider.
            int stonesWithColliders = ConfigureLoadedStones(stoneLayer, out int totalStones);

            // 4. Activate pre-placed Scope (or create one) AFTER PathNetwork exists so Setup() resolves network.
            builtScope = ActivateAndConfigureScope(builtNetwork);

            // Attach EndoscopeCameraRig & SimulationSessionRecorder.
            if (endoscopeRig == null)
            {
                endoscopeRig = FindFirstObjectByType<EndoscopeCameraRig>();
            }
            if (endoscopeRig != null && builtScope.tip != null)
            {
                endoscopeRig.SetTip(builtScope.tip);
            }

            if (sessionRecorder == null)
            {
                sessionRecorder = FindFirstObjectByType<SimulationSessionRecorder>();
            }
            if (sessionRecorder != null)
            {
                sessionRecorder.HookSimulation(
                    builtScope,
                    builtScope.GetComponent<LaserMachine>(),
                    FragmentManager.Existing ?? FindFirstObjectByType<FragmentManager>(),
                    builtScope.GetComponent<BasketController>());
            }

            // 5. Labels (generic placeholder warning + controls hint).
            bool isGeneric = string.Equals(packageLoader.Metadata.centerlines_source, "generic", StringComparison.OrdinalIgnoreCase)
                || (clDoc.Value<bool?>("is_synthetic") ?? false);
            EnsureUiLabels();
            SetPlaceholderVisible(isGeneric);
            SetControlsHintVisible(true);

            // 6. Mandatory single-line sanity logs.
            EmitSanityCheckLogs(clDoc, sidesObj, chosenSide, sideObj, ureterRadii, calyxDataList, hubUnity, stonesWithColliders, totalStones);
        }

        private string ChooseSide(JObject sidesObj)
        {
            if (sideOverride == SideSelectionMode.Right)
            {
                if (sidesObj["right"] != null) return "right";
                Debug.LogWarning("[PackageScopeAnatomy] sideOverride=Right requested but 'right' is missing in centerlines.json; falling back.", this);
            }
            else if (sideOverride == SideSelectionMode.Left)
            {
                if (sidesObj["left"] != null) return "left";
                Debug.LogWarning("[PackageScopeAnatomy] sideOverride=Left requested but 'left' is missing in centerlines.json; falling back.", this);
            }

            string[] candidateOrder = { "right", "left" };
            for (int i = 0; i < candidateOrder.Length; i++)
            {
                string sideKey = candidateOrder[i];
                if (sidesObj[sideKey] is JObject sideObj && SideHasTargetStone(sideObj))
                {
                    return sideKey;
                }
            }

            for (int i = 0; i < candidateOrder.Length; i++)
            {
                if (sidesObj[candidateOrder[i]] != null)
                {
                    return candidateOrder[i];
                }
            }

            foreach (JProperty prop in sidesObj.Properties())
            {
                return prop.Name;
            }

            return null;
        }

        private static bool SideHasTargetStone(JObject sideObj)
        {
            JArray calyces = sideObj["calyces"] as JArray;
            if (calyces == null)
            {
                return false;
            }

            for (int i = 0; i < calyces.Count; i++)
            {
                if (calyces[i] is JObject cObj)
                {
                    string target = cObj.Value<string>("target_stone");
                    if (!string.IsNullOrWhiteSpace(target))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryReadPathArrays(JObject pathObj, out List<Vector3> pts, out List<float> radii)
        {
            pts = new List<Vector3>();
            radii = new List<float>();

            JArray ptsArr = pathObj["points_m"] as JArray;
            JArray radArr = pathObj["radii_m"] as JArray;
            if (ptsArr == null || radArr == null || ptsArr.Count < 2 || radArr.Count != ptsArr.Count)
            {
                return false;
            }

            for (int i = 0; i < ptsArr.Count; i++)
            {
                JArray p = ptsArr[i] as JArray;
                if (p == null || p.Count < 3)
                {
                    return false;
                }

                // Contract 4 (docs/04_centerlines_contract.md) & Contract 2 (docs/02_coordinate_convention.md):
                // Unity position = (-x, y, z) of the GLB-frame point (metres), applied ONCE here.
                pts.Add(GlbToUnity((float)p[0], (float)p[1], (float)p[2]));
                radii.Add(Mathf.Max(0.0005f, (float)radArr[i]));
            }

            return true;
        }

        private static Vector3 ResolvePelvisHub(JObject sideObj, Vector3 fallbackHubUnity)
        {
            JArray landmarks = sideObj["landmarks"] as JArray;
            if (landmarks != null)
            {
                for (int i = 0; i < landmarks.Count; i++)
                {
                    if (landmarks[i] is JObject lm
                        && string.Equals(lm.Value<string>("name"), "pelvis_hub", StringComparison.OrdinalIgnoreCase)
                        && lm["point_m"] is JArray pt
                        && pt.Count >= 3)
                    {
                        return GlbToUnity((float)pt[0], (float)pt[1], (float)pt[2]);
                    }
                }
            }

            return fallbackHubUnity;
        }

        // Contract 4 & Contract 2: glTFast >= 4.0 inverts X on import, so (-x, y, z) maps GLB metres -> Unity metres once.
        private static Vector3 GlbToUnity(float xGlb, float yGlb, float zGlb)
        {
            return new Vector3(-xGlb, yGlb, zGlb);
        }

        private static string FormatBranchName(string rawId, int index)
        {
            string lower = rawId.ToLowerInvariant();
            if (lower.Contains("upper")) return "Upper";
            if (lower.Contains("middle")) return "Middle";
            if (lower.Contains("lower")) return "Lower";
            return string.IsNullOrEmpty(rawId) ? $"Calyx_{index}" : rawId;
        }

        private static List<Vector3> SubsamplePolyline(IReadOnlyList<Vector3> pts, float stepMetres)
        {
            var result = new List<Vector3>();
            if (pts == null || pts.Count == 0)
            {
                return result;
            }

            result.Add(pts[0]);
            if (pts.Count == 1)
            {
                return result;
            }

            float accum = 0f;
            for (int i = 1; i < pts.Count - 1; i++)
            {
                accum += Vector3.Distance(pts[i - 1], pts[i]);
                if (accum >= stepMetres)
                {
                    result.Add(pts[i]);
                    accum = 0f;
                }
            }

            Vector3 exactEnd = pts[pts.Count - 1];
            if (result.Count > 1 && Vector3.Distance(result[result.Count - 1], exactEnd) < stepMetres * 0.35f)
            {
                result[result.Count - 1] = exactEnd;
            }
            else if (Vector3.Distance(result[result.Count - 1], exactEnd) > 1e-6f)
            {
                result.Add(exactEnd);
            }

            return result;
        }

        private void BuildTrimmedTubeForUreter(
            Transform parent,
            List<Vector3> pts,
            List<float> radii,
            Vector3 hubUnity,
            Material wallMat,
            int layer,
            List<Opening> hubOpenings)
        {
            // Find the last index outside (hubRadius - Overlap) so the tube joins the holed hub sphere without crossing inside.
            float cutoffDist = PelvisHubRadiusMetres - OverlapMetres;
            int cutIndex = pts.Count - 1;
            while (cutIndex > 1 && Vector3.Distance(pts[cutIndex], hubUnity) < cutoffDist)
            {
                cutIndex--;
            }

            Vector3 dirToUreter = (pts[cutIndex] - hubUnity).sqrMagnitude > 1e-10f
                ? (pts[cutIndex] - hubUnity).normalized
                : Vector3.down;
            float holeRadius = Mathf.Clamp(radii[cutIndex], 0.0020f, PelvisHubRadiusMetres * 0.78f);
            hubOpenings.Add(new Opening(dirToUreter, holeRadius));

            var trimmedPts = pts.GetRange(0, cutIndex + 1);
            var trimmedRad = radii.GetRange(0, cutIndex + 1);
            Mesh mesh = BuildTubeMesh("UreterTube", trimmedPts, trimmedRad, capEnd: false);
            MakeLumenPart(parent, "Ureter", mesh, wallMat, layer, Vector3.zero);
        }

        private void BuildTrimmedTubeForCalyx(
            Transform parent,
            string goName,
            List<Vector3> pts,
            List<float> radii,
            Vector3 hubUnity,
            Material wallMat,
            int layer,
            List<Opening> hubOpenings)
        {
            float totalDist = Vector3.Distance(hubUnity, pts[pts.Count - 1]);
            float cutoffDist = Mathf.Min(PelvisHubRadiusMetres - OverlapMetres, totalDist * 0.65f);
            int startIdx = 0;
            while (startIdx < pts.Count - 2 && Vector3.Distance(pts[startIdx], hubUnity) < cutoffDist)
            {
                startIdx++;
            }

            Vector3 dirToCalyx = (pts[startIdx] - hubUnity).sqrMagnitude > 1e-10f
                ? (pts[startIdx] - hubUnity).normalized
                : Vector3.up;
            float holeRadius = Mathf.Clamp(radii[startIdx], 0.0022f, PelvisHubRadiusMetres * 0.72f);
            hubOpenings.Add(new Opening(dirToCalyx, holeRadius));

            int count = pts.Count - startIdx;
            if (count < 2)
            {
                return;
            }

            var trimmedPts = pts.GetRange(startIdx, count);
            var trimmedRad = radii.GetRange(startIdx, count);
            Mesh mesh = BuildTubeMesh(goName, trimmedPts, trimmedRad, capEnd: true);
            MakeLumenPart(parent, goName, mesh, wallMat, layer, Vector3.zero);
        }

        private GameObject MakeLumenPart(Transform parent, string partName, Mesh mesh, Material mat, int layer, Vector3 localPos)
        {
            var go = new GameObject(partName);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.layer = layer;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            go.AddComponent<MeshCollider>().sharedMesh = mesh;
            runtimeMeshes.Add(mesh);
            return go;
        }

        private static Mesh BuildTubeMesh(string meshName, List<Vector3> pts, List<float> radii, bool capEnd)
        {
            int n = pts.Count;
            int sides = TubeSides;
            int extraCapVerts = capEnd ? sides + 1 : 0;
            var verts = new Vector3[n * sides + extraCapVerts];

            Vector3 tangent0 = (pts[1] - pts[0]).normalized;
            Vector3 normal = Vector3.Cross(tangent0, Vector3.up);
            if (normal.sqrMagnitude < 1e-6f)
            {
                normal = Vector3.Cross(tangent0, Vector3.right);
            }
            normal.Normalize();

            Vector3 lastBinormal = Vector3.forward;
            for (int i = 0; i < n; i++)
            {
                Vector3 t;
                if (i == 0) t = pts[1] - pts[0];
                else if (i == n - 1) t = pts[n - 1] - pts[n - 2];
                else t = pts[i + 1] - pts[i - 1];

                if (t.sqrMagnitude < 1e-12f) t = tangent0;
                else t.Normalize();

                Vector3 proj = normal - Vector3.Dot(normal, t) * t;
                if (proj.sqrMagnitude > 1e-9f) normal = proj.normalized;
                Vector3 binormal = Vector3.Cross(t, normal);
                lastBinormal = binormal;

                for (int j = 0; j < sides; j++)
                {
                    float a = (float)j / sides * Mathf.PI * 2f;
                    Vector3 dir = Mathf.Cos(a) * normal + Mathf.Sin(a) * binormal;
                    verts[i * sides + j] = pts[i] + dir * radii[i];
                }
            }

            var tris = new List<int>((n - 1) * sides * 6 + (capEnd ? sides * 3 : 0));
            for (int i = 0; i < n - 1; i++)
            {
                for (int j = 0; j < sides; j++)
                {
                    int a = i * sides + j;
                    int b = i * sides + (j + 1) % sides;
                    int c = (i + 1) * sides + j;
                    int d = (i + 1) * sides + (j + 1) % sides;
                    // Inward-facing winding (paired with double-sided material)
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(b); tris.Add(c); tris.Add(d);
                }
            }

            if (capEnd)
            {
                int capBase = n * sides;
                int tipCenterIdx = capBase + sides;
                Vector3 endTip = pts[n - 1] + (pts[n - 1] - pts[n - 2]).normalized * 0.001f;
                for (int j = 0; j < sides; j++)
                {
                    verts[capBase + j] = verts[(n - 1) * sides + j];
                }
                verts[tipCenterIdx] = endTip;

                for (int j = 0; j < sides; j++)
                {
                    int jNext = (j + 1) % sides;
                    tris.Add(capBase + j);
                    tris.Add(tipCenterIdx);
                    tris.Add(capBase + jNext);
                }
            }

            var mesh = new Mesh { name = meshName };
            if (verts.Length > 65000)
            {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh BuildHoledSphereMesh(float radius, List<Opening> openings)
        {
            int s = SphereSegments;
            int l = SphereRings;
            int stride = s + 1;

            var verts = new Vector3[stride * (l + 1)];
            var dirs = new Vector3[verts.Length];
            for (int lat = 0; lat <= l; lat++)
            {
                float th = Mathf.PI * lat / l;
                for (int lon = 0; lon <= s; lon++)
                {
                    float ph = 2f * Mathf.PI * lon / s;
                    Vector3 d = new Vector3(Mathf.Sin(th) * Mathf.Cos(ph), Mathf.Cos(th), Mathf.Sin(th) * Mathf.Sin(ph));
                    dirs[lat * stride + lon] = d;
                    verts[lat * stride + lon] = d * radius;
                }
            }

            var tris = new List<int>();
            void TryAdd(int a, int b, int c)
            {
                Vector3 centre = (dirs[a] + dirs[b] + dirs[c]).normalized;
                for (int i = 0; i < openings.Count; i++)
                {
                    Opening o = openings[i];
                    float holeAngle = Mathf.Asin(Mathf.Min(o.Radius / radius, 0.95f)) * Mathf.Rad2Deg + HolePadDegrees;
                    if (Vector3.Angle(centre, o.Dir) < holeAngle)
                    {
                        return;
                    }
                }
                tris.Add(a); tris.Add(b); tris.Add(c);
            }

            for (int lat = 0; lat < l; lat++)
            {
                for (int lon = 0; lon < s; lon++)
                {
                    int i0 = lat * stride + lon;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    TryAdd(i0, i2, i1);
                    TryAdd(i1, i2, i3);
                }
            }

            var mesh = new Mesh { name = "RenalPelvisHub" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private int ConfigureLoadedStones(int stoneLayer, out int totalStones)
        {
            totalStones = 0;
            int colliderCount = 0;

            StructureEntry[] entries = packageLoader.Metadata.structures;
            IReadOnlyDictionary<string, GameObject> roots = packageLoader.LoadedStructureRoots;
            if (entries == null || roots == null)
            {
                return 0;
            }

            for (int i = 0; i < entries.Length; i++)
            {
                StructureEntry entry = entries[i];
                if (entry == null || !string.Equals(entry.type, "stone", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                totalStones++;
                if (string.IsNullOrEmpty(entry.id) || !roots.TryGetValue(entry.id, out GameObject stoneRoot) || stoneRoot == null)
                {
                    continue;
                }

                SetLayerRecursively(stoneRoot, stoneLayer);

                Renderer[] renderers = stoneRoot.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length == 0)
                {
                    continue;
                }

                Bounds worldBounds = renderers[0].bounds;
                for (int r = 1; r < renderers.Length; r++)
                {
                    worldBounds.Encapsulate(renderers[r].bounds);
                }

                Vector3 worldCentre = worldBounds.center;

                // Remove any selection-only BoxColliders / non-convex MeshColliders added prior.
                Collider[] oldColliders = stoneRoot.GetComponentsInChildren<Collider>(true);
                for (int c = 0; c < oldColliders.Length; c++)
                {
                    if (oldColliders[c] != null)
                    {
                        Destroy(oldColliders[c]);
                    }
                }

                bool addedForStone = false;
                MeshFilter[] filters = stoneRoot.GetComponentsInChildren<MeshFilter>(true);
                if (filters.Length == 1 && filters[0].sharedMesh != null && filters[0].sharedMesh.isReadable)
                {
                    // Center mesh vertices around the stone centre and move the pivot there without moving vertices in world space.
                    MeshFilter mf = filters[0];
                    Transform mfTr = mf.transform;
                    Vector3 localCentre = mfTr.InverseTransformPoint(worldCentre);
                    Mesh centeredMesh = Instantiate(mf.sharedMesh);
                    centeredMesh.name = $"{entry.id}_CenteredMesh";

                    Vector3[] verts = centeredMesh.vertices;
                    for (int v = 0; v < verts.Length; v++)
                    {
                        verts[v] -= localCentre;
                    }
                    centeredMesh.vertices = verts;
                    centeredMesh.RecalculateBounds();
                    mf.sharedMesh = centeredMesh;
                    runtimeMeshes.Add(centeredMesh);

                    // Move pivot transform(s) to worldCentre cleanly.
                    stoneRoot.transform.position = worldCentre;
                    if (mfTr != stoneRoot.transform)
                    {
                        mfTr.localPosition = Vector3.zero;
                    }

                    MeshCollider mc = mf.gameObject.AddComponent<MeshCollider>();
                    mc.sharedMesh = centeredMesh;
                    mc.convex = true;
                    addedForStone = true;
                }
                else
                {
                    // Pivot wrapper at worldCentre + convex MeshCollider (SphereCollider fallback if unreadable for PhysX).
                    var pivotGo = new GameObject($"{entry.id}_StoneColliderPivot");
                    pivotGo.layer = stoneLayer;
                    pivotGo.transform.position = worldCentre;
                    pivotGo.transform.SetParent(stoneRoot.transform, true);

                    for (int f = 0; f < filters.Length; f++)
                    {
                        Mesh srcMesh = filters[f].sharedMesh;
                        if (srcMesh == null)
                        {
                            continue;
                        }

                        if (srcMesh.isReadable)
                        {
                            MeshCollider mc = filters[f].gameObject.AddComponent<MeshCollider>();
                            mc.sharedMesh = srcMesh;
                            mc.convex = true;
                            addedForStone = true;
                        }
                    }

                    if (!addedForStone)
                    {
                        SphereCollider sc = pivotGo.AddComponent<SphereCollider>();
                        float maxExtent = Mathf.Max(worldBounds.extents.x, Mathf.Max(worldBounds.extents.y, worldBounds.extents.z));
                        sc.radius = Mathf.Max(0.001f, maxExtent);
                        addedForStone = true;
                    }
                }

                if (addedForStone)
                {
                    colliderCount++;
                }
            }

            return colliderCount;
        }

        private void EmitSanityCheckLogs(
            JObject clDoc,
            JObject sidesObj,
            string chosenSide,
            JObject sideObj,
            List<float> ureterRadii,
            List<(string name, List<Vector3> pts, List<float> radii)> calyxDataList,
            Vector3 hubUnity,
            int stonesWithColliders,
            int totalStones)
        {
            int branchCount = builtNetwork != null ? builtNetwork.branches.Count : 0;
            int totalPaths = 1 + branchCount;
            Debug.Log($"[PackageScopeAnatomy] Number of paths: {totalPaths} (1 trunk + {branchCount} calyx branches, side='{chosenSide}').", this);

            float minRadiusM = float.MaxValue;
            for (int i = 0; i < ureterRadii.Count; i++)
            {
                if (ureterRadii[i] < minRadiusM) minRadiusM = ureterRadii[i];
            }
            for (int b = 0; b < calyxDataList.Count; b++)
            {
                List<float> rList = calyxDataList[b].radii;
                for (int i = 0; i < rList.Count; i++)
                {
                    if (rList[i] < minRadiusM) minRadiusM = rList[i];
                }
            }

            float minRadiusMm = minRadiusM * 1000f;
            Debug.Log($"[PackageScopeAnatomy] Minimum lumen radius: {minRadiusMm:F2} mm.", this);

            float scopeRadiusM = builtScope != null && builtScope.shaft != null ? builtScope.shaft.radius : 0.0014f;
            float scopeDiameterMm = scopeRadiusM * 2000f;
            float clearanceMm = minRadiusMm - (scopeRadiusM * 1000f);
            string clearanceLine =
                $"[PackageScopeAnatomy] Scope diameter {scopeDiameterMm:F2} mm (r={scopeRadiusM * 1000f:F2} mm) vs min radius {minRadiusMm:F2} mm -> radial clearance = {clearanceMm:F2} mm"
                + (clearanceMm < MinClearanceWarnMm ? $" [WARN: clearance < {MinClearanceWarnMm:F1} mm]" : string.Empty)
                + ".";
            if (clearanceMm < MinClearanceWarnMm)
            {
                Debug.LogWarning(clearanceLine, this);
            }
            else
            {
                Debug.Log(clearanceLine, this);
            }

            string kidneyId = sideObj.Value<string>("kidney_id") ?? $"kidney_{chosenSide}";
            bool hubInside = IsHubInsideKidneyBounds(kidneyId, hubUnity);
            string hubLine = $"[PackageScopeAnatomy] Hub inside '{kidneyId}' renderer bounds: {hubInside} (hub=({hubUnity.x:F4}, {hubUnity.y:F4}, {hubUnity.z:F4}) m).";
            if (hubInside) Debug.Log(hubLine, this);
            else Debug.LogWarning(hubLine, this);

            Debug.Log($"[PackageScopeAnatomy] Stones with colliders (layer 'Stone'): {stonesWithColliders} / {totalStones}.", this);

            if (sidesObj["right"] is JObject rightSideObj && rightSideObj["ureter"] is JObject rightUreter && TryReadPathArrays(rightUreter, out List<Vector3> rPts, out _))
            {
                Vector3 rightHub = ResolvePelvisHub(rightSideObj, rPts[rPts.Count - 1]);
                string rightMsg = $"[PackageScopeAnatomy] Right-kidney hub Unity position: ({rightHub.x:F4}, {rightHub.y:F4}, {rightHub.z:F4}) m (raw x > 0: {rightHub.x > 0f}).";
                if (rightHub.x > 0f)
                {
                    Debug.Log(rightMsg, this);
                }
                else
                {
                    Debug.LogWarning($"{rightMsg} Note: uncentred RAS coordinates preserve raw CT world origin.", this);
                }
            }
            else
            {
                Debug.LogWarning("[PackageScopeAnatomy] Right-kidney hub Unity position: right side not present in centerlines.json.", this);
            }
        }

        private bool IsHubInsideKidneyBounds(string kidneyId, Vector3 hubUnity)
        {
            IReadOnlyDictionary<string, GameObject> roots = packageLoader.LoadedStructureRoots;
            if (roots == null || !roots.TryGetValue(kidneyId, out GameObject kidneyRoot) || kidneyRoot == null)
            {
                return false;
            }

            Renderer[] renderers = kidneyRoot.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
            {
                return false;
            }

            Bounds b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
            {
                b.Encapsulate(renderers[i].bounds);
            }

            return b.Contains(hubUnity);
        }

        private Material ResolveWallMaterial()
        {
            if (anatomyWallMaterial != null)
            {
                return anatomyWallMaterial;
            }

            if (runtimeFallbackMaterial == null)
            {
                Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                runtimeFallbackMaterial = new Material(lit) { name = "Anatomy_Wall_Runtime" };
                runtimeFallbackMaterial.SetColor("_BaseColor", new Color(0.85f, 0.45f, 0.40f, 1f));
                runtimeFallbackMaterial.SetFloat("_Smoothness", 0.6f);
                runtimeFallbackMaterial.SetInt("_Cull", 0); // Render Face = Both (Cull Off)
            }

            return runtimeFallbackMaterial;
        }

        private void EnsureUiLabels()
        {
            Canvas mainCanvas = FindPrimarySceneCanvas();
            if (mainCanvas == null)
            {
                return;
            }

            if (placeholderBannerText == null)
            {
                Transform existing = mainCanvas.transform.Find("GenericPlaceholderBanner");
                if (existing != null)
                {
                    placeholderBannerText = existing.GetComponentInChildren<TMP_Text>(true);
                }
                else
                {
                    placeholderBannerText = CreateOverlayBanner(
                        mainCanvas.transform,
                        "GenericPlaceholderBanner",
                        GenericPlaceholderText,
                        new Color(0.133f, 0.827f, 0.933f, 1f),
                        new Vector2(0.188f, 0.818f),
                        new Vector2(0.708f, 0.859f));
                }
            }

            if (controlsHintText == null)
            {
                Transform existing = mainCanvas.transform.Find("ScopeControlsHint");
                if (existing != null)
                {
                    controlsHintText = existing.GetComponentInChildren<TMP_Text>(true);
                }
                else
                {
                    controlsHintText = CreateOverlayBanner(
                        mainCanvas.transform,
                        "ScopeControlsHint",
                        ControlsHintText,
                        Color.white,
                        new Vector2(0.188f, 0.015f),
                        new Vector2(0.812f, 0.088f));
                }
            }

            if (controlsHintText != null)
            {
                controlsHintText.text = ControlsHintText;
                controlsHintText.fontSize = 15f;
            }
        }

        private void SetControlsHintVisible(bool visible)
        {
            if (controlsHintText == null) return;
            Transform owner = controlsHintText.transform.parent != null && controlsHintText.transform.parent.name == "ScopeControlsHint"
                ? controlsHintText.transform.parent
                : controlsHintText.transform;
            owner.gameObject.SetActive(visible);
        }

        private bool TryBuildWithMember4Loader(
            string folder,
            JObject clDoc,
            JObject sidesObj,
            string chosenSide,
            JObject sideObj)
        {
            builtContainer = new GameObject("PackageNavigableScope");
            builtContainer.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            builtContainer.transform.localScale = Vector3.one;

            FragmentManager fm = FragmentManager.Instance;
            if (fm != null)
            {
                fm.showHud = false;
            }

            var loaderGo = new GameObject("M4PatientModelLoader");
            loaderGo.SetActive(false);
            loaderGo.transform.SetParent(builtContainer.transform, false);
            PatientModelLoader m4 = loaderGo.AddComponent<PatientModelLoader>();
            m4.loadOnAwake = false;
            m4.packageFolder = folder;
            m4.side = string.Equals(chosenSide, "left", StringComparison.OrdinalIgnoreCase)
                ? KidneySide.Left
                : KidneySide.Right;
            m4.buildStones = true;
            m4.disableTestAnatomy = true;
            m4.assignToScope = false;
            m4.showBanner = false;
            loaderGo.SetActive(true);
            m4.Load();

            if (m4.Network == null || m4.Network.trunk == null)
            {
                Debug.LogWarning("[PackageScopeAnatomy] Member 4 PatientModelLoader produced no PathNetwork; falling back to legacy loader.", this);
                Destroy(builtContainer);
                builtContainer = null;
                builtMember4Loader = null;
                return false;
            }

            builtMember4Loader = m4;
            builtNetwork = m4.Network;

            // Suppress duplicate stones in PatientModelPackageLoader so Member 4's StoneBody instances are the single source of truth.
            int hiddenDuplicates = HideDuplicateLoaderStones(m4, chosenSide, out int m4StoneCount);

            builtScope = ActivateAndConfigureScope(builtNetwork);

            if (endoscopeRig == null)
            {
                endoscopeRig = FindFirstObjectByType<EndoscopeCameraRig>();
            }
            if (endoscopeRig != null && builtScope.tip != null)
            {
                endoscopeRig.SetTip(builtScope.tip);
            }

            if (sessionRecorder == null)
            {
                sessionRecorder = FindFirstObjectByType<SimulationSessionRecorder>();
            }
            if (sessionRecorder != null)
            {
                sessionRecorder.HookSimulation(
                    builtScope,
                    builtScope.GetComponent<LaserMachine>(),
                    fm,
                    builtScope.GetComponent<BasketController>());
            }

            bool isGeneric = string.Equals(packageLoader.Metadata.centerlines_source, "generic", StringComparison.OrdinalIgnoreCase)
                || (clDoc.Value<bool?>("is_synthetic") ?? false);
            EnsureUiLabels();
            SetPlaceholderVisible(isGeneric);
            SetControlsHintVisible(true);

            int branchCount = builtNetwork.branches != null ? builtNetwork.branches.Count : 0;
            Debug.Log($"[PackageScopeAnatomy] Member 4 PatientModelLoader active: side='{chosenSide}', paths={1 + branchCount}, stones={m4StoneCount} (suppressed {hiddenDuplicates} glTFast stone duplicates).", this);

            if (TryReadPathArrays(sideObj["ureter"] as JObject, out List<Vector3> uPts, out List<float> uRad))
            {
                Vector3 hubUnity = ResolvePelvisHub(sideObj, uPts[uPts.Count - 1]);
                var calyxList = new List<(string name, List<Vector3> pts, List<float> radii)>();
                if (sideObj["calyces"] is JArray calArr)
                {
                    for (int i = 0; i < calArr.Count; i++)
                    {
                        if (calArr[i] is JObject cObj && TryReadPathArrays(cObj, out List<Vector3> cPts, out List<float> cRad))
                        {
                            calyxList.Add((FormatBranchName(cObj.Value<string>("id") ?? $"calyx_{i}", i), cPts, cRad));
                        }
                    }
                }
                EmitSanityCheckLogs(clDoc, sidesObj, chosenSide, sideObj, uRad, calyxList, hubUnity, m4StoneCount, m4StoneCount);
            }
            return true;
        }

        private int HideDuplicateLoaderStones(PatientModelLoader m4, string chosenSide, out int m4StoneCount)
        {
            var ownedStoneIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            StoneInfo[] m4Infos = m4.GetComponentsInChildren<StoneInfo>(true);
            m4StoneCount = m4Infos.Length;
            for (int i = 0; i < m4Infos.Length; i++)
            {
                if (!string.IsNullOrEmpty(m4Infos[i].stoneId))
                {
                    ownedStoneIds.Add(m4Infos[i].stoneId);
                }
            }

            int hidden = 0;
            IReadOnlyDictionary<string, GameObject> roots = packageLoader != null ? packageLoader.LoadedStructureRoots : null;
            StructureEntry[] entries = packageLoader != null && packageLoader.Metadata != null ? packageLoader.Metadata.structures : null;
            if (roots == null || entries == null)
            {
                return 0;
            }

            for (int i = 0; i < entries.Length; i++)
            {
                StructureEntry entry = entries[i];
                if (entry == null || !string.Equals(entry.type, "stone", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool ownedByM4 = !string.IsNullOrEmpty(entry.id) && ownedStoneIds.Contains(entry.id);
                bool sameSide = string.Equals(entry.side, chosenSide, StringComparison.OrdinalIgnoreCase);
                if ((ownedByM4 || sameSide) && !string.IsNullOrEmpty(entry.id) && roots.TryGetValue(entry.id, out GameObject dupRoot) && dupRoot != null)
                {
                    if (dupRoot.activeSelf)
                    {
                        dupRoot.SetActive(false);
                        hidden++;
                    }
                }
            }
            return hidden;
        }

        private ScopeController ActivateAndConfigureScope(PathNetwork network)
        {
            if (sceneScope == null)
            {
                sceneScope = FindFirstObjectByType<ScopeController>(FindObjectsInactive.Include);
            }

            ScopeController sc = sceneScope;
            if (sc == null)
            {
                var scopeGo = new GameObject("Scope");
                scopeGo.transform.SetParent(builtContainer.transform, false);
                sc = scopeGo.AddComponent<ScopeController>();
                scopeGo.AddComponent<LaserMachine>();
                scopeGo.AddComponent<LaserStoneBridge>();
                scopeGo.AddComponent<BasketController>();
            }
            else
            {
                // Ensure required simulation components exist even on an older pre-placed scope.
                if (sc.GetComponent<LaserMachine>() == null) sc.gameObject.AddComponent<LaserMachine>();
                if (sc.GetComponent<LaserStoneBridge>() == null) sc.gameObject.AddComponent<LaserStoneBridge>();
                if (sc.GetComponent<BasketController>() == null) sc.gameObject.AddComponent<BasketController>();
            }

            sc.network = network;
            sc.path = network != null ? network.trunk : null;
            sc.collisionMask = LayerMask.GetMask("Anatomy", "Stone");
            sc.showDebugHud = false;

            LaserMachine laser = sc.GetComponent<LaserMachine>();
            if (laser != null)
            {
                laser.scope = sc;
                laser.showPanel = false;
            }
            LaserStoneBridge bridge = sc.GetComponent<LaserStoneBridge>();
            if (bridge != null)
            {
                bridge.laser = laser;
            }
            BasketController basket = sc.GetComponent<BasketController>();
            if (basket != null)
            {
                basket.scope = sc;
                basket.laser = laser;
                basket.showPanel = false;
            }

            if (!sc.gameObject.activeSelf)
            {
                sc.gameObject.SetActive(true);
            }
            return sc;
        }

        private static Canvas FindPrimarySceneCanvas()
        {
            Canvas[] all = FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].name != "EndoscopePreviewCanvas")
                {
                    return all[i];
                }
            }
            return all.Length > 0 ? all[0] : null;
        }

        private static TMP_Text CreateOverlayBanner(
            Transform canvasTransform,
            string name,
            string text,
            Color textColor,
            Vector2 anchorMin,
            Vector2 anchorMax)
        {
            var panelGo = new GameObject(name, typeof(RectTransform), typeof(Image));
            panelGo.transform.SetParent(canvasTransform, false);
            RectTransform rt = panelGo.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            Image bg = panelGo.GetComponent<Image>();
            bg.color = new Color(0.039f, 0.067f, 0.157f, 0.88f);
            bg.raycastTarget = false;

            var txtGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            txtGo.transform.SetParent(panelGo.transform, false);
            RectTransform txtRt = txtGo.GetComponent<RectTransform>();
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = new Vector2(10f, 2f);
            txtRt.offsetMax = new Vector2(-10f, -2f);

            TMP_Text tmp = txtGo.GetComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.fontSize = 22f;
            tmp.enableAutoSizing = false;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = textColor;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            return tmp;
        }

        private void SetPlaceholderVisible(bool visible)
        {
            if (placeholderBannerText != null)
            {
                if (visible && placeholderBannerText.text != GenericPlaceholderText)
                {
                    placeholderBannerText.text = GenericPlaceholderText;
                }
                Transform owner = placeholderBannerText.transform.parent != null && placeholderBannerText.transform.parent.name == "GenericPlaceholderBanner"
                    ? placeholderBannerText.transform.parent
                    : placeholderBannerText.transform;
                owner.gameObject.SetActive(visible);
            }
        }

        private static void SetLayerRecursively(GameObject root, int layer)
        {
            root.layer = layer;
            Transform t = root.transform;
            for (int i = 0; i < t.childCount; i++)
            {
                SetLayerRecursively(t.GetChild(i).gameObject, layer);
            }
        }

        private void ClearBuiltAnatomy()
        {
            if (sceneScope != null && builtScope == sceneScope && sceneScope.gameObject.activeSelf)
            {
                sceneScope.gameObject.SetActive(false);
            }
            if (builtContainer != null)
            {
                Destroy(builtContainer);
                builtContainer = null;
            }
            builtNetwork = null;
            builtScope = null;
            builtMember4Loader = null;

            for (int i = 0; i < runtimeMeshes.Count; i++)
            {
                if (runtimeMeshes[i] != null)
                {
                    Destroy(runtimeMeshes[i]);
                }
            }
            runtimeMeshes.Clear();

            SetControlsHintVisible(false);
        }
    }
}
