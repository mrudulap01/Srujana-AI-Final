using System;
using System.Collections.Generic;
using UnityEngine;

namespace SurgiTwin.Simulation.Fragmentation
{
    /// <summary>
    /// Registry of all stones and fragments. Tracks counts and volumes (FR-048, FR-049).
    /// Step 10's event recorder subscribes to the events below.
    /// </summary>
    public class FragmentManager : MonoBehaviour
    {
        static FragmentManager instance;
        public static FragmentManager Existing { get { return instance; } }

        public static FragmentManager Instance
        {
            get
            {
                if (instance == null) instance = FindFirstObjectByType<FragmentManager>();
                if (instance == null) instance = new GameObject("FragmentManager").AddComponent<FragmentManager>();
                return instance;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { instance = null; }

        public FragmentationSettings settings = new FragmentationSettings();
        public int maxFragments = 150;
        public int maxMeshRebuildsPerFrame = 2;
        public bool showHud = true;
        public bool fragmentsFollowFlow = true;

        public event Action<StoneBody, StoneBody[]> BodySplit;   // parent, children
        public event Action<StoneBody> BodyRetrieved;
        public event Action<float> DustCreated;                  // m^3
        public event Action Changed;

        readonly List<StoneBody> bodies = new List<StoneBody>();
        Transform root;
        int serial;
        int lastRebuildFrame = -1;
        int rebuildsThisFrame;
        bool loggedOverflow;

        public double InitialVolumeMm3 { get; private set; }
        public double DustVolumeMm3 { get; private set; }
        public double RetrievedVolumeMm3 { get; private set; }
        public IList<StoneBody> Bodies { get { return bodies; } }

        public Transform Root
        {
            get
            {
                if (root == null)
                {
                    var go = new GameObject("Fragments");
                    go.transform.SetParent(transform, false);
                    root = go.transform;
                }
                return root;
            }
        }

        void Awake()
        {
            if (instance != null && instance != this) { Destroy(this); return; }
            instance = this;
        }

        public int NextSerial() { return ++serial; }

        public void Register(StoneBody b)
        {
            if (bodies.Contains(b)) return;
            bodies.Add(b);
            if (!b.isFragment) InitialVolumeMm3 += b.VolumeMm3;
            if (Changed != null) Changed();
        }

        public void Unregister(StoneBody b)
        {
            if (bodies.Remove(b) && Changed != null) Changed();
        }

        public void AddDust(float volumeM3)
        {
            DustVolumeMm3 += volumeM3 * 1e9;
            if (DustCreated != null) DustCreated(volumeM3);
        }

        public void NotifySplit(StoneBody parent, StoneBody[] children)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < children.Length; i++)
                sb.Append(children[i].VolumeMm3.ToString("F1")).Append(i < children.Length - 1 ? ", " : "");
            Debug.Log("Stone '" + parent.rootStoneId + "' split into " + children.Length + " pieces (mm3: " + sb + ").");
            if (BodySplit != null) BodySplit(parent, children);
        }

        /// <summary>Used by the basket in Step 9.</summary>
        public void NotifyRetrieved(StoneBody b)
        {
            RetrievedVolumeMm3 += b.VolumeMm3;
            if (BodyRetrieved != null) BodyRetrieved(b);
            if (Changed != null) Changed();
        }

        public void NotifyChanged() { if (Changed != null) Changed(); }

        public bool TryConsumeRebuildSlot()
        {
            int frame = Time.frameCount;
            if (frame != lastRebuildFrame)
            {
                lastRebuildFrame = frame;
                rebuildsThisFrame = 0;
            }
            if (rebuildsThisFrame >= Mathf.Max(1, maxMeshRebuildsPerFrame)) return false;
            rebuildsThisFrame++;
            return true;
        }

        public void AddOverflowAsDust(float volumeM3, int droppedCount)
        {
            if (volumeM3 > 0f) AddDust(volumeM3);
            if (!loggedOverflow)
            {
                loggedOverflow = true;
                Debug.LogWarning($"FragmentManager: Fragment count cap ({maxFragments}) reached; {droppedCount} overflow piece(s) converted to dust (simulated).");
            }
        }

        public int FragmentCount
        {
            get { int n = 0; foreach (StoneBody b in bodies) if (b.isFragment && !b.IsRetrieved) n++; return n; }
        }

        public double ResidualVolumeMm3
        {
            get { double v = 0; foreach (StoneBody b in bodies) if (!b.IsRetrieved) v += b.VolumeMm3; return v; }
        }

        void OnGUI()
        {
            if (!showHud || !Application.isPlaying) return;
            string text = "FRAGMENTATION - simulated, UNCALIBRATED\n" +
                          "Fragments: " + FragmentCount + "    Bodies: " + bodies.Count + "\n" +
                          "Residual: " + ResidualVolumeMm3.ToString("F2") + " mm3  (initial " + InitialVolumeMm3.ToString("F2") + ")\n" +
                          "Dust: " + DustVolumeMm3.ToString("F2") + " mm3   Retrieved: " + RetrievedVolumeMm3.ToString("F2") + " mm3";
            GUI.Box(new Rect(Screen.width - 350f, 10f, 340f, 76f), text);
        }
    }
}