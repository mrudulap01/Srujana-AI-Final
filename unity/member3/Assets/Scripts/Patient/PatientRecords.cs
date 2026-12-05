using System;

namespace SurgiTwin.Patient
{
    /// <summary>
    /// Metadata for a single patient imaging study.
    /// Field names mirror Member 1's FastAPI (GET /api/patients, /api/patients/{id});
    /// model_folder is MOCK ONLY and is not an API field.
    /// </summary>
    [Serializable]
    public class StudyRecord
    {
        public string study_id;
        public string patient_id;
        public string scan_date;
        public string status;
        public string model_status;
        public string status_message;

        // MOCK ONLY: relative path under StreamingAssets; not part of Member 1's FastAPI schema.
        public string model_folder;
    }

    /// <summary>
    /// Patient record and associated studies.
    /// Field names mirror Member 1's FastAPI (GET /api/patients, /api/patients/{id}).
    /// </summary>
    [Serializable]
    public class PatientRecord
    {
        public string patient_id;

        // -1 means "not provided".
        public int age_years = -1;

        public string sex;
        public StudyRecord[] studies;
    }

    /// <summary>
    /// Root JSON wrapper matching the patients list file schema for JsonUtility.
    /// </summary>
    [Serializable]
    public class PatientListFile
    {
        public PatientRecord[] patients;
    }
}
