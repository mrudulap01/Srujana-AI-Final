using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using GLTFast;
using UnityEngine;

namespace SurgiTwin.Integration
{
    /// <summary>
    /// Loading lifecycle states for <see cref="ModelLoader"/>.
    /// </summary>
    public enum LoadState
    {
        Idle,
        Loading,
        Loaded,
        Failed
    }

    /// <summary>
    /// Loads GLB anatomical models at runtime via glTFast under a configured parent transform.
    /// </summary>
    public class ModelLoader : MonoBehaviour
    {
        private const string LoadedPrefix = "LOADED_";

        [Tooltip("Parent transform (PatientRoot) under which loaded GLB model roots are instantiated.")]
        [SerializeField] private Transform patientRoot;

        [Tooltip("Optional orientation config applied to each loaded model root.")]
        [SerializeField] private ModelOrientationConfig orientationConfig;

        [Header("Development Test Only (Not Patient Data)")]
        [Tooltip("Development test only, not patient data: relative path under StreamingAssets (e.g. TestModels/TEST_Box.glb).")]
        [SerializeField] private string testRelativePath = "TestModels/TEST_Box.glb";

        [Tooltip("Development test only, not patient data: if true, loads testRelativePath from StreamingAssets in Start().")]
        [SerializeField] private bool loadOnStart = false;

        private readonly List<GameObject> loadedRoots = new List<GameObject>();
        private readonly List<GltfImport> activeImports = new List<GltfImport>();

        /// <summary>
        /// Current loading state of the loader.
        /// </summary>
        public LoadState State { get; private set; } = LoadState.Idle;

        /// <summary>
        /// Description of the most recent load failure, or empty string if none.
        /// </summary>
        public string LastError { get; private set; } = string.Empty;

        /// <summary>
        /// Read-only list of root GameObjects currently loaded by this loader.
        /// </summary>
        public IReadOnlyList<GameObject> LoadedRoots => loadedRoots;

        /// <summary>
        /// Invoked immediately after a GLB model is instantiated and oriented, before <see cref="OnLoadFinished"/>.
        /// </summary>
        public event Action<GameObject> OnModelInstantiated;

        /// <summary>
        /// Invoked when a load operation completes, passing true on success and false on failure.
        /// </summary>
        public event Action<bool> OnLoadFinished;

        private async void Start()
        {
            if (!loadOnStart)
            {
                return;
            }

            // Development test only, not patient data.
            if (string.IsNullOrWhiteSpace(testRelativePath))
            {
                FailLoad("Development test failed: testRelativePath is empty.");
                return;
            }

            string fullPath = Path.Combine(Application.streamingAssetsPath, testRelativePath);
            await LoadFromFileAsync(fullPath);
        }

        private void OnDestroy()
        {
            DisposeActiveImports();
            loadedRoots.Clear();
        }

