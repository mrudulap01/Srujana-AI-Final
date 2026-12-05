using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SurgiTwin.Integration;
using UnityEngine;

namespace SurgiTwin.Patient
{
    /// <summary>
    /// <see cref="IPatientDataSource"/> backed by Member 1's FastAPI backend via <see cref="BackendClient"/>.
    /// Falls back transparently to <see cref="MockPatientDataSource"/> when the backend is unreachable.
    /// </summary>
    public class ApiPatientDataSource : IPatientDataSource
    {
        private readonly BackendClient backendClient;
        private readonly MockPatientDataSource mockFallback = new MockPatientDataSource();
        private bool offlineWarningLogged;

        public ApiPatientDataSource(BackendClient backendClient = null)
        {
            this.backendClient = backendClient != null
                ? backendClient
                : UnityEngine.Object.FindFirstObjectByType<BackendClient>();
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<PatientRecord>> GetPatientsAsync()
        {
            if (backendClient == null)
            {
                LogOfflineWarningOnce("BackendClient not found in scene; falling back to MockPatientDataSource.");
                return await mockFallback.GetPatientsAsync();
            }

            BackendResult<PatientApiDto[]> listRes = await backendClient.GetPatientsAsync();
            if (!listRes.Success)
            {
                if (!backendClient.IsOnline)
                {
                    LogOfflineWarningOnce($"Backend unreachable ({listRes.Error}); falling back to MockPatientDataSource.");
                    return await mockFallback.GetPatientsAsync();
                }

                Debug.LogError($"ApiPatientDataSource: GET /api/patients failed: {listRes.Error}");
                return Array.Empty<PatientRecord>();
            }

            offlineWarningLogged = false;
            PatientApiDto[] dtos = listRes.Data ?? Array.Empty<PatientApiDto>();
            var records = new List<PatientRecord>(dtos.Length);

            foreach (PatientApiDto dto in dtos)
            {
                if (dto == null || string.IsNullOrWhiteSpace(dto.patient_id))
                {
                    continue;
                }

                StudyApiDto[] studiesDto = dto.studies;
                if (studiesDto == null)
                {
                    BackendResult<PatientApiDto> detailRes = await backendClient.GetPatientDetailAsync(dto.patient_id);
                    if (detailRes.Success && detailRes.Data != null)
                    {
                        studiesDto = detailRes.Data.studies;
                    }
                    else if (!backendClient.IsOnline)
                    {
                        LogOfflineWarningOnce($"Backend became unreachable ({detailRes.Error}); falling back to MockPatientDataSource.");
                        return await mockFallback.GetPatientsAsync();
                    }
                }

                records.Add(MapPatient(dto, studiesDto));
            }

            return records;
        }

        /// <inheritdoc />
        public async Task<ModelFolderResult> ResolveModelFolderAsync(StudyRecord study)
        {
            if (study == null)
            {
                return new ModelFolderResult
                {
                    Success = false,
                    Folder = string.Empty,
                    Error = "No study selected."
                };
            }

            if (backendClient == null)
            {
                LogOfflineWarningOnce("BackendClient not found in scene; falling back to MockPatientDataSource.");
                return await mockFallback.ResolveModelFolderAsync(study);
            }

            BackendResult<ModelApiDto> modelRes = await backendClient.GetModelByStudyAsync(study.study_id);
            if (!modelRes.Success)
            {
                if (!backendClient.IsOnline)
                {
                    LogOfflineWarningOnce($"Backend unreachable ({modelRes.Error}); falling back to MockPatientDataSource.");
                    return await mockFallback.ResolveModelFolderAsync(study);
                }

                return new ModelFolderResult
                {
                    Success = false,
                    Folder = string.Empty,
                    Error = modelRes.Error
                };
            }

            BackendResult<string> dlRes = await backendClient.DownloadModelFilesAsync(modelRes.Data);
            if (!dlRes.Success)
            {
                if (!backendClient.IsOnline)
                {
                    LogOfflineWarningOnce($"Backend unreachable during download ({dlRes.Error}); falling back to MockPatientDataSource.");
                    return await mockFallback.ResolveModelFolderAsync(study);
                }

                return new ModelFolderResult
                {
                    Success = false,
                    Folder = string.Empty,
                    Error = dlRes.Error
                };
            }

            offlineWarningLogged = false;
            return new ModelFolderResult
            {
                Success = true,
                Folder = dlRes.Data,
                Error = string.Empty
            };
        }

        private void LogOfflineWarningOnce(string message)
        {
            if (offlineWarningLogged)
            {
                return;
            }

            offlineWarningLogged = true;
            Debug.LogWarning($"ApiPatientDataSource: {message}");
        }

        private static PatientRecord MapPatient(PatientApiDto dto, StudyApiDto[] studiesDto)
        {
            StudyRecord[] mappedStudies = Array.Empty<StudyRecord>();
            if (studiesDto != null && studiesDto.Length > 0)
            {
                mappedStudies = new StudyRecord[studiesDto.Length];
                for (int i = 0; i < studiesDto.Length; i++)
                {
                    StudyApiDto s = studiesDto[i];
                    mappedStudies[i] = new StudyRecord
                    {
                        study_id = s.study_id,
                        patient_id = s.patient_id,
                        scan_date = s.scan_date,
                        status = s.status,
                        model_status = s.model_status,
                        status_message = s.status_message,
                        model_folder = string.Empty
                    };
                }
            }

            return new PatientRecord
            {
                patient_id = dto.patient_id,
                age_years = dto.age_years ?? -1,
                sex = dto.sex,
                studies = mappedStudies
            };
        }
    }
}
