using System.Collections.Generic;
using System.Diagnostics;
using SurgiTwin.Surgical;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SurgiTwin.Visualization
{
    /// <summary>
    /// L5 display-only realism processor for loaded kidneys, tumours, and cysts:
    ///   - Taubin smooths display meshes at load without touching physics colliders,
    ///   - Applies warm red-brown translucent #B5503F shader to kidneys (opacity synced with UI slider),
    ///   - Applies pale yellow translucency to tumours and light blue translucency to cysts
    ///     with draw order keeping inner stones/lumen visible through the kidney.
    /// </summary>
    public class StructureAppearance : MonoBehaviour
    {
        [Header("Dependencies")]
        [SerializeField] private StructureRegistry registry;
        [SerializeField] private Material kidneyMaterial;
        [SerializeField] private SimulationControlPanel controlPanel;

        [Header("L5 Display Realism")]
        public bool smoothDisplayMeshes = true;
        [Range(0.05f, 1f)] [SerializeField] private float defaultKidneyOpacity = 0.40f;

        private readonly HashSet<SelectableStructure> styled = new HashSet<SelectableStructure>();
        private readonly List<MeshFilter> filterBuffer = new List<MeshFilter>();
        private readonly List<Renderer> rendererBuffer = new List<Renderer>();
        private readonly List<Mesh> ownedDisplayMeshes = new List<Mesh>();

        private Material runtimeKidneyMat;
        private Material runtimeTumorMat;
        private Material runtimeCystMat;
        private float currentKidneyOpacity = 0.40f;

        private void Awake()
        {
            currentKidneyOpacity = defaultKidneyOpacity;
            ResolvePanel();
        }

        private void OnEnable()
        {
            ResolvePanel();
            if (registry != null)
            {
                registry.StructuresChanged += Apply;
            }
            if (controlPanel != null)
            {
                currentKidneyOpacity = controlPanel.KidneyOpacity;
                controlPanel.KidneyOpacityChanged += HandleKidneyOpacityChanged;
            }
            Apply();
        }

        private void OnDisable()
        {
            if (registry != null)
            {
                registry.StructuresChanged -= Apply;
            }
            if (controlPanel != null)
            {
                controlPanel.KidneyOpacityChanged -= HandleKidneyOpacityChanged;
            }
        }

        private void OnDestroy()
        {
            for (int i = 0; i < ownedDisplayMeshes.Count; i++)
            {
                if (ownedDisplayMeshes[i] != null) Destroy(ownedDisplayMeshes[i]);
            }
            ownedDisplayMeshes.Clear();

            if (runtimeKidneyMat != null) Destroy(runtimeKidneyMat);
            if (runtimeTumorMat != null) Destroy(runtimeTumorMat);
            if (runtimeCystMat != null) Destroy(runtimeCystMat);
        }

        private void ResolvePanel()
        {
            if (controlPanel == null)
            {
                controlPanel = FindFirstObjectByType<SimulationControlPanel>(FindObjectsInactive.Include);
            }
        }

        private void HandleKidneyOpacityChanged(float alpha)
        {
            currentKidneyOpacity = Mathf.Clamp(alpha, 0.05f, 1f);
            if (runtimeKidneyMat != null)
            {
                if (runtimeKidneyMat.HasProperty("_Opacity"))
                {
                    runtimeKidneyMat.SetFloat("_Opacity", currentKidneyOpacity);
                }
                if (runtimeKidneyMat.HasProperty("_BaseColor"))
                {
                    Color c = runtimeKidneyMat.GetColor("_BaseColor");
                    c.a = currentKidneyOpacity;
                    runtimeKidneyMat.SetColor("_BaseColor", c);
                }
            }
        }

        private void EnsureMaterials()
        {
            Shader custom = Shader.Find("SurgiTwin/URPKidneyTranslucent");
            Shader fallback = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

            if (runtimeKidneyMat == null)
            {
                if (custom != null)
                {
                    runtimeKidneyMat = new Material(custom) { name = "RuntimeKidneyL5_Mat" };
                    runtimeKidneyMat.SetColor("_BaseColor", new Color(0.7098f, 0.3137f, 0.2471f, 1f)); // #B5503F
                    runtimeKidneyMat.SetFloat("_Opacity", currentKidneyOpacity);
                    runtimeKidneyMat.SetFloat("_Smoothness", 0.22f);
                    runtimeKidneyMat.SetColor("_RimColor", new Color(0.95f, 0.62f, 0.52f, 1f));
                    runtimeKidneyMat.SetFloat("_RimPower", 2.6f);
                    runtimeKidneyMat.SetFloat("_RimStrength", 0.42f);
                    runtimeKidneyMat.SetFloat("_TintVariation", 0.06f);
                    runtimeKidneyMat.renderQueue = 3010; // render after lumen/stone/cyst/tumor
                }
                else
                {
                    runtimeKidneyMat = kidneyMaterial != null ? new Material(kidneyMaterial) : new Material(fallback);
                    ConfigureUrpTransparentFallback(runtimeKidneyMat, new Color(0.7098f, 0.3137f, 0.2471f, currentKidneyOpacity), 0.22f, 3010);
                }
            }

            if (runtimeTumorMat == null)
            {
                if (custom != null)
                {
                    runtimeTumorMat = new Material(custom) { name = "RuntimeTumorL5_Mat" };
                    runtimeTumorMat.SetColor("_BaseColor", new Color(0.94f, 0.85f, 0.38f, 1f)); // pale yellow
                    runtimeTumorMat.SetFloat("_Opacity", 0.68f);
                    runtimeTumorMat.SetFloat("_Smoothness", 0.25f);
                    runtimeTumorMat.SetColor("_RimColor", new Color(1.0f, 0.94f, 0.62f, 1f));
                    runtimeTumorMat.SetFloat("_RimPower", 2.4f);
                    runtimeTumorMat.SetFloat("_RimStrength", 0.35f);
                    runtimeTumorMat.SetFloat("_TintVariation", 0.04f);
                    runtimeTumorMat.renderQueue = 2970;
                }
                else
                {
                    runtimeTumorMat = new Material(fallback) { name = "RuntimeTumorL5_Mat" };
                    ConfigureUrpTransparentFallback(runtimeTumorMat, new Color(0.94f, 0.85f, 0.38f, 0.68f), 0.25f, 2970);
                }
            }

            if (runtimeCystMat == null)
            {
                if (custom != null)
                {
                    runtimeCystMat = new Material(custom) { name = "RuntimeCystL5_Mat" };
                    runtimeCystMat.SetColor("_BaseColor", new Color(0.45f, 0.80f, 0.96f, 1f)); // light blue translucent
                    runtimeCystMat.SetFloat("_Opacity", 0.52f);
                    runtimeCystMat.SetFloat("_Smoothness", 0.32f);
                    runtimeCystMat.SetColor("_RimColor", new Color(0.75f, 0.93f, 1.0f, 1f));
                    runtimeCystMat.SetFloat("_RimPower", 2.2f);
                    runtimeCystMat.SetFloat("_RimStrength", 0.45f);
                    runtimeCystMat.SetFloat("_TintVariation", 0.03f);
                    runtimeCystMat.renderQueue = 2960;
                }
                else
                {
                    runtimeCystMat = new Material(fallback) { name = "RuntimeCystL5_Mat" };
                    ConfigureUrpTransparentFallback(runtimeCystMat, new Color(0.45f, 0.80f, 0.96f, 0.52f), 0.32f, 2960);
                }
            }
        }

        private static void ConfigureUrpTransparentFallback(Material mat, Color color, float smoothness, int renderQueue)
        {
            if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
            if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
            if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = renderQueue;
        }

        private void Apply()
        {
            if (registry == null) return;
            EnsureMaterials();

            styled.RemoveWhere(s => s == null);
            IReadOnlyList<SelectableStructure> all = registry.Structures;

            int smoothedCount = 0;
            var sw = Stopwatch.StartNew();

            for (int i = 0; i < all.Count; i++)
            {
                SelectableStructure s = all[i];
                if (s == null) continue;
                string stype = s.StructureType;
                bool isKidney = stype == "kidney";
                bool isTumor = stype == "tumor";
                bool isCyst = stype == "cyst";
                if (!isKidney && !isTumor && !isCyst) continue;
                if (!styled.Add(s)) continue;

                if (smoothDisplayMeshes)
                {
                    filterBuffer.Clear();
                    s.GetComponentsInChildren(true, filterBuffer);
                    for (int f = 0; f < filterBuffer.Count; f++)
                    {
                        MeshFilter mf = filterBuffer[f];
                        if (mf == null || mf.sharedMesh == null) continue;
                        if (mf.sharedMesh.name != null && mf.sharedMesh.name.EndsWith("_SmoothedDisplay")) continue;

                        Mesh smoothed = TaubinDisplaySmoother.CreateSmoothedDisplayMesh(
                            mf.sharedMesh,
                            TaubinDisplaySmoother.DefaultLambda,
                            TaubinDisplaySmoother.DefaultMu,
                            TaubinDisplaySmoother.DefaultIterations);
                        if (smoothed != null)
                        {
                            ownedDisplayMeshes.Add(smoothed);
                            mf.sharedMesh = smoothed; // display mesh only; any MeshCollider keeps its own reference
                            smoothedCount++;
                        }
                    }
                    filterBuffer.Clear();
                }

                Material targetMat = isKidney ? runtimeKidneyMat : (isTumor ? runtimeTumorMat : runtimeCystMat);
                rendererBuffer.Clear();
                s.GetComponentsInChildren(true, rendererBuffer);
                for (int r = 0; r < rendererBuffer.Count; r++)
                {
                    if (rendererBuffer[r] != null && targetMat != null)
                    {
                        rendererBuffer[r].sharedMaterial = targetMat;
                    }
                }
                rendererBuffer.Clear();
            }

            sw.Stop();
            if (smoothedCount > 0)
            {
                Debug.Log($"[StructureAppearance] Taubin smoothed {smoothedCount} display meshes in {sw.Elapsed.TotalMilliseconds:F1} ms.");
            }
        }
    }
}
