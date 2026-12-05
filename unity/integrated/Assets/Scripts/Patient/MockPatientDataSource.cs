// MOCK data source for development; replaced later by an API source.
// Mock patients are not real patients.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace SurgiTwin.Patient
{
    /// <summary>
    /// Mock implementation of <see cref="IPatientDataSource"/> backed by StreamingAssets/MockData/patients.json.
    /// </summary>
    public class MockPatientDataSource : IPatientDataSource
    {
        private const string MockDataFolder = "MockData";
        private const string PatientsFileName = "patients.json";
        private const string MetadataFileName = "metadata.json";

        /// <inheritdoc />
        public async Task<IReadOnlyList<PatientRecord>> GetPatientsAsync()
        {
            string patientsPath = Path.Combine(Application.streamingAssetsPath, MockDataFolder, PatientsFileName);
            if (!File.Exists(patientsPath))
            {
                Debug.LogError($"MockPatientDataSource: Mock patients file not found at '{patientsPath}'.");
                return Array.Empty<PatientRecord>();
            }

            try
            {
                string json = await File.ReadAllTextAsync(patientsPath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    Debug.LogError($"MockPatientDataSource: Mock patients file is empty at '{patientsPath}'.");
                    return Array.Empty<PatientRecord>();
                }

                PatientListFile parsed = JsonUtility.FromJson<PatientListFile>(json);
                if (parsed == null || parsed.patients == null)
                {
                    Debug.LogError($"MockPatientDataSource: Failed to parse patient list from '{patientsPath}'.");
                    return Array.Empty<PatientRecord>();
                }

                return parsed.patients;
            }
            catch (Exception ex)
            {
                Debug.LogError($"MockPatientDataSource: Error reading '{patientsPath}': {ex.Message}");
                return Array.Empty<PatientRecord>();
            }
        }

        /// <inheritdoc />
        public Task<ModelFolderResult> ResolveModelFolderAsync(StudyRecord study)
        {
            if (study == null)
            {
                return Task.FromResult(new ModelFolderResult
                {
                    Success = false,
                    Folder = string.Empty,
                    Error = "No study selected."
                });
            }

            if (!string.Equals(study.model_status, "ready", StringComparison.Ordinal))
            {
                string statusText = string.IsNullOrEmpty(study.model_status) ? "unknown" : study.model_status;
                string error = $"No anatomical model available (model_status={statusText})";
                if (!string.IsNullOrWhiteSpace(study.status_message))
                {
                    error = $"{error}: {study.status_message}";
                }

                return Task.FromResult(new ModelFolderResult
                {
                    Success = false,
                    Folder = string.Empty,
                    Error = error
                });
            }

            if (string.IsNullOrWhiteSpace(study.model_folder))
            {
                return Task.FromResult(new ModelFolderResult
                {
                    Success = false,
                    Folder = string.Empty,
                    Error = $"Missing model_folder for study '{study.study_id}'."
                });
            }

            string folderPath = Path.Combine(Application.streamingAssetsPath, study.model_folder);
            if (!Directory.Exists(folderPath))
            {
                return Task.FromResult(new ModelFolderResult
                {
                    Success = false,
                    Folder = string.Empty,
                    Error = $"Model folder not found: '{folderPath}'."
                });
            }

            string metadataPath = Path.Combine(folderPath, MetadataFileName);
            if (!File.Exists(metadataPath))
            {
                return Task.FromResult(new ModelFolderResult
                {
                    Success = false,
                    Folder = string.Empty,
                    Error = $"Missing {MetadataFileName} at '{metadataPath}'."
                });
            }

            return Task.FromResult(new ModelFolderResult
            {
                Success = true,
                Folder = folderPath,
                Error = string.Empty
            });
        }
    }
}
