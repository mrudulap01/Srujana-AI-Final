using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SurgiTwin.Core;
using SurgiTwin.Integration;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Core;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Simulation.Replay;
using SurgiTwin.Simulation.Tissue;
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
        private LaserMachine hookedLaser;
        private FragmentManager hookedFragments;
        private BasketController hookedBasket;
        private InstrumentKit hookedKit;
        private FluidSimulationManager hookedFluid;
        private TissueSystem hookedTissue;
        private bool hasInitialPose;
        private float lastRecordedDepth;
        private float lastRecordedArticulation;
        private Quaternion lastRecordedTipRotation = Quaternion.identity;
        private float nextDepthEventTime;
        private float nextArticulationEventTime;
        private float nextRotationEventTime;

        private const string ScopeInstrumentId = "ureteroscope_01";
        private const string LaserInstrumentId = "laser_01";
        private const string BasketInstrumentId = "basket_01";
        private const float DepthChangeThresholdM = 0.002f;
        private const float DepthMinIntervalSeconds = 0.20f;
        private const float ArticulationThresholdDeg = 2.0f;
        private const float RotationThresholdDeg = 5.0f;
        private const float RateLimitHalfSecond = 0.5f; // max 2 events/s for rotation/articulation

        public string ActiveSessionId => activeSessionId;
        public bool IsOfflineMode => isOfflineMode;
        public string OfflineLogPath => offlineJsonlPath;
        public int RecordedEventCount { get; private set; }
        public int LocalOnlyEventCount { get; private set; }
        public bool IsSessionEnded => sessionEnded;
        public string LastError { get; private set; } = string.Empty;

        public event Action OnSessionStateChanged;

        private async void Start()
        {
            SessionReplayer.ExternalLiveSessionCheck = () => this != null && !sessionEnded && isActiveAndEnabled;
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
            UnhookAll();
            FinalizeSessionSyncOrAsync();
        }

        private void OnDestroy()
        {
            SessionReplayer.ExternalLiveSessionCheck = null;
            UnhookAll();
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

        /// <summary>
        /// Subscribes to ScopeController, LaserMachine, FragmentManager, and BasketController for Contract 4 recording.
        /// </summary>
        public void HookSimulation(ScopeController scope, LaserMachine laser = null, FragmentManager fragments = null, BasketController basket = null)
        {
            if (scope != null)
            {
                HookScope(scope);
                InstrumentKit kit = scope.GetComponent<InstrumentKit>();
                if (kit != null) HookInstrumentKit(kit);
                FluidSimulationManager fluid = scope.GetComponent<FluidSimulationManager>();
                if (fluid != null) HookFluidSimulation(fluid);
                TissueSystem tissue = scope.GetComponent<TissueSystem>();
                if (tissue != null) HookTissueSystem(tissue);
            }
            if (laser != null)
            {
                HookLaser(laser);
            }
            if (fragments != null)
            {
                HookFragments(fragments);
            }
            if (basket != null)
            {
                HookBasket(basket);
            }
        }

        public void HookLaser(LaserMachine laser)
        {
            UnhookLaser();
            if (laser == null) return;
            hookedLaser = laser;
            hookedLaser.ActivationStarted += HandleLaserActivationStarted;
            hookedLaser.ActivationEnded += HandleLaserActivationEnded;
            Debug.Log($"SimulationSessionRecorder: Hooked LaserMachine '{laser.name}'.");
        }

        public void HookFragments(FragmentManager fragments)
        {
            UnhookFragments();
            if (fragments == null) return;
            hookedFragments = fragments;
            hookedFragments.BodySplit += HandleFragmentBodySplit;
            Debug.Log($"SimulationSessionRecorder: Hooked FragmentManager '{fragments.name}'.");
        }

        public void HookBasket(BasketController basket)
        {
            UnhookBasket();
            if (basket == null) return;
            hookedBasket = basket;
            hookedBasket.BasketOpened += HandleBasketOpened;
            hookedBasket.BasketClosed += HandleBasketClosed;
            hookedBasket.FragmentCaptured += HandleFragmentCaptured;
            hookedBasket.FragmentRetrieved += HandleFragmentRetrieved;
            Debug.Log($"SimulationSessionRecorder: Hooked BasketController '{basket.name}'.");
        }

        public void HookInstrumentKit(InstrumentKit kit)
        {
            UnhookInstrumentKit();
            if (kit == null) return;
            hookedKit = kit;
            hookedKit.LocalTelemetryEmitted += HandleLocalOnlyTelemetry;
        }

        public void HookFluidSimulation(FluidSimulationManager fluid)
        {
            UnhookFluidSimulation();
            if (fluid == null) return;
            hookedFluid = fluid;
            hookedFluid.LocalTelemetryEmitted += HandleLocalOnlyTelemetry;
        }

        public void HookTissueSystem(TissueSystem tissue)
        {
            UnhookTissueSystem();
            if (tissue == null) return;
            hookedTissue = tissue;
            hookedTissue.LocalTelemetryEmitted += HandleLocalOnlyTelemetry;
        }

        private void HandleLocalOnlyTelemetry(string eventType, string instrumentId, Vector3 pos, Dictionary<string, object> parameters)
        {
            if (sessionEnded || string.IsNullOrEmpty(eventType)) return;
            EnsureOfflineSessionId();
            var evt = new ContractEventDto
            {
                session_id = activeSessionId,
                event_type = eventType,
                timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                instrument_id = instrumentId,
                position = new[] { pos.x, pos.y, pos.z },
                event_parameters = parameters ?? new Dictionary<string, object>()
            };
            LocalOnlyEventCount++;
            WriteEventsToJsonLines(new[] { evt });
        }

        private void UnhookAll()
        {
            UnhookScope();
            UnhookLaser();
            UnhookFragments();
            UnhookBasket();
            UnhookInstrumentKit();
            UnhookFluidSimulation();
            UnhookTissueSystem();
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

        private void UnhookLaser()
        {
            if (hookedLaser != null)
            {
                hookedLaser.ActivationStarted -= HandleLaserActivationStarted;
                hookedLaser.ActivationEnded -= HandleLaserActivationEnded;
                hookedLaser = null;
            }
        }

        private void UnhookFragments()
        {
            if (hookedFragments != null)
            {
                hookedFragments.BodySplit -= HandleFragmentBodySplit;
                hookedFragments = null;
            }
        }

        private void UnhookBasket()
        {
            if (hookedBasket != null)
            {
                hookedBasket.BasketOpened -= HandleBasketOpened;
                hookedBasket.BasketClosed -= HandleBasketClosed;
                hookedBasket.FragmentCaptured -= HandleFragmentCaptured;
                hookedBasket.FragmentRetrieved -= HandleFragmentRetrieved;
                hookedBasket = null;
            }
        }

        private void UnhookInstrumentKit()
        {
            if (hookedKit != null)
            {
                hookedKit.LocalTelemetryEmitted -= HandleLocalOnlyTelemetry;
                hookedKit = null;
            }
        }

        private void UnhookFluidSimulation()
        {
            if (hookedFluid != null)
            {
                hookedFluid.LocalTelemetryEmitted -= HandleLocalOnlyTelemetry;
                hookedFluid = null;
            }
        }

        private void UnhookTissueSystem()
        {
            if (hookedTissue != null)
            {
                hookedTissue.LocalTelemetryEmitted -= HandleLocalOnlyTelemetry;
                hookedTissue = null;
            }
        }

        private Vector3 CurrentTipOrZero()
        {
            if (hookedScope != null && hookedScope.tip != null)
            {
                return hookedScope.tip.position;
            }
            return Vector3.zero;
        }

        private void HandleLaserActivationStarted(LaserActivationRecord rec)
        {
            if (rec == null || sessionEnded) return;
            string targetId = !string.IsNullOrEmpty(rec.firstTarget)
                ? rec.firstTarget
                : (hookedLaser != null && hookedLaser.TargetCollider != null ? hookedLaser.TargetCollider.name : string.Empty);
            RecordEvent(
                "laser_activation",
                LaserInstrumentId,
                rec.fibrePosStart,
                new Dictionary<string, object>
                {
                    ["configured_energy_j"] = Math.Round(rec.energyPerPulseJ, 4),
                    ["frequency_hz"] = Math.Round(rec.frequencyHz, 2),
                    ["pulse_duration_ms"] = Math.Round(rec.pulseDurationUs / 1000.0, 4),
                    ["fibre_diameter_um"] = Math.Round(rec.fibreDiameterUm, 1),
                    ["target_stone_id"] = targetId,
                    ["profile"] = rec.profileName ?? string.Empty
                });
        }

        private void HandleLaserActivationEnded(LaserActivationRecord rec)
        {
            if (rec == null || sessionEnded) return;
            RecordEvent(
                "laser_deactivation",
                LaserInstrumentId,
                rec.fibrePosEnd,
                new Dictionary<string, object>
                {
                    ["pulse_count"] = rec.pulseCount,
                    ["delivered_energy_j"] = Math.Round(rec.totalEnergyJ, 4),
                    ["energy_on_stone_j"] = Math.Round(rec.energyOnStoneJ, 4),
                    ["energy_on_tissue_j"] = Math.Round(rec.energyOnTissueJ, 4),
                    ["duration_s"] = Math.Round(rec.Duration, 3),
                    ["first_target"] = rec.firstTarget ?? string.Empty
                });
        }

        private void HandleFragmentBodySplit(StoneBody parent, StoneBody[] children)
        {
            if (children == null || sessionEnded) return;
            string parentId = parent != null ? parent.name : string.Empty;
            for (int i = 0; i < children.Length; i++)
            {
                StoneBody child = children[i];
                if (child == null) continue;
                RecordEvent(
                    "fragment_generation",
                    LaserInstrumentId,
                    child.transform.position,
                    new Dictionary<string, object>
                    {
                        ["fragment_id"] = child.name,
                        ["volume_mm3"] = Math.Round(child.VolumeMm3, 3),
                        ["parent_id"] = parentId,
                        ["root_stone_id"] = child.rootStoneId ?? string.Empty,
                        ["fragment_count"] = 1
                    });
            }
        }

        private void HandleBasketOpened()
        {
            if (sessionEnded) return;
            var p = new Dictionary<string, object>();
            if (hookedBasket != null)
            {
                p["openness"] = Math.Round(hookedBasket.Openness, 3);
                p["extension_mm"] = Math.Round(hookedBasket.Extension * 1000.0, 2);
            }
            RecordEvent("basket_opening", BasketInstrumentId, CurrentTipOrZero(), p);
        }

        private void HandleBasketClosed()
        {
            if (sessionEnded) return;
            var p = new Dictionary<string, object>();
            if (hookedBasket != null)
            {
                p["openness"] = Math.Round(hookedBasket.Openness, 3);
                p["held_count"] = hookedBasket.HeldCount;
            }
            RecordEvent("basket_closing", BasketInstrumentId, CurrentTipOrZero(), p);
        }

        private void HandleFragmentCaptured(StoneBody body)
        {
            if (sessionEnded) return;
            Vector3 pos = body != null ? body.transform.position : CurrentTipOrZero();
            RecordEvent(
                "fragment_capture",
                BasketInstrumentId,
                pos,
                new Dictionary<string, object>
                {
                    ["fragment_id"] = body != null ? body.name : string.Empty,
                    ["volume_mm3"] = body != null ? Math.Round(body.VolumeMm3, 3) : 0.0,
                    ["size_mm"] = body != null ? Math.Round(body.MaxExtentM * 1000.0, 2) : 0.0
                });
        }

        private void HandleFragmentRetrieved(string id, float volumeMm3)
        {
            if (sessionEnded) return;
            RecordEvent(
                "fragment_retrieval",
                BasketInstrumentId,
                CurrentTipOrZero(),
                new Dictionary<string, object>
                {
                    ["fragment_id"] = id ?? string.Empty,
                    ["volume_mm3"] = Math.Round(volumeMm3, 3)
                });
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
            WriteLocalFluidSummary();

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
            WriteLocalFluidSummary();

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

        private void WriteLocalFluidSummary()
        {
            if (hookedFluid == null && hookedTissue == null) return;
            EnsureOfflineSessionId();
            string summaryPath = Path.Combine(Application.persistentDataPath, $"fluid_metrics_{activeSessionId}.json");
            try
            {
                var payload = hookedFluid != null
                    ? hookedFluid.BuildSessionResultsDictionary()
                    : new Dictionary<string, object>();
                if (hookedTissue != null)
                {
                    foreach (var kv in hookedTissue.BuildSessionResultsDictionary())
                        payload[kv.Key] = kv.Value;
                }
                payload["session_id"] = activeSessionId;
                payload["simulated"] = true;
                File.WriteAllText(summaryPath, JsonConvert.SerializeObject(payload, Formatting.Indented));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"SimulationSessionRecorder: Failed to write local fluid metrics '{summaryPath}': {ex.Message}");
            }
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
