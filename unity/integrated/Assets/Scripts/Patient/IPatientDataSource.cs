using System.Collections.Generic;
using System.Threading.Tasks;

namespace SurgiTwin.Patient
{
    /// <summary>
    /// Result returned when resolving the local folder containing a study's model package.
    /// </summary>
    public struct ModelFolderResult
    {
        public bool Success;
        public string Folder;
        public string Error;
    }

    /// <summary>
    /// Abstraction for fetching patient records and resolving a study's model package folder.
    /// </summary>
    public interface IPatientDataSource
    {
        /// <summary>
        /// Fetches the available patient records. Must not throw; returns an empty list and logs on failure.
        /// </summary>
        Task<IReadOnlyList<PatientRecord>> GetPatientsAsync();

        /// <summary>
        /// Resolves the absolute folder containing metadata.json and GLB files for the given study.
        /// </summary>
        Task<ModelFolderResult> ResolveModelFolderAsync(StudyRecord study);
    }
}
