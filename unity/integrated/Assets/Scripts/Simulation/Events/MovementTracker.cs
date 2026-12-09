using UnityEngine;

namespace SurgiTwin.Simulation.Events
{
    /// <summary>
    /// Tracks distinct intentional movement segments of an instrument tip, ignoring sub-threshold jitter
    /// and counting directional reversals as new segments (FR-067 / telemetry analytics, uncalibrated).
    /// </summary>
    public sealed class MovementTracker
    {
        private readonly float jitterThresholdM;
        private readonly float dotReverseThreshold;

        private bool hasAnchor;
        private bool hasDirection;
        private Vector3 anchorPos;
        private Vector3 prevDir;

        public int SegmentCount { get; private set; }
        public float TotalDistanceM { get; private set; }

        public MovementTracker(float jitterThresholdM = 0.0005f, float dotReverseThreshold = 0f)
        {
            this.jitterThresholdM = Mathf.Max(0f, jitterThresholdM);
            this.dotReverseThreshold = dotReverseThreshold;
        }

        public void Reset()
        {
            hasAnchor = false;
            hasDirection = false;
            anchorPos = Vector3.zero;
            prevDir = Vector3.zero;
            SegmentCount = 0;
            TotalDistanceM = 0f;
        }

        public void Record(Vector3 position)
        {
            if (!hasAnchor)
            {
                anchorPos = position;
                hasAnchor = true;
                return;
            }

            Vector3 delta = position - anchorPos;
            float dist = delta.magnitude;
            if (dist < jitterThresholdM)
            {
                return;
            }

            Vector3 dir = delta / dist;
            TotalDistanceM += dist;
            anchorPos = position;

            if (!hasDirection)
            {
                hasDirection = true;
                prevDir = dir;
                SegmentCount = 1;
                return;
            }

            if (Vector3.Dot(dir, prevDir) <= dotReverseThreshold)
            {
                SegmentCount++;
            }
            prevDir = dir;
        }
    }
}
