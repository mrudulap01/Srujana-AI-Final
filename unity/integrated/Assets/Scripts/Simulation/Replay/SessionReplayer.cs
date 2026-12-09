using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using SurgiTwin.Simulation.Events;
using UnityEngine;

namespace SurgiTwin.Simulation.Replay
{
    /// <summary>
    /// Read-only playback of a local SessionRecorder JSON archive (SRS FR-070).
    /// Spawns a collider-free semi-transparent ghost scope, supports speeds 0.25x..4x,
    /// pause/resume, time scrubbing, event timeline inspection, and refuses to run
    /// while any live session recording is active.
    /// </summary>
    public class SessionReplayer : MonoBehaviour
    {
        public static Func<bool> ExternalLiveSessionCheck;

        [Header("Playback Controls")]
        [Range(0.25f, 4f)] public float playbackSpeed = 1f;
        public bool showPanel = false;

        public RecordedSessionData LoadedData { get; private set; }
        public RecordedSummaryMetrics LoadedSummary => LoadedData != null ? LoadedData.summary : null;
        public bool IsLoaded => LoadedData != null && LoadedData.trajectory != null && LoadedData.trajectory.Count > 0;
        public bool IsPlaying { get; private set; }
        public bool IsPaused { get; private set; }
        public float CurrentTimeS { get; private set; }
        public float DurationS => LoadedData != null ? LoadedData.duration_s : 0f;
        public Vector3 CurrentTipPosition { get; private set; }
        public Quaternion CurrentTipRotation { get; private set; } = Quaternion.identity;
        public string RefusalReason { get; private set; } = "";
        public GameObject GhostScopeObject => ghostRoot;

        private GameObject ghostRoot;
        private Material ghostMat;

        private void Awake()
        {
            EnsureGhostScope();
        }

        private void OnDestroy()
        {
            if (ghostRoot != null) Destroy(ghostRoot);
            if (ghostMat != null) Destroy(ghostMat);
        }

        private void Update()
        {
            if (!IsPlaying || IsPaused || !IsLoaded) return;
            if (IsLiveSessionActive())
            {
                Stop();
                RefusalReason = "Refused: live session became active during replay.";
                Debug.LogWarning("[SessionReplayer] " + RefusalReason);
                return;
            }
            Step(Time.deltaTime);
        }

        public static bool IsLiveSessionActive()
        {
            if (SessionRecorder.AnyRecordingActive) return true;
            if (ExternalLiveSessionCheck != null && ExternalLiveSessionCheck()) return true;
            return false;
        }

