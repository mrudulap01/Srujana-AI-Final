using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SurgiTwin.Core;
using UnityEngine;

namespace SurgiTwin.Integration
{
    /// <summary>
    /// Loading lifecycle states for <see cref="PatientModelPackageLoader"/>.
    /// </summary>
    public enum PackageState
    {
        Idle,
        Loading,
        Loaded,
        Failed
    }

    /// <summary>
    /// Loads a Member-2 patient_model package (metadata.json and sequential GLB files)
    /// using <see cref="ModelLoader"/> and performs a diagnostic centroid mirror check.
    /// </summary>
    public class PatientModelPackageLoader : MonoBehaviour
    {
        private const string MetadataFileName = "metadata.json";
        private const string LoadedPrefix = "LOADED_";
        private const float MirrorWarnThresholdMm = 5f;

        [Tooltip("Existing ModelLoader used to instantiate each GLB sequentially under PatientRoot.")]
        [SerializeField] private ModelLoader modelLoader;

        [Tooltip("Package folder relative to StreamingAssets.")]
        [SerializeField] private string packageFolder = "TestModels/patient_model_TEST";

        [Tooltip("If true, automatically loads packageFolder from StreamingAssets in Start().")]
        [SerializeField] private bool loadOnStart = false;

        private readonly List<string> missingFiles = new List<string>();
        private readonly Dictionary<string, GameObject> loadedStructureRoots = new Dictionary<string, GameObject>(StringComparer.Ordinal);

        /// <summary>
        /// Absolute directory path of the most recently requested package load.
        /// </summary>
        public string LoadedFolder { get; private set; } = string.Empty;

        /// <summary>
        /// Map from structure id (e.g. kidney_right, stone_001) to instantiated root GameObject.
        /// </summary>
        public IReadOnlyDictionary<string, GameObject> LoadedStructureRoots => loadedStructureRoots;

        /// <summary>
        /// Current package loading state.
        /// </summary>
        public PackageState State { get; private set; } = PackageState.Idle;

        /// <summary>
        /// Description of the most recent fatal package error, or empty string if none.
        /// </summary>
        public string LastError { get; private set; } = string.Empty;

        /// <summary>
        /// Parsed metadata.json payload from the most recent load, or null if not loaded.
        /// </summary>
        public PatientModelPackage Metadata { get; private set; }

        /// <summary>
        /// List of missing or failed structure files recorded during the package load.
        /// </summary>
        public IReadOnlyList<string> MissingFiles => missingFiles;

        /// <summary>
        /// Invoked when package loading finishes, passing true if metadata loaded and structures were processed, false on fatal error.
        /// </summary>
        public event Action<bool> OnPackageFinished;

        private struct LoadedStructureRecord
        {
            public readonly StructureEntry Entry;
            public readonly GameObject Root;

            public LoadedStructureRecord(StructureEntry entry, GameObject root)
            {
                Entry = entry;
                Root = root;
            }
        }

        private async void Start()
        {
            if (SessionContext.HasSelection)
            {
                await LoadPackageAsync(SessionContext.ModelFolder);
                return;
            }

            if (!loadOnStart)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(packageFolder))
            {
                FailPackage("packageFolder is empty.");
                return;
            }

            string fullFolder = Path.Combine(Application.streamingAssetsPath, packageFolder);
            await LoadPackageAsync(fullFolder);
        }

        /// <summary>
        /// Reads metadata.json from the given folder, sequentially loads each structure GLB via
        /// <see cref="ModelLoader"/>, and runs the diagnostic mirror check.
        /// </summary>
        public async Task<bool> LoadPackageAsync(string absoluteFolder)
        {
            State = PackageState.Loading;
            LastError = string.Empty;
            Metadata = null;
            LoadedFolder = absoluteFolder ?? string.Empty;
            loadedStructureRoots.Clear();
            missingFiles.Clear();

            if (modelLoader == null)
            {
                return FailPackage("ModelLoader reference is not assigned.");
            }

            if (string.IsNullOrWhiteSpace(absoluteFolder))
            {
                return FailPackage("Package folder path is null or empty.");
            }

            if (!Directory.Exists(absoluteFolder))
            {
                return FailPackage($"Package folder not found: '{absoluteFolder}'.");
            }

            string metadataPath = Path.Combine(absoluteFolder, MetadataFileName);
            if (!File.Exists(metadataPath))
            {
                return FailPackage($"Missing {MetadataFileName} at '{metadataPath}'.");
            }

            try
            {
                string json = await File.ReadAllTextAsync(metadataPath);
                if (this == null)
                {
                    return false;
                }

                if (string.IsNullOrWhiteSpace(json))
                {
                    return FailPackage($"{MetadataFileName} is empty at '{metadataPath}'.");
                }

                PatientModelPackage parsed = JsonUtility.FromJson<PatientModelPackage>(json);
                if (parsed == null)
                {
                    return FailPackage($"Malformed {MetadataFileName} at '{metadataPath}'.");
                }

                Metadata = parsed;
            }
            catch (Exception ex)
            {
                return FailPackage($"Failed to read or parse {MetadataFileName} at '{metadataPath}': {ex.Message}");
            }

            List<LoadedStructureRecord> loadedStructures = new List<LoadedStructureRecord>();
            StructureEntry[] structures = Metadata.structures;

            if (structures != null)
            {
                // Load structures sequentially (one at a time) to keep peak memory usage low.
                for (int i = 0; i < structures.Length; i++)
                {
                    StructureEntry structure = structures[i];
                    if (structure == null)
                    {
                        continue;
                    }

                    string structureId = string.IsNullOrEmpty(structure.id) ? $"index_{i}" : structure.id;

                    if (string.IsNullOrWhiteSpace(structure.file))
                    {
                        string record = $"{structureId}: missing 'file' field in {MetadataFileName}";
                        missingFiles.Add(record);
                        Debug.LogWarning($"PatientModelPackageLoader: {record}", this);
                        continue;
                    }

                    string glbPath = Path.Combine(absoluteFolder, structure.file);
                    if (!File.Exists(glbPath))
                    {
                        string record = $"{structureId}: file not found at '{glbPath}'";
                        missingFiles.Add(record);
                        Debug.LogWarning($"PatientModelPackageLoader: {record}", this);
                        continue;
                    }

                    int countBefore = modelLoader.LoadedRoots.Count;
                    bool loaded = await modelLoader.LoadFromFileAsync(glbPath);
                    if (this == null)
                    {
                        return false;
                    }

                    if (!loaded)
                    {
                        string reason = string.IsNullOrEmpty(modelLoader.LastError)
                            ? "ModelLoader failed to load GLB"
                            : modelLoader.LastError;
                        string record = $"{structureId}: failed to load '{structure.file}' ({reason})";
                        missingFiles.Add(record);
                        Debug.LogWarning($"PatientModelPackageLoader: {record}", this);
                        continue;
                    }

                    GameObject loadedRoot = ResolveLoadedRoot(structureId, countBefore);
                    if (loadedRoot != null)
                    {
                        loadedStructureRoots[structureId] = loadedRoot;
                    }
                    loadedStructures.Add(new LoadedStructureRecord(structure, loadedRoot));
                }
            }

            RunMirrorCheck(loadedStructures);

            State = PackageState.Loaded;
            OnPackageFinished?.Invoke(true);
            return true;
        }