        /// <summary>
        /// Reads a GLB file from disk, loads it via glTFast, instantiates it under the configured parent,
        /// applies any <see cref="ModelOrientationConfig"/>, and logs combined renderer bounds size in metres.
        /// </summary>
        public async Task<bool> LoadFromFileAsync(string absolutePath)
        {
            State = LoadState.Loading;
            LastError = string.Empty;

            if (string.IsNullOrWhiteSpace(absolutePath))
            {
                return FailLoad("Cannot load GLB: path is null or empty.");
            }

            if (!File.Exists(absolutePath))
            {
                return FailLoad($"GLB file not found: '{absolutePath}'.");
            }

            GltfImport gltf = null;
            GameObject modelRoot = null;
            bool registered = false;

            try
            {
                byte[] glbData = await File.ReadAllBytesAsync(absolutePath);
                if (this == null)
                {
                    return false;
                }

                if (glbData == null || glbData.Length == 0)
                {
                    return FailLoad($"GLB file is empty: '{absolutePath}'.");
                }

                gltf = new GltfImport();
                Uri sourceUri = Uri.TryCreate(Path.GetFullPath(absolutePath), UriKind.Absolute, out Uri parsedUri)
                    ? parsedUri
                    : null;

                bool loaded = await gltf.Load(glbData, sourceUri);
                if (this == null)
                {
                    gltf.Dispose();
                    return false;
                }

                if (!loaded)
                {
                    gltf.Dispose();
                    return FailLoad($"glTFast failed to parse GLB binary: '{absolutePath}'.");
                }

                string baseName = Path.GetFileNameWithoutExtension(absolutePath);
                string rootName = string.IsNullOrEmpty(baseName) ? $"{LoadedPrefix}Model" : $"{LoadedPrefix}{baseName}";

                modelRoot = new GameObject(rootName);
                if (patientRoot != null)
                {
                    modelRoot.transform.SetParent(patientRoot, false);
                }

                bool instantiated = await gltf.InstantiateMainSceneAsync(modelRoot.transform);
                if (this == null)
                {
                    Destroy(modelRoot);
                    gltf.Dispose();
                    return false;
                }

                if (!instantiated)
                {
                    Destroy(modelRoot);
                    gltf.Dispose();
                    return FailLoad($"glTFast failed to instantiate main scene for '{absolutePath}'.");
                }

                if (orientationConfig != null)
                {
                    orientationConfig.Apply(modelRoot.transform);
                }

                loadedRoots.Add(modelRoot);
                activeImports.Add(gltf);
                registered = true;

                LogCombinedBoundsSize(modelRoot);

                State = LoadState.Loaded;
                OnModelInstantiated?.Invoke(modelRoot);
                OnLoadFinished?.Invoke(true);
                return true;
            }
            catch (Exception ex)
            {
                if (!registered)
                {
                    if (modelRoot != null)
                    {
                        Destroy(modelRoot);
                    }

                    gltf?.Dispose();
                }

                return FailLoad($"Exception while loading GLB '{absolutePath}': {ex.Message}");
            }
        }

        /// <summary>
        /// Destroys all previously loaded model children and disposes associated glTFast import resources.
        /// </summary>
        public void Clear()
        {
            for (int i = 0; i < loadedRoots.Count; i++)
            {
                GameObject root = loadedRoots[i];
                if (root != null)
                {
                    root.transform.SetParent(null);
                    Destroy(root);
                }
            }
            loadedRoots.Clear();

            if (patientRoot != null)
            {
                for (int i = patientRoot.childCount - 1; i >= 0; i--)
                {
                    Transform child = patientRoot.GetChild(i);
                    if (child.name.StartsWith(LoadedPrefix, StringComparison.Ordinal))
                    {
                        child.SetParent(null);
                        Destroy(child.gameObject);
                    }
                }
            }

            DisposeActiveImports();

            State = LoadState.Idle;
            LastError = string.Empty;
        }

        private void LogCombinedBoundsSize(GameObject modelRoot)
        {
            Renderer[] renderers = modelRoot.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
            {
                Debug.Log($"ModelLoader: Loaded '{modelRoot.name}' with no Renderers.", modelRoot);
                return;
            }

            Bounds combinedBounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
            {
                combinedBounds.Encapsulate(renderers[i].bounds);
            }

            Vector3 size = combinedBounds.size;
            Debug.Log(
                $"ModelLoader: Loaded '{modelRoot.name}' combined bounds size = ({size.x:F4}, {size.y:F4}, {size.z:F4}) m.",
                modelRoot);
        }

        private bool FailLoad(string message)
        {
            State = LoadState.Failed;
            LastError = message;
            Debug.LogError($"ModelLoader: {message}", this);
            OnLoadFinished?.Invoke(false);
            return false;
        }

        private void DisposeActiveImports()
        {
            for (int i = 0; i < activeImports.Count; i++)
            {
                activeImports[i]?.Dispose();
            }
            activeImports.Clear();
        }
    }
}
