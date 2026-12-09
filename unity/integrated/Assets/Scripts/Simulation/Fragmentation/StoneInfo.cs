using UnityEngine;

namespace SurgiTwin.Simulation.Fragmentation
{
    /// <summary>Properties of one stone, filled from Member 2's metadata. Step 8 uses these for the damage model.</summary>
    public class StoneInfo : MonoBehaviour
    {
        public string stoneId;
        public string side;
        public float metadataVolumeMm3;     // from metadata.json
        public float meshVolumeMm3;         // measured on the loaded mesh (should match)
        public float meanHu;
        public float maxDiameterMm;
        [Tooltip("'unknown' until Member 2 supplies a composition category.")]
        public string composition = "unknown";
        public string provenance;
        public bool patientSpecific;
        public bool isSynthetic;
    }
}