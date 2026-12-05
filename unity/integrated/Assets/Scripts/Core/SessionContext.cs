using SurgiTwin.Patient;

namespace SurgiTwin.Core
{
    /// <summary>
    /// Holds the user's selected patient, study, and resolved model folder across scenes.
    /// </summary>
    public static class SessionContext
    {
        public static PatientRecord SelectedPatient { get; set; }
        public static StudyRecord SelectedStudy { get; set; }
        public static string ModelFolder { get; set; }

        public static bool HasSelection => SelectedStudy != null && !string.IsNullOrEmpty(ModelFolder);

        public static void Clear()
        {
            SelectedPatient = null;
            SelectedStudy = null;
            ModelFolder = null;
        }
    }
}
