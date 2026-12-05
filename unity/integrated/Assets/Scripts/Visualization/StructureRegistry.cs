using System;
using System.Collections.Generic;
using SurgiTwin.Integration;
using UnityEngine;

namespace SurgiTwin.Visualization
{
    /// <summary>
    /// Tracks runtime-loaded anatomical structures, registers selection metadata and
    /// selection-only colliders, and exposes a visibility API.
    /// </summary>
    public class StructureRegistry : MonoBehaviour
    {
        private const string LoadedPrefix = "LOADED_";

        [Tooltip("Runtime GLB loader whose instantiated models are registered automatically.")]
        [SerializeField] private ModelLoader modelLoader;

        private readonly List<SelectableStructure> structures = new List<SelectableStructure>();
        private readonly List<Renderer> reusableRenderers = new List<Renderer>();
        private readonly Dictionary<SelectableStructure, List<Collider>> selectionColliders =
            new Dictionary<SelectableStructure, List<Collider>>();
        private readonly List<SelectableStructure> staleColliderKeys = new List<SelectableStructure>();

        /// <summary>
        /// Currently active structures tracked by this registry.
        /// </summary>
        public IReadOnlyList<SelectableStructure> Structures
        {
            get
            {
                PruneInvalidEntries();
                return structures;
            }
        }

        /// <summary>
        /// Invoked when structures are registered, cleared, or destroyed.
        /// </summary>
        public event Action StructuresChanged;

        /// <summary>
        /// Invoked when a structure's visibility is changed via <see cref="SetVisible"/> or <see cref="ShowAll"/>.
        /// </summary>
        public event Action<SelectableStructure, bool> VisibilityChanged;

        private void OnEnable()
        {
            if (modelLoader != null)
            {
                modelLoader.OnModelInstantiated += HandleModelInstantiated;
            }
        }

        private void OnDisable()
        {
            if (modelLoader != null)
            {
                modelLoader.OnModelInstantiated -= HandleModelInstantiated;
            }
        }

        private void Update()
        {
            PruneInvalidEntries();
        }

        /// <summary>
        /// Returns whether the given structure currently has any enabled Renderers.
        /// </summary>
        public bool IsVisible(SelectableStructure s)
        {
            if (s == null)
            {
                return false;
            }

            reusableRenderers.Clear();
            s.GetComponentsInChildren(true, reusableRenderers);
            bool anyEnabled = false;
            for (int i = 0; i < reusableRenderers.Count; i++)
            {
                Renderer targetRenderer = reusableRenderers[i];
                if (targetRenderer != null && targetRenderer.enabled)
                {
                    anyEnabled = true;
                    break;
                }
            }
            reusableRenderers.Clear();
            return anyEnabled;
        }

        /// <summary>
        /// Toggles all Renderers and registry-managed selection colliders belonging to the given structure.
        /// </summary>
        public void SetVisible(SelectableStructure structure, bool visible)
        {
            if (structure == null)
            {
                return;
            }

            reusableRenderers.Clear();
            structure.GetComponentsInChildren(true, reusableRenderers);
            for (int i = 0; i < reusableRenderers.Count; i++)
            {
                Renderer targetRenderer = reusableRenderers[i];
                if (targetRenderer != null)
                {
                    targetRenderer.enabled = visible;
                }
            }
            reusableRenderers.Clear();

            if (selectionColliders.TryGetValue(structure, out List<Collider> colliders))
            {
                for (int i = 0; i < colliders.Count; i++)
                {
                    Collider col = colliders[i];
                    if (col != null)
                    {
                        col.enabled = visible;
                    }
                }
            }

            VisibilityChanged?.Invoke(structure, visible);
        }

        /// <summary>
        /// Makes all registered structures visible by enabling their Renderers.
        /// </summary>
        public void ShowAll()
        {
            PruneInvalidEntries();
            for (int i = 0; i < structures.Count; i++)
            {
                SetVisible(structures[i], true);
            }
        }

        private void HandleModelInstantiated(GameObject root)
        {
            if (root == null)
            {
                return;
            }

            PruneInvalidEntries();

            string displayName = StripLoadedPrefix(root.name);
            string structureType = DeriveStructureType(displayName);

            if (!root.TryGetComponent(out SelectableStructure structure))
            {
                structure = root.AddComponent<SelectableStructure>();
            }
            structure.Configure(displayName, structureType);

            EnsureSelectionColliders(structure, root);

            if (!structures.Contains(structure))
            {
                structures.Add(structure);
                StructuresChanged?.Invoke();
            }
        }