        private GameObject ResolveLoadedRoot(string structureId, int countBefore)
        {
            IReadOnlyList<GameObject> roots = modelLoader.LoadedRoots;
            string expectedName = $"{LoadedPrefix}{structureId}";

            for (int i = roots.Count - 1; i >= 0; i--)
            {
                GameObject candidate = roots[i];
                if (candidate != null && string.Equals(candidate.name, expectedName, StringComparison.Ordinal))
                {
                    return candidate;
                }
            }

            if (roots.Count > countBefore)
            {
                return roots[roots.Count - 1];
            }

            return null;
        }

        private void RunMirrorCheck(List<LoadedStructureRecord> loadedStructures)
        {
            // The GLB convention is Member 2's (see their coordinate doc); no conversion is applied here.
            // This check is strictly diagnostic and must never modify any transform.
            int checkedCount = 0;
            int passCount = 0;
            int warnCount = 0;

            for (int i = 0; i < loadedStructures.Count; i++)
            {
                StructureEntry entry = loadedStructures[i].Entry;
                GameObject root = loadedStructures[i].Root;
                string structureId = string.IsNullOrEmpty(entry.id) ? $"index_{i}" : entry.id;

                if (root == null)
                {
                    warnCount++;
                    Debug.LogWarning($"[MirrorCheck] {structureId}: LOADED_{structureId} root not found, WARN", this);
                    continue;
                }

                Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length == 0)
                {
                    warnCount++;
                    Debug.LogWarning($"[MirrorCheck] {structureId}: no Renderers found under '{root.name}', WARN", root);
                    continue;
                }

                if (entry.measurements == null || entry.measurements.centroid_unity_m == null || entry.measurements.centroid_unity_m.Length < 3)
                {
                    warnCount++;
                    Debug.LogWarning($"[MirrorCheck] {structureId}: metadata measurements.centroid_unity_m missing, WARN", root);
                    continue;
                }

                Bounds combinedBounds = renderers[0].bounds;
                for (int r = 1; r < renderers.Length; r++)
                {
                    combinedBounds.Encapsulate(renderers[r].bounds);
                }

                Vector3 boundsCentre = combinedBounds.center;
                float[] centroid = entry.measurements.centroid_unity_m;
                Vector3 metadataCentre = new Vector3(centroid[0], centroid[1], centroid[2]);

                float distanceMm = Vector3.Distance(boundsCentre, metadataCentre) * 1000f;
                bool isWarn = distanceMm > MirrorWarnThresholdMm;
                string verdict = isWarn ? "WARN" : "PASS";

                checkedCount++;
                if (isWarn)
                {
                    warnCount++;
                }
                else
                {
                    passCount++;
                }

                string line =
                    $"[MirrorCheck] {structureId}: bounds centre ({boundsCentre.x:F4},{boundsCentre.y:F4},{boundsCentre.z:F4}) m vs metadata ({metadataCentre.x:F4},{metadataCentre.y:F4},{metadataCentre.z:F4}) m, distance = {distanceMm:F2} mm, {verdict}";

                if (isWarn)
                {
                    Debug.LogWarning(line, root);
                }
                else
                {
                    Debug.Log(line, root);
                }
            }

            Debug.Log($"[MirrorCheck] Summary: {checkedCount} checked, {passCount} PASS, {warnCount} WARN.", this);
        }

        private bool FailPackage(string message)
        {
            State = PackageState.Failed;
            LastError = message;
            Debug.LogError($"PatientModelPackageLoader: {message}", this);
            OnPackageFinished?.Invoke(false);
            return false;
        }
    }
}
