using System.Collections.Generic;
using UnityEngine;

namespace SurgiTwin.Visualization
{
    /// <summary>
    /// Applies a semi-transparent material to kidney structures so inner
    /// structures (stone, tumor, cyst) stay visible. Does not modify other scripts.
    /// </summary>
    public class StructureAppearance : MonoBehaviour
    {
        [SerializeField] private StructureRegistry registry;
        [SerializeField] private Material kidneyMaterial;

        private readonly HashSet<SelectableStructure> styled = new HashSet<SelectableStructure>();
        private readonly List<Renderer> buffer = new List<Renderer>();

        private void OnEnable()
        {
            if (registry != null)
            {
                registry.StructuresChanged += Apply;
            }
            Apply();
        }

        private void OnDisable()
        {
            if (registry != null)
            {
                registry.StructuresChanged -= Apply;
            }
        }

        private void Apply()
        {
            if (registry == null || kidneyMaterial == null)
            {
                return;
            }

            styled.RemoveWhere(s => s == null);
            IReadOnlyList<SelectableStructure> all = registry.Structures;

            for (int i = 0; i < all.Count; i++)
            {
                SelectableStructure s = all[i];
                if (s == null || s.StructureType != "kidney" || !styled.Add(s))
                {
                    continue;
                }

                buffer.Clear();
                s.GetComponentsInChildren(true, buffer);
                for (int r = 0; r < buffer.Count; r++)
                {
                    buffer[r].sharedMaterial = kidneyMaterial;
                }
                buffer.Clear();
            }
        }
    }
}