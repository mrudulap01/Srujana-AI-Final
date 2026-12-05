using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SurgiTwin.Core;
using SurgiTwin.Integration;
using SurgiTwin.Simulation.Core;
using SurgiTwin.Simulation.Instruments;
using TMPro;
using UnityEngine;

namespace SurgiTwin.Surgical
{
    /// <summary>
    /// Records Contract 4 simulation events for the active surgical session, buffering and flushing
    /// batches to Member 1's backend or falling back to a local JSON-lines file when offline.
    /// </summary>
    public class SimulationSessionRecorder : MonoBehaviour
    {
        private const float FlushIntervalSeconds = 2.0f;
        private const int FlushBatchThreshold = 50;

        // Exact EVENT_TYPES allowlist from team_m1/backend/app/metrics.py
        private static readonly HashSet<string> AllowedEventTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "instrument_insertion",
            "instrument_withdrawal",
            "instrument_rotation",
            "tip_articulation",
            "collision",
            "laser_activation",
            "laser_deactivation",
            "fragment_generation",
            "basket_opening",
            "basket_closing",
            "fragment_capture",
            "fragment_retrieval"
        };

        [Header("Dependencies")]
        [SerializeField] private BackendClient backendClient;
        [SerializeField] private string procedure = "RIRS";

        [Header("UI Status (Optional)")]
        [SerializeField] private TMP_Text statusText;

        private readonly List<ContractEventDto> buffer = new List<ContractEventDto>();
        private string activeSessionId;
        private string offlineJsonlPath;
        private bool isOfflineMode;
        private bool isFlushing;
        private bool sessionEnded;
        private float timeSinceLastFlush;

        private ScopeController hookedScope;
        private bool hasInitialPose;
        private float lastRecordedDepth;
        private float lastRecordedArticulation;
        private Quaternion lastRecordedTipRotation = Quaternion.identity;
        private float nextDepthEventTime;
        private float nextArticulationEventTime;
        private float nextRotationEventTime;

        private const string ScopeInstrumentId = "ureteroscope_01";
        private const float DepthChangeThresholdM = 0.002f;
        private const float DepthMinIntervalSeconds = 0.20f;
        private const float ArticulationThresholdDeg = 2.0f;
        private const float RotationThresholdDeg = 5.0f;
        private const float RateLimitHalfSecond = 0.5f; // max 2 events/s for rotation/articulation

        public string ActiveSessionId => activeSessionId;
        public bool IsOfflineMode => isOfflineMode;
        public string OfflineLogPath => offlineJsonlPath;
        public int RecordedEventCount { get; private set; }
        public bool IsSessionEnded => sessionEnded;
        public string LastError { get; private set; } = string.Empty;

        public event Action OnSessionStateChanged;

        private async void Start()
        {
            if (backendClient == null)
            {
                backendClient = FindFirstObjectByType<BackendClient>();
            }

            string studyId = SessionContext.SelectedStudy != null ? SessionContext.SelectedStudy.study_id : null;
            if (string.IsNullOrWhiteSpace(studyId) || backendClient == null)
            {
                SwitchToOfflineMode(string.IsNullOrWhiteSpace(studyId)
                    ? "no study selected in SessionContext"
                    : "BackendClient missing");
                return;
            }

            BackendResult<SessionApiDto> res = await backendClient.CreateSessionAsync(studyId, procedure);
            if (!res.Success || res.Data == null || string.IsNullOrWhiteSpace(res.Data.session_id))
            {
                SwitchToOfflineMode(res.Error);
                return;
            }

            activeSessionId = res.Data.session_id;
            isOfflineMode = false;
            LastError = string.Empty;
            UpdateStatusUi($"ONLINE ({activeSessionId})");
            OnSessionStateChanged?.Invoke();
        }

        private void Update()
        {
            PollHookedScopeChanges();

            if (buffer.Count == 0 || isFlushing)
            {
                return;
            }

            timeSinceLastFlush += Time.unscaledDeltaTime;
            if (buffer.Count >= FlushBatchThreshold || timeSinceLastFlush >= FlushIntervalSeconds)
            {
                _ = FlushBufferAsync();
            }
        }

        private void OnApplicationQuit()
        {
            UnhookScope();
            FinalizeSessionSyncOrAsync();
        }

        private void OnDestroy()
        {
            UnhookScope();
            FinalizeSessionSyncOrAsync();
        }

        /// <summary>
        /// Buffers one Contract 4 event using a valid event_type from backend metrics.py.
        /// </summary>
        public void RecordEvent(
            string eventType,
            string instrumentId,
            Vector3 position,
            Dictionary<string, object> parameters = null)
        {
            if (!AllowedEventTypes.Contains(eventType))
            {
                Debug.LogWarning($"SimulationSessionRecorder: Ignored unsupported event_type '{eventType}'.");
                return;
            }

            if (string.IsNullOrEmpty(activeSessionId))
            {
                EnsureOfflineSessionId();
            }

            var evt = new ContractEventDto
            {
                session_id = activeSessionId,
                event_type = eventType,
                timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                instrument_id = instrumentId,
                position = new[] { position.x, position.y, position.z },
                event_parameters = parameters ?? new Dictionary<string, object>()
            };

            buffer.Add(evt);
            RecordedEventCount++;
            OnSessionStateChanged?.Invoke();
            if (buffer.Count >= FlushBatchThreshold && !isFlushing)
            {
                _ = FlushBufferAsync();
            }
        }

