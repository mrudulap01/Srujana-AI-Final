using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Core;
using SurgiTwin.Simulation.Fluid;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using SurgiTwin.Simulation.Tissue;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SurgiTwin.Simulation.Events
{
    [Serializable]
    public class RecordedTrajectoryPoint
    {
        public float time_s;
        public float[] position;
        public float[] rotation;
        public float depth_m;
        public float articulation_deg;
        public string path;
    }

    [Serializable]
    public class RecordedTimelineEvent
    {
        public float time_s;
        public string event_type;
        public string instrument_id;
        public float[] position;
        public Dictionary<string, object> parameters;
    }

    [Serializable]
    public class RecordedSummaryMetrics
    {
        public int collision_count;
        public int laser_activation_count;
        public int laser_pulse_count;
        public float laser_delivered_energy_j;
        public int fragment_count_generated;
        public int fragments_retrieved;
        public double retrieved_volume_mm3;
        public double residual_fragment_volume_mm3;
        public double initial_stone_volume_mm3;
        public int movement_segments;
        public float movement_distance_mm;
        public float max_intrarenal_pressure_mmhg;
        public float time_above_pressure_threshold_s;
        public float max_fluid_temperature_rise_k;
        public float min_visibility = 1f;
        public float mean_flow_ml_min;
        public int bleeding_events;
        public double total_bleed_mm3;
        public float max_irritation;
        public string note = "Simulated, UNCALIBRATED local session archive (FR-069).";
    }

    [Serializable]
    public class RecordedSessionData
    {
        public string schema_version = "1.0";
        public string created_utc;
        public float duration_s;
        public RecordedSummaryMetrics summary = new RecordedSummaryMetrics();
        public List<RecordedTrajectoryPoint> trajectory = new List<RecordedTrajectoryPoint>();
        public List<RecordedTimelineEvent> events = new List<RecordedTimelineEvent>();
    }

    /// <summary>
    /// Member 4 local JSON session recorder (FR-067..FR-069).
    /// Writes ONLY local JSON files (key F9 or Save()); NEVER posts to the backend
    /// (Member 3 SimulationSessionRecorder is the single backend poster, avoiding double counting).
    /// </summary>
    public class SessionRecorder : MonoBehaviour
    {
        private static readonly HashSet<SessionRecorder> ActiveRecorders = new HashSet<SessionRecorder>();
        public static bool AnyRecordingActive => ActiveRecorders.Count > 0;

        [Header("References (auto-resolved)")]
        public ScopeController scope;
        public LaserMachine laser;
        public FragmentManager fragments;
        public BasketController basket;
        public InstrumentKit instrumentKit;
        public FluidSimulationManager fluidManager;
        public TissueSystem tissueSystem;

        [Header("Recording Settings")]
        public bool autoStart = true;
        public float sampleIntervalS = 0.05f;
        public Key saveKey = Key.F9;
        public bool inputEnabled = true;

        public bool IsRecording { get; private set; }
        public string LastSavedPath { get; private set; } = "";
        public int TrajectoryCount => data.trajectory.Count;
        public int EventCount => data.events.Count;
        public MovementTracker Tracker { get; private set; } = new MovementTracker();

        private RecordedSessionData data = new RecordedSessionData();
        private float startTimeS;
        private float nextSampleTimeS;
        private float lastEventTimeS;

        private void Awake()
        {
            ResolveReferences();
            if (autoStart) StartRecording();
        }

        private void OnEnable()
        {
            Hook(true);
        }

        private void OnDisable()
        {
            Hook(false);
            ActiveRecorders.Remove(this);
        }

        private void OnDestroy()
        {
            ActiveRecorders.Remove(this);
        }

        public void ResolveReferences()
        {
            if (scope == null) scope = FindFirstObjectByType<ScopeController>();
            if (scope != null)
            {
                if (laser == null) laser = scope.GetComponent<LaserMachine>();
                if (basket == null) basket = scope.GetComponent<BasketController>();
                if (instrumentKit == null) instrumentKit = scope.GetComponent<InstrumentKit>();
                if (fluidManager == null) fluidManager = scope.GetComponent<FluidSimulationManager>();
                if (tissueSystem == null) tissueSystem = scope.GetComponent<TissueSystem>();
            }
            if (fragments == null) fragments = FragmentManager.Existing ?? FindFirstObjectByType<FragmentManager>();
        }

        public void HookComponents(
            ScopeController s,
            LaserMachine l = null,
            FragmentManager f = null,
            BasketController b = null,
            InstrumentKit k = null,
            FluidSimulationManager fl = null)
        {
            Hook(false);
            scope = s;
            laser = l != null ? l : (s != null ? s.GetComponent<LaserMachine>() : null);
            fragments = f != null ? f : (FragmentManager.Existing ?? FindFirstObjectByType<FragmentManager>());
            basket = b != null ? b : (s != null ? s.GetComponent<BasketController>() : null);
            instrumentKit = k != null ? k : (s != null ? s.GetComponent<InstrumentKit>() : null);
            fluidManager = fl != null ? fl : (s != null ? s.GetComponent<FluidSimulationManager>() : null);
            tissueSystem = s != null ? s.GetComponent<TissueSystem>() : null;
            if (isActiveAndEnabled) Hook(true);
        }

        public void StartRecording()
        {
            data = new RecordedSessionData { created_utc = DateTime.UtcNow.ToString("o") };
            Tracker.Reset();
            startTimeS = Time.time;
            nextSampleTimeS = 0f;
            lastEventTimeS = 0f;
            IsRecording = true;
            ActiveRecorders.Add(this);
            SampleNow(0f);
        }

        public void StopRecording()
        {
            if (!IsRecording) return;
            SampleNow(Mathf.Max(lastEventTimeS, Time.time - startTimeS));
            IsRecording = false;
            ActiveRecorders.Remove(this);
        }

        private void Update()
        {
            Keyboard kb = Keyboard.current;
            if (inputEnabled && kb != null && kb[saveKey].wasPressedThisFrame)
            {
                Save();
            }

            if (!IsRecording) return;
            float elapsed = Time.time - startTimeS;
            if (elapsed >= nextSampleTimeS)
            {
                SampleNow(elapsed);
                nextSampleTimeS = elapsed + Mathf.Max(0.01f, sampleIntervalS);
            }
        }

        public void SampleNow(float elapsedOverride = -1f)
        {
            if (scope == null || scope.tip == null) return;
            float t = elapsedOverride >= 0f ? elapsedOverride : Mathf.Max(0f, Time.time - startTimeS);
            if (t > lastEventTimeS) lastEventTimeS = t;
            InstrumentState st = scope.State;
            Tracker.Record(st.tipPosition);

            data.trajectory.Add(new RecordedTrajectoryPoint
            {
                time_s = t,
                position = new[] { st.tipPosition.x, st.tipPosition.y, st.tipPosition.z },
                rotation = new[] { st.tipRotation.x, st.tipRotation.y, st.tipRotation.z, st.tipRotation.w },
                depth_m = st.insertionDepth,
                articulation_deg = st.articulation,
                path = scope.ActivePathName ?? "main"
            });
            data.duration_s = Mathf.Max(data.duration_s, t);
        }

        public RecordedSessionData BuildSnapshot()
        {
            if (fragments == null) fragments = FragmentManager.Existing;
            var s = data.summary;
            s.collision_count = scope != null ? scope.ContactCount : s.collision_count;
            s.laser_activation_count = laser != null ? laser.ActivationLog.Count : s.laser_activation_count;
            s.laser_pulse_count = laser != null ? laser.TotalPulses : s.laser_pulse_count;
            s.laser_delivered_energy_j = laser != null ? laser.TotalEnergyJ : s.laser_delivered_energy_j;
            s.fragment_count_generated = fragments != null ? fragments.FragmentCount : s.fragment_count_generated;
            s.fragments_retrieved = basket != null ? basket.RetrievedCount : s.fragments_retrieved;
            s.retrieved_volume_mm3 = basket != null ? basket.RetrievedVolumeMm3 : s.retrieved_volume_mm3;
            s.residual_fragment_volume_mm3 = fragments != null ? fragments.ResidualVolumeMm3 : s.residual_fragment_volume_mm3;
            s.initial_stone_volume_mm3 = fragments != null ? fragments.InitialVolumeMm3 : s.initial_stone_volume_mm3;
            s.movement_segments = Tracker.SegmentCount;
            s.movement_distance_mm = Tracker.TotalDistanceM * 1000f;

            if (fluidManager != null)
            {
                s.max_intrarenal_pressure_mmhg = fluidManager.MaxIntrarenalPressureMmHg;
                s.time_above_pressure_threshold_s = fluidManager.TimeAbovePressureThresholdS;
                s.max_fluid_temperature_rise_k = fluidManager.MaxFluidTemperatureRiseK;
                s.min_visibility = fluidManager.MinVisibility;
                s.mean_flow_ml_min = fluidManager.MeanFlowMlMin;
            }
            if (tissueSystem != null)
            {
                s.bleeding_events = tissueSystem.BleedingEventCount;
                s.total_bleed_mm3 = Math.Round(tissueSystem.TotalBleedMm3, 3);
                s.max_irritation = Mathf.Round(tissueSystem.MaxIrritation * 1000f) / 1000f;
            }
            data.duration_s = Mathf.Max(data.duration_s, lastEventTimeS);
            return data;
        }

        public string Save(string filePath = null)
        {
            if (string.IsNullOrEmpty(filePath))
            {
                string fname = $"surgitwin_m4_session_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json";
                filePath = Path.Combine(Application.persistentDataPath, fname);
            }
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            RecordedSessionData snap = BuildSnapshot();
            File.WriteAllText(filePath, JsonConvert.SerializeObject(snap, Formatting.Indented));
            LastSavedPath = filePath;
            Debug.Log($"[SessionRecorder] Saved local session archive ({snap.trajectory.Count} poses, {snap.events.Count} events) -> '{filePath}'");
            return filePath;
        }

        private void Hook(bool sub)
        {
            if (scope != null)
            {
                scope.WallContact -= OnWallContact;
                if (sub) scope.WallContact += OnWallContact;
            }
            if (laser != null)
            {
                laser.ActivationStarted -= OnLaserStart;
                laser.ActivationEnded -= OnLaserEnd;
                if (sub)
                {
                    laser.ActivationStarted += OnLaserStart;
                    laser.ActivationEnded += OnLaserEnd;
                }
            }
            if (fragments != null)
            {
                fragments.BodySplit -= OnBodySplit;
                if (sub) fragments.BodySplit += OnBodySplit;
            }
            if (basket != null)
            {
                basket.BasketOpened -= OnBasketOpened;
                basket.BasketClosed -= OnBasketClosed;
                basket.FragmentCaptured -= OnFragmentCaptured;
                basket.FragmentRetrieved -= OnFragmentRetrieved;
                if (sub)
                {
                    basket.BasketOpened += OnBasketOpened;
                    basket.BasketClosed += OnBasketClosed;
                    basket.FragmentCaptured += OnFragmentCaptured;
                    basket.FragmentRetrieved += OnFragmentRetrieved;
                }
            }
            if (instrumentKit != null)
            {
                instrumentKit.LocalTelemetryEmitted -= OnLocalTelemetry;
                if (sub) instrumentKit.LocalTelemetryEmitted += OnLocalTelemetry;
            }
            if (fluidManager != null)
            {
                fluidManager.LocalTelemetryEmitted -= OnLocalTelemetry;
                if (sub) fluidManager.LocalTelemetryEmitted += OnLocalTelemetry;
            }
            if (tissueSystem != null)
            {
                tissueSystem.LocalTelemetryEmitted -= OnLocalTelemetry;
                if (sub) tissueSystem.LocalTelemetryEmitted += OnLocalTelemetry;
            }
        }

        private void RecordEvt(string eventType, string instrumentId, Vector3 pos, Dictionary<string, object> p = null)
        {
            if (!IsRecording) return;
            float t = Mathf.Max(0f, Time.time - startTimeS);
            if (t > lastEventTimeS) lastEventTimeS = t;
            data.events.Add(new RecordedTimelineEvent
            {
                time_s = t,
                event_type = eventType,
                instrument_id = instrumentId,
                position = new[] { pos.x, pos.y, pos.z },
                parameters = p ?? new Dictionary<string, object>()
            });
            data.duration_s = Mathf.Max(data.duration_s, t);
        }

        private Vector3 TipPos => scope != null && scope.tip != null ? scope.tip.position : Vector3.zero;

        private void OnWallContact(ScopeContact c)
        {
            RecordEvt("collision", "ureteroscope_01", c.point, new Dictionary<string, object>
            {
                ["collider_name"] = c.colliderName,
                ["path"] = c.pathName,
                ["depth_mm"] = c.depth * 1000f
            });
        }

        private void OnLaserStart(LaserActivationRecord r)
        {
            if (r == null) return;
            RecordEvt("laser_activation", "laser_01", r.fibrePosStart, new Dictionary<string, object>
            {
                ["energy_j"] = r.energyPerPulseJ,
                ["frequency_hz"] = r.frequencyHz
            });
        }

        private void OnLaserEnd(LaserActivationRecord r)
        {
            if (r == null) return;
            RecordEvt("laser_deactivation", "laser_01", r.fibrePosEnd, new Dictionary<string, object>
            {
                ["pulse_count"] = r.pulseCount,
                ["delivered_energy_j"] = r.totalEnergyJ
            });
        }

        private void OnBodySplit(StoneBody parent, StoneBody[] children)
        {
            if (children == null) return;
            for (int i = 0; i < children.Length; i++)
            {
                if (children[i] == null) continue;
                RecordEvt("fragment_generation", "laser_01", children[i].transform.position, new Dictionary<string, object>
                {
                    ["fragment_id"] = children[i].name,
                    ["volume_mm3"] = children[i].VolumeMm3
                });
            }
        }

        private void OnBasketOpened() => RecordEvt("basket_opening", "basket_01", TipPos);
        private void OnBasketClosed() => RecordEvt("basket_closing", "basket_01", TipPos);
        private void OnFragmentCaptured(StoneBody b) =>
            RecordEvt("fragment_capture", "basket_01", b != null ? b.transform.position : TipPos,
                new Dictionary<string, object> { ["fragment_id"] = b != null ? b.name : "" });
        private void OnFragmentRetrieved(string id, float volMm3) =>
            RecordEvt("fragment_retrieval", "basket_01", TipPos,
                new Dictionary<string, object> { ["fragment_id"] = id, ["volume_mm3"] = volMm3 });
        private void OnLocalTelemetry(string type, string id, Vector3 pos, Dictionary<string, object> p) =>
            RecordEvt(type, id, pos, p);
    }
}
