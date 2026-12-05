using System;

namespace SurgiTwin.Integration
{
    /// <summary>
    /// Serializable data model matching Member 2's patient_model metadata.json schema for JsonUtility.
    /// </summary>
    [Serializable]
    public class PatientModelPackage
    {
        public bool is_synthetic;
        public string patient_id;
        public string study_id;
        public string data_warning;
        public CoordinateSystemInfo coordinate_system;
        public StructureEntry[] structures;
        public string centerlines_file;
        public string centerlines_source;
        public NotAvailableEntry[] not_available;
        public string[] limitations;
    }

    /// <summary>
    /// Coordinate system metadata from metadata.json.
    /// </summary>
    [Serializable]
    public class CoordinateSystemInfo
    {
        public string units;
        public float[] model_centroid_m;
    }

    /// <summary>
    /// Individual anatomical structure entry from metadata.json.
    /// </summary>
    [Serializable]
    public class StructureEntry
    {
        public string id;
        public string type;
        public string side;
        public string file;
        public string provenance;
        public bool patient_specific;
        public bool validated;
        public StructureMeasurements measurements;
    }

    /// <summary>
    /// Measurement metadata for an individual structure.
    /// </summary>
    [Serializable]
    public class StructureMeasurements
    {
        public float[] centroid_unity_m;
    }

    /// <summary>
    /// Entry describing an anatomical structure that was unavailable in the package.
    /// </summary>
    [Serializable]
    public class NotAvailableEntry
    {
        public string type;
        public string reason;
    }
}
