using System.Collections.Generic;
using UnityEngine;
using SurgiTwin.Simulation.Navigation;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace SurgiTwin.Simulation.Core
{
    /// <summary>
    /// Builds a simple FAKE kidney collecting system for testing:
    /// ureter + renal pelvis + 3 calyces + 1 stone.
    /// Walls face INWARD, so you see the inside surface (like looking into a pipe).
    /// All sizes are in metres (1 Unity unit = 1 metre).
    /// Use: Inspector -> three dots on this component -> Build Anatomy.
    /// </summary>
    public class TestAnatomyBuilder : MonoBehaviour
    {
        [Header("Sizes (metres)")]
        public float ureterRadius = 0.0035f;   // 7 mm lumen
        public float pelvisRadius = 0.014f;
        public float calyxRadius = 0.005f;
        public float stoneDiameter = 0.006f;   // 6 mm stone

        [Header("Stone placement")]
        [Range(0, 2)] public int stoneCalyxIndex = 2;   // 0 upper, 1 middle, 2 lower

        [Header("Mesh quality")]
        public int tubeSides = 24;
        public int samplesPerSegment = 8;
        public int sphereSegments = 96;
        public int sphereRings = 64;

        const float Overlap = 0.0015f;
        const float HolePadDegrees = 2f;

        struct Opening
        {
            public Vector3 dir;
            public float radius;
            public Opening(Vector3 d, float r) { dir = d; radius = r; }
        }

        static readonly Vector3[] CalyxDirs =
        {
            new Vector3(0.45f, 0.85f, 0.20f).normalized,   // upper
            new Vector3(0.95f, 0.10f, -0.25f).normalized,  // middle
            new Vector3(0.75f, -0.60f, 0.15f).normalized   // lower
        };
        static readonly string[] CalyxNames = { "Calyx_Upper", "Calyx_Middle", "Calyx_Lower" };

        // ------------------------------------------------------------------
        [ContextMenu("Build Anatomy")]
        public void Build()
        {
            Clear();

            int anatomyLayer = LayerMask.NameToLayer("Anatomy");
            int stoneLayer = LayerMask.NameToLayer("Stone");
            if (anatomyLayer < 0 || stoneLayer < 0)
                Debug.LogWarning("Layers 'Anatomy' and/or 'Stone' not found. Create them in Project Settings > Tags and Layers, then Build again.");
            anatomyLayer = Mathf.Max(anatomyLayer, 0);
            stoneLayer = Mathf.Max(stoneLayer, 0);

            Material wallMat = GetMaterial("Anatomy_Wall", new Color(0.85f, 0.45f, 0.40f));
            Material stoneMat = GetMaterial("Stone_Mat", new Color(0.92f, 0.88f, 0.55f));

            // ---------- Ureter (bottom = bladder end, top = kidney) ----------
            var ureterPts = new List<Vector3>
            {
                new Vector3(0.000f, 0.000f, 0.000f),
                new Vector3(0.004f, 0.030f, 0.003f),
                new Vector3(0.010f, 0.070f, -0.004f),
                new Vector3(0.004f, 0.110f, 0.006f),
                new Vector3(-0.008f, 0.150f, 0.002f),
                new Vector3(-0.006f, 0.190f, -0.004f),
                new Vector3(0.000f, 0.205f, 0.000f),
                new Vector3(0.000f, 0.220f, 0.000f)
            };
            float r = ureterRadius;
            var ureterRadii = new List<float> { r, r, 0.8f * r, r, 0.9f * r, r, r, r };
            Vector3 ureterEnd = ureterPts[ureterPts.Count - 1];

            // ---------- Renal pelvis (sphere with holes for ureter + calyces) ----------
            float ureterHoleCos = Mathf.Cos(Mathf.Asin(ureterRadius / pelvisRadius));
            Vector3 pelvisCenter = ureterEnd + Vector3.up * (pelvisRadius * ureterHoleCos - Overlap);

            var openings = new List<Opening> { new Opening(Vector3.down, ureterRadius) };
            for (int i = 0; i < 3; i++) openings.Add(new Opening(CalyxDirs[i], calyxRadius));

            // ---------- Centerline for the scope (added in Step 3) ----------
            var centerline = GetComponent<CenterlinePath>();
            if (centerline == null) centerline = gameObject.AddComponent<CenterlinePath>();
            var scopePath = new List<Vector3>(ureterPts) { pelvisCenter };
            centerline.SetLocalPoints(scopePath);
            // ---------- Path network: main path + one path per calyx (added in Step 5) ----------
            var network = GetComponent<PathNetwork>();
            if (network == null) network = gameObject.AddComponent<PathNetwork>();
            network.trunk = centerline;
            network.branches = new List<CenterlinePath>();
            network.branchNames = new List<string>();
            network.junctionIndex = ureterPts.Count;      // index of the pelvis centre point
#if UNITY_EDITOR
            EditorUtility.SetDirty(network);
#endif
#if UNITY_EDITOR
            EditorUtility.SetDirty(centerline);
#endif

            MakePart("Ureter", BuildTube(ureterPts, ureterRadii, "Ureter"), wallMat, anatomyLayer, Vector3.zero);
            MakePart("RenalPelvis", SaveMesh(BuildHoledSphere(pelvisRadius, openings), "RenalPelvis"),
                     wallMat, anatomyLayer, pelvisCenter);

            // ---------- Calyces ----------
            float calyxCos = Mathf.Cos(Mathf.Asin(calyxRadius / pelvisRadius));
            float[] offsets = { 0f, 0.006f, 0.014f, 0.020f, 0.024f };
            float[] mult = { 1f, 1f, 1.3f, 1.1f, 0.08f };   // last one closes the tip
            Vector3 stonePos = Vector3.zero;

            for (int i = 0; i < 3; i++)
            {
                Vector3 dir = CalyxDirs[i];
                Vector3 start = pelvisCenter + dir * (pelvisRadius * calyxCos - Overlap);
                var pts = new List<Vector3>();
                var rad = new List<float>();
                for (int k = 0; k < offsets.Length; k++)
                {
                    pts.Add(start + dir * offsets[k]);
                    rad.Add(calyxRadius * mult[k]);
                }
                MakePart(CalyxNames[i], BuildTube(pts, rad, CalyxNames[i]), wallMat, anatomyLayer, Vector3.zero);

                // ---------- Branch path: ureter -> pelvis centre -> this calyx (added in Step 5) ----------
                var branchPts = new List<Vector3>(scopePath);
                branchPts.AddRange(pts);
                var branchGo = new GameObject("Path_" + CalyxNames[i]);
                branchGo.transform.SetParent(transform, false);
                var branchPath = branchGo.AddComponent<CenterlinePath>();
                branchPath.SetLocalPoints(branchPts);
                network.branches.Add(branchPath);
                network.branchNames.Add(CalyxNames[i].Replace("Calyx_", ""));

                if (i == stoneCalyxIndex)
                    stonePos = start + dir * 0.014f + Vector3.down * 0.0015f;
            }

            // ---------- Stone ----------
            GameObject stone = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            stone.name = "Stone_001";
            stone.transform.SetParent(transform, false);
            stone.transform.localPosition = stonePos;
            stone.transform.localScale = Vector3.one * stoneDiameter;
            stone.layer = stoneLayer;
            stone.GetComponent<MeshRenderer>().sharedMaterial = stoneMat;

            Debug.Log("Test anatomy built. Select TestAnatomy in the Hierarchy and press F in the Scene view.");
        }

        [ContextMenu("Clear Anatomy")]
        public void Clear()
        {
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                GameObject child = transform.GetChild(i).gameObject;
                if (Application.isPlaying) Destroy(child);
                else DestroyImmediate(child);
            }
        }

        // ------------------------------------------------------------------
        GameObject MakePart(string partName, Mesh mesh, Material mat, int layer, Vector3 localPos)
        {
            var go = new GameObject(partName);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            go.layer = layer;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            go.AddComponent<MeshCollider>().sharedMesh = mesh;
            return go;
        }

        Mesh BuildTube(List<Vector3> ctrl, List<float> ctrlR, string meshName)
        {
            var path = new List<Vector3>();
            var radii = new List<float>();
            SamplePath(ctrl, ctrlR, samplesPerSegment, path, radii);

            int n = path.Count;
            int sides = Mathf.Max(8, tubeSides);
            var verts = new Vector3[n * sides];

            Vector3 tangent = (path[1] - path[0]).normalized;
            Vector3 normal = Vector3.Cross(tangent, Vector3.up);
            if (normal.sqrMagnitude < 1e-6f) normal = Vector3.Cross(tangent, Vector3.right);
            normal.Normalize();

            for (int i = 0; i < n; i++)
            {
                Vector3 t;
                if (i == 0) t = path[1] - path[0];
                else if (i == n - 1) t = path[n - 1] - path[n - 2];
                else t = path[i + 1] - path[i - 1];
                t.Normalize();

                normal = (normal - Vector3.Dot(normal, t) * t).normalized;   // parallel transport
                Vector3 binormal = Vector3.Cross(t, normal);

                for (int j = 0; j < sides; j++)
                {
                    float a = (float)j / sides * Mathf.PI * 2f;
                    Vector3 dir = Mathf.Cos(a) * normal + Mathf.Sin(a) * binormal;
                    verts[i * sides + j] = path[i] + dir * radii[i];
                }
            }

            var tris = new List<int>();
            for (int i = 0; i < n - 1; i++)
            {
                for (int j = 0; j < sides; j++)
                {
                    int a = i * sides + j;
                    int b = i * sides + (j + 1) % sides;
                    int c = (i + 1) * sides + j;
                    int d = (i + 1) * sides + (j + 1) % sides;
                    // inward-facing winding
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(b); tris.Add(c); tris.Add(d);
                }
            }

            var mesh = new Mesh { name = meshName };
            if (verts.Length > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return SaveMesh(mesh, meshName);
        }

        Mesh BuildHoledSphere(float radius, List<Opening> openings)
        {
            int S = Mathf.Max(16, sphereSegments);
            int L = Mathf.Max(8, sphereRings);
            int stride = S + 1;

            var verts = new Vector3[stride * (L + 1)];
            var dirs = new Vector3[verts.Length];
            for (int lat = 0; lat <= L; lat++)
            {
                float th = Mathf.PI * lat / L;
                for (int lon = 0; lon <= S; lon++)
                {
                    float ph = 2f * Mathf.PI * lon / S;
                    Vector3 d = new Vector3(Mathf.Sin(th) * Mathf.Cos(ph), Mathf.Cos(th), Mathf.Sin(th) * Mathf.Sin(ph));
                    dirs[lat * stride + lon] = d;
                    verts[lat * stride + lon] = d * radius;
                }
            }

            var tris = new List<int>();

            void TryAdd(int a, int b, int c)
            {
                Vector3 centre = (dirs[a] + dirs[b] + dirs[c]).normalized;
                foreach (Opening o in openings)
                {
                    float holeAngle = Mathf.Asin(Mathf.Min(o.radius / radius, 0.95f)) * Mathf.Rad2Deg + HolePadDegrees;
                    if (Vector3.Angle(centre, o.dir) < holeAngle) return;   // skip = hole
                }
                tris.Add(a); tris.Add(b); tris.Add(c);
            }

            for (int lat = 0; lat < L; lat++)
            {
                for (int lon = 0; lon < S; lon++)
                {
                    int i0 = lat * stride + lon;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    // inward-facing winding
                    TryAdd(i0, i2, i1);
                    TryAdd(i1, i2, i3);
                }
            }

            var mesh = new Mesh { name = "RenalPelvis" };
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        static void SamplePath(List<Vector3> c, List<float> cr, int spp, List<Vector3> path, List<float> radii)
        {
            spp = Mathf.Max(2, spp);
            for (int i = 0; i < c.Count - 1; i++)
            {
                Vector3 p0 = c[Mathf.Max(i - 1, 0)];
                Vector3 p1 = c[i];
                Vector3 p2 = c[i + 1];
                Vector3 p3 = c[Mathf.Min(i + 2, c.Count - 1)];
                for (int s = 0; s < spp; s++)
                {
                    float t = (float)s / spp;
                    path.Add(CatmullRom(p0, p1, p2, p3, t));
                    radii.Add(Mathf.Lerp(cr[i], cr[i + 1], Mathf.SmoothStep(0f, 1f, t)));
                }
            }
            path.Add(c[c.Count - 1]);
            radii.Add(cr[cr.Count - 1]);
        }

        static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * ((2f * p1) + (-p0 + p2) * t
                         + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2
                         + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        // ---------- asset saving (so meshes survive and prefabs work) ----------
        Mesh SaveMesh(Mesh mesh, string assetName)
        {
#if UNITY_EDITOR
            if (!AssetDatabase.IsValidFolder("Assets/Models"))
                AssetDatabase.CreateFolder("Assets", "Models");
            if (!AssetDatabase.IsValidFolder("Assets/Models/TestAnatomy"))
                AssetDatabase.CreateFolder("Assets/Models", "TestAnatomy");
            string path = "Assets/Models/TestAnatomy/" + assetName + ".asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(mesh, path);
            AssetDatabase.SaveAssets();
#endif
            return mesh;
        }

        Material GetMaterial(string matName, Color color)
        {
            Material mat = null;
#if UNITY_EDITOR
            string path = "Assets/Materials/" + matName + ".mat";
            mat = AssetDatabase.LoadAssetAtPath<Material>(path);
#endif
            if (mat == null)
            {
                mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
#if UNITY_EDITOR
                AssetDatabase.CreateAsset(mat, path);
#endif
            }
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Smoothness", 0.6f);
#if UNITY_EDITOR
            EditorUtility.SetDirty(mat);
#endif
            return mat;
        }
    }
}