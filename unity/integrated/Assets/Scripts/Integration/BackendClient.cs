using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace SurgiTwin.Integration
{
    public struct BackendResult<T>
    {
        public bool Success;
        public long StatusCode;
        public T Data;
        public string Error;
    }

    public struct BackendBytesResult
    {
        public bool Success;
        public long StatusCode;
        public byte[] Data;
        public string Error;
    }

    [Serializable]
    public class PatientApiDto
    {
        public string patient_id;
        public int? age_years;
        public string sex;
        public string created_utc;
        public StudyApiDto[] studies;
    }

    [Serializable]
    public class StudyApiDto
    {
        public string study_id;
        public string patient_id;
        public string scan_date;
        public string status;
        public string model_status;
        public string ct_file_reference;
        public string series_uid;
        public string contrast_phase;
        public string status_message;
        public string radiology_report;
        public string radiology_report_file;
        public string created_utc;
    }

    [Serializable]
    public class ModelFileDto
    {
        public string name;
        public long bytes;
        public string url;
    }

    [Serializable]
    public class ModelApiDto
    {
        public string model_id;
        public string study_id;
        public string patient_id;
        public bool is_synthetic;
        public ModelFileDto[] files;
        public JObject metadata;
        public string created_utc;
    }

    [Serializable]
    public class SessionCreateRequest
    {
        public string study_id;
        public string procedure = "RIRS";
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string model_id;
    }

    [Serializable]
    public class SessionApiDto
    {
        public string session_id;
        public string study_id;
        public string model_id;
        public string procedure;
        public string status;
        public string started_utc;
        public string ended_utc;
        public int event_count;
    }

    [Serializable]
    public class ContractEventDto
    {
        public string session_id;
        public string event_type;
        public string timestamp;
        public string instrument_id;
        public float[] position;
        public Dictionary<string, object> event_parameters;
    }

    [Serializable]
    public class EventsBatchResponse
    {
        public string session_id;
        public int accepted;
    }

    [Serializable]
    public class ReportCreateRequest
    {
        public string session_id;
    }

    [Serializable]
    public class ReportApiDto
    {
        public string report_id;
        public string session_id;
        public string study_id;
        public string patient_id;
        public string procedure;
        public string created_utc;
        public JObject summary;
    }

    /// <summary>
    /// Async UnityWebRequest client for Member 1's FastAPI backend (docs/UNITY_API_CHEATSHEET.md).
    /// Never blocks the main thread and never throws into callers; returns structured result objects.
    /// </summary>
    public class BackendClient : MonoBehaviour
    {
        public const int MaxEventsPerBatch = 1000;

        [Header("Backend Connection")]
        [SerializeField] private string baseUrl = "http://127.0.0.1:8000";
        [SerializeField] private string apiKey = "svc-key";
        [SerializeField] private int timeoutSeconds = 10;

        public bool IsOnline { get; private set; }
        public string BaseUrl => baseUrl;

        public async Task<BackendResult<PatientApiDto[]>> GetPatientsAsync()
        {
            return await SendJsonAsync<PatientApiDto[]>(UnityWebRequest.kHttpVerbGET, "/api/patients", null);
        }

        public async Task<BackendResult<PatientApiDto>> GetPatientDetailAsync(string patientId)
        {
            if (string.IsNullOrWhiteSpace(patientId))
            {
                return FailResult<PatientApiDto>(0, "patient_id is required.");
            }

            string path = $"/api/patients/{Uri.EscapeDataString(patientId)}";
            return await SendJsonAsync<PatientApiDto>(UnityWebRequest.kHttpVerbGET, path, null);
        }

        public async Task<BackendResult<ModelApiDto>> GetModelByStudyAsync(string studyId)
        {
            if (string.IsNullOrWhiteSpace(studyId))
            {
                return FailResult<ModelApiDto>(0, "study_id is required.");
            }

            string path = $"/api/models/by-study/{Uri.EscapeDataString(studyId)}";
            return await SendJsonAsync<ModelApiDto>(UnityWebRequest.kHttpVerbGET, path, null);
        }

        public async Task<BackendResult<string>> DownloadModelFilesAsync(ModelApiDto model)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.model_id))
            {
                return FailResult<string>(0, "Invalid model payload.");
            }

            if (model.files == null || model.files.Length == 0)
            {
                return FailResult<string>(0, $"Model '{model.model_id}' has no downloadable files.");
            }

            string targetDir = Path.Combine(Application.persistentDataPath, "models", model.model_id);
            try
            {
                Directory.CreateDirectory(targetDir);
            }
            catch (Exception ex)
            {
                return FailResult<string>(0, $"Failed to create model directory '{targetDir}': {ex.Message}");
            }

            foreach (ModelFileDto file in model.files)
            {
                if (file == null || string.IsNullOrWhiteSpace(file.name) || string.IsNullOrWhiteSpace(file.url))
                {
                    continue;
                }

                if (file.name.Contains("/") || file.name.Contains("\\") || file.name.Contains(".."))
                {
                    return FailResult<string>(400, $"Unsafe model filename '{file.name}'.");
                }

                BackendBytesResult dl = await SendBytesAsync(UnityWebRequest.kHttpVerbGET, file.url, null, null);
                if (!dl.Success)
                {
                    return FailResult<string>(dl.StatusCode, $"Failed downloading '{file.name}': {dl.Error}");
                }

                string localPath = Path.Combine(targetDir, file.name);
                try
                {
                    await File.WriteAllBytesAsync(localPath, dl.Data);
                }
                catch (Exception ex)
                {
                    return FailResult<string>(0, $"Failed writing '{localPath}': {ex.Message}");
                }
            }

            return new BackendResult<string>
            {
                Success = true,
                StatusCode = 200,
                Data = targetDir,
                Error = string.Empty
            };
        }

        public async Task<BackendResult<SessionApiDto>> CreateSessionAsync(
            string studyId,
            string procedure = "RIRS",
            string modelId = null)
        {
            if (string.IsNullOrWhiteSpace(studyId))
            {
                return FailResult<SessionApiDto>(0, "study_id is required.");
            }

            var req = new SessionCreateRequest
            {
                study_id = studyId,
                procedure = string.IsNullOrWhiteSpace(procedure) ? "RIRS" : procedure,
                model_id = string.IsNullOrWhiteSpace(modelId) ? null : modelId
            };
            return await SendJsonAsync<SessionApiDto>(UnityWebRequest.kHttpVerbPOST, "/api/sessions", req);
        }

        public async Task<BackendResult<EventsBatchResponse>> PostEventsAsync(
            string sessionId,
            IReadOnlyList<ContractEventDto> events)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                return FailResult<EventsBatchResponse>(0, "session_id is required.");
            }

            if (events == null || events.Count == 0)
            {
                return FailResult<EventsBatchResponse>(422, "At least 1 event is required.");
            }

            if (events.Count > MaxEventsPerBatch)
            {
                return FailResult<EventsBatchResponse>(422, $"Batch size {events.Count} exceeds max {MaxEventsPerBatch}.");
            }

            string path = $"/api/sessions/{Uri.EscapeDataString(sessionId)}/events";
            return await SendJsonAsync<EventsBatchResponse>(UnityWebRequest.kHttpVerbPOST, path, events);
        }

        public async Task<BackendResult<SessionApiDto>> EndSessionAsync(
            string sessionId,
            string outcome = "completed")
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                return FailResult<SessionApiDto>(0, "session_id is required.");
            }

            string cleanOutcome = string.IsNullOrWhiteSpace(outcome) ? "completed" : outcome;
            string path = $"/api/sessions/{Uri.EscapeDataString(sessionId)}/end?outcome={Uri.EscapeDataString(cleanOutcome)}";
            return await SendJsonAsync<SessionApiDto>(UnityWebRequest.kHttpVerbPOST, path, "{}");
        }

        public async Task<BackendResult<ReportApiDto>> CreateReportAsync(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                return FailResult<ReportApiDto>(0, "session_id is required.");
            }

            var req = new ReportCreateRequest { session_id = sessionId };
            return await SendJsonAsync<ReportApiDto>(UnityWebRequest.kHttpVerbPOST, "/api/reports", req);
        }

        public async Task<BackendBytesResult> DownloadReportPdfAsync(string reportId)
        {
            if (string.IsNullOrWhiteSpace(reportId))
            {
                return new BackendBytesResult { Success = false, StatusCode = 0, Error = "report_id is required." };
            }

            string path = $"/api/reports/{Uri.EscapeDataString(reportId)}/pdf";
            return await SendBytesAsync(UnityWebRequest.kHttpVerbGET, path, null, null);
        }

        private async Task<BackendResult<T>> SendJsonAsync<T>(string method, string pathOrUrl, object payload)
        {
            string jsonBody = null;
            if (payload != null)
            {
                jsonBody = payload is string raw ? raw : JsonConvert.SerializeObject(payload);
            }

            BackendBytesResult rawRes = await SendBytesAsync(method, pathOrUrl, jsonBody, "application/json");
            if (!rawRes.Success)
            {
                return FailResult<T>(rawRes.StatusCode, rawRes.Error);
            }

            string text = rawRes.Data != null ? Encoding.UTF8.GetString(rawRes.Data) : string.Empty;
            try
            {
                T parsed = JsonConvert.DeserializeObject<T>(text);
                return new BackendResult<T>
                {
                    Success = true,
                    StatusCode = rawRes.StatusCode,
                    Data = parsed,
                    Error = string.Empty
                };
            }
            catch (Exception ex)
            {
                return FailResult<T>(rawRes.StatusCode, $"JSON parse error: {ex.Message}");
            }
        }

        private async Task<BackendBytesResult> SendBytesAsync(
            string method,
            string pathOrUrl,
            string jsonBody,
            string contentType)
        {
            string url = BuildUrl(pathOrUrl);
            using var request = new UnityWebRequest(url, method);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.timeout = Mathf.Max(1, timeoutSeconds);

            if (jsonBody != null)
            {
                byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
                request.uploadHandler = new UploadHandlerRaw(bodyBytes);
                if (!string.IsNullOrEmpty(contentType))
                {
                    request.SetRequestHeader("Content-Type", contentType);
                }
            }

            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                request.SetRequestHeader("X-API-Key", apiKey.Trim());
            }

            try
            {
                UnityWebRequestAsyncOperation op = request.SendWebRequest();
                while (!op.isDone)
                {
                    await Task.Yield();
                }

                long code = request.responseCode;
                if (request.result == UnityWebRequest.Result.ConnectionError)
                {
                    IsOnline = false;
                    return new BackendBytesResult
                    {
                        Success = false,
                        StatusCode = code,
                        Error = $"Backend unreachable ({request.error})"
                    };
                }

                IsOnline = true;
                if (request.result != UnityWebRequest.Result.Success)
                {
                    string body = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;
                    string detail = string.IsNullOrWhiteSpace(body) ? request.error : $"{request.error}: {body}";
                    return new BackendBytesResult
                    {
                        Success = false,
                        StatusCode = code,
                        Error = $"HTTP {code}: {detail}"
                    };
                }

                return new BackendBytesResult
                {
                    Success = true,
                    StatusCode = code,
                    Data = request.downloadHandler != null ? request.downloadHandler.data : Array.Empty<byte>(),
                    Error = string.Empty
                };
            }
            catch (Exception ex)
            {
                IsOnline = false;
                return new BackendBytesResult
                {
                    Success = false,
                    StatusCode = 0,
                    Error = ex.Message
                };
            }
        }

        private string BuildUrl(string pathOrUrl)
        {
            if (pathOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                pathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return pathOrUrl;
            }

            string cleanBase = (baseUrl ?? string.Empty).TrimEnd('/');
            string cleanPath = pathOrUrl.StartsWith("/") ? pathOrUrl : "/" + pathOrUrl;
            return cleanBase + cleanPath;
        }

        private static BackendResult<T> FailResult<T>(long statusCode, string error)
        {
            return new BackendResult<T>
            {
                Success = false,
                StatusCode = statusCode,
                Data = default,
                Error = error ?? "Unknown error"
            };
        }
    }
}
