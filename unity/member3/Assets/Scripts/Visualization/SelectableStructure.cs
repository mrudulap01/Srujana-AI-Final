using UnityEngine;

namespace SurgiTwin.Visualization
{
    /// <summary>
    /// Marks a GameObject hierarchy as selectable for anatomical inspection.
    /// </summary>
    public class SelectableStructure : MonoBehaviour
    {
        [Tooltip("Human-readable name shown when this structure is selected. Falls back to the GameObject name if empty.")]
        [SerializeField] private string displayName;

        [Tooltip("Free-text category or type of anatomical structure (e.g., \"kidney\", \"stone\").")]
        [SerializeField] private string structureType;

        /// <summary>
        /// Display name of the structure, falling back to the GameObject name when empty.
        /// </summary>
        public string DisplayName => string.IsNullOrWhiteSpace(displayName) ? gameObject.name : displayName;

        /// <summary>
        /// Free-text type descriptor for the structure.
        /// </summary>
        public string StructureType => structureType;

        /// <summary>
        /// Configures the display name and structure type for this structure.
        /// </summary>
        public void Configure(string displayName, string structureType)
        {
            this.displayName = displayName;
            this.structureType = structureType;
        }
    }
}