        public bool LoadFromFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                Debug.LogWarning($"[SessionReplayer] File not found: '{path}'");
                return false;
            }
            return LoadFromJson(File.ReadAllText(path));
        }

        public bool LoadFromJson(string json)
        {
            Stop();
            if (string.IsNullOrEmpty(json)) return false;
            try
            {
                LoadedData = JsonConvert.DeserializeObject<RecordedSessionData>(json);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[SessionReplayer] Failed to parse session JSON: {ex.Message}");
                LoadedData = null;
                return false;
            }
            if (!IsLoaded)
            {
                Debug.LogWarning("[SessionReplayer] Session JSON has no trajectory points.");
                return false;
            }
            Seek(0f);
            return true;
        }

        public bool Play()
        {
            RefusalReason = "";
            if (!IsLoaded)
            {
                RefusalReason = "No replay archive loaded.";
                return false;
            }
            if (IsLiveSessionActive())
            {
                RefusalReason = "Cannot start replay while a live session is active.";
                Debug.LogWarning("[SessionReplayer] " + RefusalReason);
                return false;
            }
            EnsureGhostScope();
            if (ghostRoot != null) ghostRoot.SetActive(true);
            IsPlaying = true;
            IsPaused = false;
            return true;
        }

        public void Pause()
        {
            if (IsPlaying) IsPaused = true;
        }

        public void Resume()
        {
            if (IsPlaying && !IsLiveSessionActive()) IsPaused = false;
        }

        public void TogglePause()
        {
            if (!IsPlaying) Play();
            else IsPaused = !IsPaused;
        }

        public void Stop()
        {
            IsPlaying = false;
            IsPaused = false;
            CurrentTimeS = 0f;
            if (ghostRoot != null) ghostRoot.SetActive(false);
        }

        public void SetSpeed(float speed)
        {
            playbackSpeed = Mathf.Clamp(speed, 0.25f, 4f);
        }

        public void Seek(float timeS)
        {
            if (!IsLoaded) return;
            CurrentTimeS = Mathf.Clamp(timeS, 0f, DurationS);
            SampleAt(CurrentTimeS, out Vector3 p, out Quaternion r);
            CurrentTipPosition = p;
            CurrentTipRotation = r;
            EnsureGhostScope();
            if (ghostRoot != null)
            {
                ghostRoot.transform.SetPositionAndRotation(p, r);
            }
        }

        public void Step(float unscaledDt)
        {
            if (!IsLoaded || unscaledDt <= 0f) return;
            float next = CurrentTimeS + unscaledDt * Mathf.Clamp(playbackSpeed, 0.25f, 4f);
            if (next >= DurationS)
            {
                Seek(DurationS);
                IsPaused = true;
            }
            else
            {
                Seek(next);
            }
        }

        public void SampleAt(float timeS, out Vector3 pos, out Quaternion rot)
        {
            List<RecordedTrajectoryPoint> traj = LoadedData.trajectory;
            if (traj == null || traj.Count == 0)
            {
                pos = Vector3.zero;
                rot = Quaternion.identity;
                return;
            }
            if (timeS <= traj[0].time_s || traj.Count == 1)
            {
                pos = ToVec3(traj[0].position);
                rot = ToQuat(traj[0].rotation);
                return;
            }
            int last = traj.Count - 1;
            if (timeS >= traj[last].time_s)
            {
                pos = ToVec3(traj[last].position);
                rot = ToQuat(traj[last].rotation);
                return;
            }

            // Binary search bracketing keyframes
            int lo = 0, hi = last;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (traj[mid].time_s <= timeS) lo = mid;
                else hi = mid;
            }

            RecordedTrajectoryPoint a = traj[lo];
            RecordedTrajectoryPoint b = traj[hi];
            float span = Mathf.Max(1e-6f, b.time_s - a.time_s);
            float f = Mathf.Clamp01((timeS - a.time_s) / span);
            pos = Vector3.Lerp(ToVec3(a.position), ToVec3(b.position), f);
            rot = Quaternion.Slerp(ToQuat(a.rotation), ToQuat(b.rotation), f);
        }

        public List<RecordedTimelineEvent> GetEventsUpTo(float timeS)
        {
            var list = new List<RecordedTimelineEvent>();
            if (LoadedData == null || LoadedData.events == null) return list;
            for (int i = 0; i < LoadedData.events.Count; i++)
            {
                if (LoadedData.events[i].time_s <= timeS + 1e-4f) list.Add(LoadedData.events[i]);
            }
            return list;
        }

        private void EnsureGhostScope()
        {
            if (ghostRoot != null) return;
            ghostRoot = new GameObject("GhostScopeReplay");
            ghostRoot.SetActive(false);

            Shader sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            ghostMat = new Material(sh) { name = "GhostScopeMat_Runtime" };
            ghostMat.color = new Color(0.20f, 0.85f, 1.00f, 0.45f);

            GameObject tipVis = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            DestroyImmediate(tipVis.GetComponent<Collider>()); // strictly no colliders on ghost scope
            tipVis.name = "GhostTip";
            tipVis.transform.SetParent(ghostRoot.transform, false);
            tipVis.transform.localScale = new Vector3(0.0028f, 0.004f, 0.0028f);
            tipVis.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            tipVis.GetComponent<Renderer>().sharedMaterial = ghostMat;
        }

        private static Vector3 ToVec3(float[] v)
        {
            if (v == null || v.Length < 3) return Vector3.zero;
            return new Vector3(v[0], v[1], v[2]);
        }

        private static Quaternion ToQuat(float[] q)
        {
            if (q == null || q.Length < 4) return Quaternion.identity;
            return new Quaternion(q[0], q[1], q[2], q[3]);
        }

        private void OnGUI()
        {
            if (!showPanel || !Application.isPlaying) return;
            GUILayout.BeginArea(new Rect(10f, 10f, 360f, 220f), GUI.skin.box);
            GUILayout.Label("SESSION REPLAY (read-only, simulated)");
            if (!IsLoaded)
            {
                GUILayout.Label("No session JSON loaded.");
                GUILayout.EndArea();
                return;
            }

            GUILayout.Label($"Time: {CurrentTimeS:F2} / {DurationS:F2} s   Speed: {playbackSpeed:F2}x");
            float scrubbed = GUILayout.HorizontalSlider(CurrentTimeS, 0f, Mathf.Max(0.01f, DurationS));
            if (Mathf.Abs(scrubbed - CurrentTimeS) > 0.01f) Seek(scrubbed);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(IsPlaying && !IsPaused ? "Pause" : "Play")) TogglePause();
            if (GUILayout.Button("Stop")) Stop();
            if (GUILayout.Button("0.25x")) SetSpeed(0.25f);
            if (GUILayout.Button("1x")) SetSpeed(1f);
            if (GUILayout.Button("4x")) SetSpeed(4f);
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(RefusalReason)) GUILayout.Label(RefusalReason);

            List<RecordedTimelineEvent> evts = GetEventsUpTo(CurrentTimeS);
            GUILayout.Label($"Events so far: {evts.Count} / {LoadedData.events.Count}");
            if (evts.Count > 0)
            {
                RecordedTimelineEvent last = evts[evts.Count - 1];
                GUILayout.Label($"Latest: [{last.time_s:F2}s] {last.event_type} ({last.instrument_id})");
            }
            GUILayout.EndArea();
        }
    }
}