        /// <summary>
        /// Subscribes to Member 4's <see cref="ScopeController"/> collision and motion changes using
        /// Contract 4 EVENT_TYPES from team_m1 metrics.py.
        /// </summary>
        public void HookScope(object scope)
        {
            UnhookScope();

            ScopeController sc = scope as ScopeController;
            if (sc == null)
            {
                Debug.LogWarning($"SimulationSessionRecorder.HookScope: expected ScopeController, got {(scope != null ? scope.GetType().Name : "null")}.");
                return;
            }

            hookedScope = sc;
            hookedScope.WallContact += HandleScopeWallContact;
            hasInitialPose = false;
            SyncInitialScopePoseIfValid();
            Debug.Log($"SimulationSessionRecorder: Hooked ScopeController '{sc.name}' for session events.");
        }

        private void UnhookScope()
        {
            if (hookedScope != null)
            {
                hookedScope.WallContact -= HandleScopeWallContact;
                hookedScope = null;
            }
            hasInitialPose = false;
        }

        private void SyncInitialScopePoseIfValid()
        {
            if (hookedScope == null || hookedScope.tip == null)
            {
                return;
            }

            InstrumentState st = hookedScope.State;
            lastRecordedDepth = hookedScope.Depth;
            lastRecordedArticulation = hookedScope.Articulation;
            lastRecordedTipRotation = st.tipRotation;
            hasInitialPose = true;
        }

        private void HandleScopeWallContact(ScopeContact contact)
        {
            RecordEvent(
                "collision",
                ScopeInstrumentId,
                contact.point,
                new Dictionary<string, object>
                {
                    ["collider_name"] = contact.colliderName ?? string.Empty,
                    ["path"] = contact.pathName ?? string.Empty,
                    ["depth_mm"] = Mathf.Round(contact.depth * 1000f * 100f) / 100f,
                    ["articulation_deg"] = Mathf.Round(contact.articulation * 10f) / 10f
                });
        }

        private void PollHookedScopeChanges()
        {
            if (hookedScope == null || sessionEnded)
            {
                return;
            }

            if (!hasInitialPose)
            {
                SyncInitialScopePoseIfValid();
                return;
            }

            InstrumentState st = hookedScope.State;
            Vector3 tipPos = st.tipPosition;
            float now = Time.unscaledTime;

            // 1. Insertion / withdrawal events
            float depthDelta = hookedScope.Depth - lastRecordedDepth;
            if (Mathf.Abs(depthDelta) >= DepthChangeThresholdM && now >= nextDepthEventTime)
            {
                string evtType = depthDelta >= 0f ? "instrument_insertion" : "instrument_withdrawal";
                RecordEvent(
                    evtType,
                    ScopeInstrumentId,
                    tipPos,
                    new Dictionary<string, object>
                    {
                        ["depth_mm"] = Mathf.Round(hookedScope.Depth * 1000f * 100f) / 100f,
                        ["delta_mm"] = Mathf.Round(depthDelta * 1000f * 100f) / 100f,
                        ["path"] = hookedScope.ActivePathName ?? "main"
                    });
                lastRecordedDepth = hookedScope.Depth;
                nextDepthEventTime = now + DepthMinIntervalSeconds;
            }

            // 2. Tip articulation events (rate-limited <= 2 per second)
            float artDelta = hookedScope.Articulation - lastRecordedArticulation;
            if (Mathf.Abs(artDelta) >= ArticulationThresholdDeg && now >= nextArticulationEventTime)
            {
                RecordEvent(
                    "tip_articulation",
                    ScopeInstrumentId,
                    tipPos,
                    new Dictionary<string, object>
                    {
                        ["articulation_deg"] = Mathf.Round(hookedScope.Articulation * 10f) / 10f,
                        ["path"] = hookedScope.ActivePathName ?? "main"
                    });
                lastRecordedArticulation = hookedScope.Articulation;
                lastRecordedTipRotation = st.tipRotation;
                nextArticulationEventTime = now + RateLimitHalfSecond;
            }

            // 3. Rotation events around tip forward axis (rate-limited <= 2 per second)
            float rotAngleDeg = Quaternion.Angle(lastRecordedTipRotation, st.tipRotation);
            if (rotAngleDeg >= RotationThresholdDeg && Mathf.Abs(artDelta) < ArticulationThresholdDeg && now >= nextRotationEventTime)
            {
                RecordEvent(
                    "instrument_rotation",
                    ScopeInstrumentId,
                    tipPos,
                    new Dictionary<string, object>
                    {
                        ["angle_delta_deg"] = Mathf.Round(rotAngleDeg * 10f) / 10f,
                        ["path"] = hookedScope.ActivePathName ?? "main"
                    });
                lastRecordedTipRotation = st.tipRotation;
                nextRotationEventTime = now + RateLimitHalfSecond;
            }
        }