        private void EnsureSelectionColliders(SelectableStructure structure, GameObject root)
        {
            // Member 4 owns simulation collision geometry; these colliders are for selection only.
            if (!selectionColliders.TryGetValue(structure, out List<Collider> trackedColliders))
            {
                trackedColliders = new List<Collider>();
                selectionColliders[structure] = trackedColliders;
            }

            reusableRenderers.Clear();
            root.GetComponentsInChildren(true, reusableRenderers);

            for (int i = 0; i < reusableRenderers.Count; i++)
            {
                Renderer targetRenderer = reusableRenderers[i];
                if (targetRenderer == null || targetRenderer.GetComponent<Collider>() != null)
                {
                    continue;
                }

                Mesh mesh = null;
                if (targetRenderer.TryGetComponent(out MeshFilter meshFilter))
                {
                    mesh = meshFilter.sharedMesh;
                }
                else if (targetRenderer is SkinnedMeshRenderer skinnedMeshRenderer)
                {
                    mesh = skinnedMeshRenderer.sharedMesh;
                }

                if (mesh != null)
                {
                    if (mesh.isReadable)
                    {
                        MeshCollider meshCollider = targetRenderer.gameObject.AddComponent<MeshCollider>();
                        meshCollider.sharedMesh = mesh;
                        trackedColliders.Add(meshCollider);
                    }
                    else
                    {
                        Debug.LogWarning(
                            $"StructureRegistry: Mesh '{mesh.name}' on '{targetRenderer.name}' is not readable; adding a selection-only BoxCollider fitted to renderer bounds instead.",
                            targetRenderer);
                        trackedColliders.Add(AddFittedBoxCollider(targetRenderer));
                    }
                }
                else
                {
                    trackedColliders.Add(AddFittedBoxCollider(targetRenderer));
                }
            }

            reusableRenderers.Clear();
        }

        private BoxCollider AddFittedBoxCollider(Renderer targetRenderer)
        {
            // Member 4 owns simulation collision geometry; these colliders are for selection only.
            BoxCollider boxCollider = targetRenderer.gameObject.AddComponent<BoxCollider>();
            Bounds localBounds = targetRenderer.localBounds;
            boxCollider.center = localBounds.center;
            boxCollider.size = localBounds.size;
            return boxCollider;
        }

        private void PruneInvalidEntries()
        {
            bool changed = false;

            for (int i = structures.Count - 1; i >= 0; i--)
            {
                SelectableStructure entry = structures[i];
                if (entry == null || !IsInLoadedRoots(entry.gameObject))
                {
                    if (!ReferenceEquals(entry, null))
                    {
                        selectionColliders.Remove(entry);
                    }
                    structures.RemoveAt(i);
                    changed = true;
                }
            }

            if (selectionColliders.Count > structures.Count)
            {
                staleColliderKeys.Clear();
                foreach (SelectableStructure key in selectionColliders.Keys)
                {
                    if (key == null || !IsInLoadedRoots(key.gameObject))
                    {
                        staleColliderKeys.Add(key);
                    }
                }

                for (int i = 0; i < staleColliderKeys.Count; i++)
                {
                    selectionColliders.Remove(staleColliderKeys[i]);
                }
                staleColliderKeys.Clear();
            }

            if (changed)
            {
                StructuresChanged?.Invoke();
            }
        }

        private bool IsInLoadedRoots(GameObject target)
        {
            if (modelLoader == null)
            {
                return true;
            }

            IReadOnlyList<GameObject> roots = modelLoader.LoadedRoots;
            for (int i = 0; i < roots.Count; i++)
            {
                if (roots[i] == target)
                {
                    return true;
                }
            }

            return false;
        }

        private string StripLoadedPrefix(string rootName)
        {
            if (string.IsNullOrEmpty(rootName))
            {
                return string.Empty;
            }

            return rootName.StartsWith(LoadedPrefix, StringComparison.Ordinal)
                ? rootName.Substring(LoadedPrefix.Length)
                : rootName;
        }

        private string DeriveStructureType(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return "unknown";
            }
             if (fileName.StartsWith("tumor", StringComparison.OrdinalIgnoreCase))
            {
                return "tumor";
            }

            if (fileName.StartsWith("cyst", StringComparison.OrdinalIgnoreCase))
            {
                return "cyst";
            }

            if (fileName.StartsWith("kidney", StringComparison.OrdinalIgnoreCase))
            {
                return "kidney";
            }

            if (fileName.StartsWith("stone", StringComparison.OrdinalIgnoreCase))
            {
                return "stone";
            }

            if (fileName.StartsWith("ureter", StringComparison.OrdinalIgnoreCase))
            {
                return "ureter";
            }

            if (fileName.StartsWith("renal_pelvis", StringComparison.OrdinalIgnoreCase))
            {
                return "renal_pelvis";
            }

            return "unknown";
        }
    }
}