        public async Task FlushBufferAsync()
        {
            if (isFlushing || buffer.Count == 0)
            {
                return;
            }

            isFlushing = true;
            timeSinceLastFlush = 0f;

            try
            {
                while (buffer.Count > 0)
                {
                    int take = Mathf.Min(buffer.Count, BackendClient.MaxEventsPerBatch);
                    List<ContractEventDto> batch = buffer.GetRange(0, take);
                    buffer.RemoveRange(0, take);

                    if (isOfflineMode || backendClient == null || string.IsNullOrEmpty(activeSessionId))
                    {
                        WriteEventsToJsonLines(batch);
                        continue;
                    }

                    BackendResult<EventsBatchResponse> res = await backendClient.PostEventsAsync(activeSessionId, batch);
                    if (!res.Success)
                    {
                        SwitchToOfflineMode(res.Error);
                        WriteEventsToJsonLines(batch);
                    }
                }
            }
            finally
            {
                isFlushing = false;
            }
        }

        private void FinalizeSessionSyncOrAsync()
        {
            if (sessionEnded)
            {
                return;
            }

            sessionEnded = true;

            if (buffer.Count > 0)
            {
                if (isOfflineMode || backendClient == null || !backendClient.IsOnline || string.IsNullOrEmpty(activeSessionId))
                {
                    WriteEventsToJsonLines(buffer);
                    buffer.Clear();
                }
                else
                {
                    _ = EndOnlineSessionWithFlushAsync();
                    return;
                }
            }

            if (!isOfflineMode && backendClient != null && backendClient.IsOnline && !string.IsNullOrEmpty(activeSessionId))
            {
                _ = backendClient.EndSessionAsync(activeSessionId);
            }
        }

        private async Task EndOnlineSessionWithFlushAsync()
        {
            await FlushBufferAsync();
            if (!isOfflineMode && backendClient != null && !string.IsNullOrEmpty(activeSessionId))
            {
                await backendClient.EndSessionAsync(activeSessionId);
            }
        }

        public async Task<bool> EndSessionNowAsync()
        {
            if (sessionEnded)
            {
                return !isOfflineMode;
            }

            sessionEnded = true;

            if (buffer.Count > 0)
            {
                if (isOfflineMode || backendClient == null || !backendClient.IsOnline || string.IsNullOrEmpty(activeSessionId))
                {
                    WriteEventsToJsonLines(buffer);
                    buffer.Clear();
                }
                else
                {
                    await FlushBufferAsync();
                }
            }

            if (!isOfflineMode && backendClient != null && backendClient.IsOnline && !string.IsNullOrEmpty(activeSessionId))
            {
                BackendResult<SessionApiDto> res = await backendClient.EndSessionAsync(activeSessionId);
                if (!res.Success)
                {
                    LastError = res.Error;
                    OnSessionStateChanged?.Invoke();
                    return false;
                }

                OnSessionStateChanged?.Invoke();
                return true;
            }

            OnSessionStateChanged?.Invoke();
            return false;
        }

        private void SwitchToOfflineMode(string reason)
        {
            if (!isOfflineMode)
            {
                Debug.LogWarning($"SimulationSessionRecorder: Switching to OFFLINE mode ({reason}).");
            }

            isOfflineMode = true;
            LastError = reason ?? string.Empty;
            EnsureOfflineSessionId();
            UpdateStatusUi("OFFLINE");
            OnSessionStateChanged?.Invoke();
        }

        private void EnsureOfflineSessionId()
        {
            if (string.IsNullOrEmpty(activeSessionId))
            {
                activeSessionId = "OFFLINE-" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
            }

            if (string.IsNullOrEmpty(offlineJsonlPath))
            {
                offlineJsonlPath = Path.Combine(
                    Application.persistentDataPath,
                    $"session_events_{activeSessionId}.jsonl");
            }
        }

        private void WriteEventsToJsonLines(IReadOnlyList<ContractEventDto> events)
        {
            if (events == null || events.Count == 0)
            {
                return;
            }

            EnsureOfflineSessionId();
            try
            {
                string dir = Path.GetDirectoryName(offlineJsonlPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var sb = new StringBuilder();
                for (int i = 0; i < events.Count; i++)
                {
                    sb.AppendLine(JsonConvert.SerializeObject(events[i]));
                }

                File.AppendAllText(offlineJsonlPath, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Debug.LogError($"SimulationSessionRecorder: Failed writing offline JSONL '{offlineJsonlPath}': {ex.Message}");
            }
        }

        private void UpdateStatusUi(string label)
        {
            if (statusText != null)
            {
                statusText.text = label;
            }
        }
    }
}
