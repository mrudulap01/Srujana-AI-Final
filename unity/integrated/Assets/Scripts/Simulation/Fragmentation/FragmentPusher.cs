using UnityEngine;
using SurgiTwin.Simulation.Anatomy;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;

namespace SurgiTwin.Simulation.Fragmentation
{
    /// <summary>
    /// Displaces loose fragments (layer Fragment) out of the way of the scope tip, extended laser
    /// fibre, and extended basket sheath without blocking or stalling kinematic scope motion.
    /// Zero per-frame heap allocations.
    /// </summary>
    [RequireComponent(typeof(ScopeController))]
    public class FragmentPusher : MonoBehaviour
    {
        public bool pushingEnabled = true;
        public bool enforceRadiusContainment = true;
        public float maxPushPerStepM = 0.004f;
        public float tipProbeRadiusM = 0.0018f;
        public float capsuleMarginM = 0.0002f;

        ScopeController scope;
        LaserMachine laser;
        BasketController basket;

        SphereCollider tipProbe;
        CapsuleCollider channelProbe;
        readonly Collider[] overlapBuffer = new Collider[32];
        int fragmentMask = -1;

        void Awake()
        {
            ResolveDependencies();
            EnsureProbes();
        }

        public void ResolveDependencies()
        {
            if (scope == null) scope = GetComponent<ScopeController>();
            if (laser == null) laser = GetComponent<LaserMachine>();
            if (basket == null) basket = GetComponent<BasketController>();
        }

        void EnsureProbes()
        {
            if (tipProbe == null)
            {
                var go = new GameObject("_TipPushProbe") { hideFlags = HideFlags.HideAndDontSave };
                go.layer = gameObject.layer;
                tipProbe = go.AddComponent<SphereCollider>();
                tipProbe.isTrigger = false;
                tipProbe.excludeLayers = ~0;
                tipProbe.radius = Mathf.Max(0.0005f, tipProbeRadiusM);
            }

            if (channelProbe == null)
            {
                var go = new GameObject("_ChannelPushProbe") { hideFlags = HideFlags.HideAndDontSave };
                go.layer = gameObject.layer;
                channelProbe = go.AddComponent<CapsuleCollider>();
                channelProbe.isTrigger = false;
                channelProbe.excludeLayers = ~0;
                channelProbe.direction = 2; // +Z
            }
        }

        void OnDestroy()
        {
            if (tipProbe != null) Destroy(tipProbe.gameObject);
            if (channelProbe != null) Destroy(channelProbe.gameObject);
        }

        void FixedUpdate()
        {
            if (!pushingEnabled) return;
            ResolveDependencies();
            if (scope == null || scope.tip == null) return;

            if (fragmentMask < 0)
            {
                int layer = LayerMask.NameToLayer("Fragment");
                fragmentMask = layer >= 0 ? (1 << layer) : 0;
            }
            if (fragmentMask == 0) return;

            EnsureProbes();

            float tipR = scope.shaft != null ? Mathf.Max(tipProbeRadiusM, scope.shaft.radius + 0.0002f) : tipProbeRadiusM;
            tipProbe.radius = tipR;
            tipProbe.transform.SetPositionAndRotation(scope.tip.position, scope.tip.rotation);
            PushWithProbe(tipProbe, scope.tip.position, tipR + 0.004f);

            if (laser != null && laser.fibreInChannel && laser.FibreVisibleLength > 0.0005f)
            {
                float r = Mathf.Max(0.00015f, laser.settings.fibreDiameterUm * 0.5e-6f + capsuleMarginM);
                Vector3 basePos = scope.tip.TransformPoint(laser.channelOffset);
                PushSegment(basePos, scope.tip.rotation, laser.FibreVisibleLength, r);
            }

            if (basket != null && basket.IsBasketActive && basket.Extension > 0.0005f)
            {
                float r = Mathf.Max(0.00025f, basket.sheathDiameter * 0.5f + capsuleMarginM);
                Vector3 basePos = scope.tip.TransformPoint(basket.channelOffset);
                PushSegment(basePos, scope.tip.rotation, basket.Extension, r);
            }
        }

        void PushSegment(Vector3 baseWorld, Quaternion rot, float lengthM, float radiusM)
        {
            float halfLen = lengthM * 0.5f;
            Vector3 fwd = rot * Vector3.forward;
            Vector3 mid = baseWorld + fwd * halfLen;

            channelProbe.radius = radiusM;
            channelProbe.height = Mathf.Max(radiusM * 2f, lengthM + radiusM * 2f);
            channelProbe.transform.SetPositionAndRotation(mid, rot);

            PushWithProbe(channelProbe, mid, halfLen + radiusM + 0.004f);
        }

        void PushWithProbe(Collider probe, Vector3 searchCenter, float searchRadius)
        {
            int hits = Physics.OverlapSphereNonAlloc(searchCenter, searchRadius, overlapBuffer, fragmentMask, QueryTriggerInteraction.Ignore);
            ILumenBounds lumen = LumenGuard.Current;

            for (int i = 0; i < hits; i++)
            {
                Collider fragCol = overlapBuffer[i];
                overlapBuffer[i] = null;
                if (fragCol == null || fragCol == probe) continue;

                StoneBody body = fragCol.GetComponentInParent<StoneBody>();
                if (body == null || !body.isFragment || body.Status == FragmentStatus.Captured || body.Status == FragmentStatus.Retrieved)
                    continue;

                if (!Physics.ComputePenetration(
                        fragCol, fragCol.transform.position, fragCol.transform.rotation,
                        probe, probe.transform.position, probe.transform.rotation,
                        out Vector3 dir, out float distance))
                    continue;

                if (distance <= 1e-6f) continue;

                float step = Mathf.Min(distance + 0.0003f, maxPushPerStepM);
                Vector3 delta = dir * step;
                Vector3 candidate = fragCol.transform.position + delta;
                float fragRadius = enforceRadiusContainment ? Mathf.Clamp(body.MaxExtentM * 0.45f, 0.0002f, 0.005f) : 0f;

                if (lumen != null && !IsCandidateInside(lumen, candidate, fragRadius))
                {
                    Vector3 tangent = Vector3.Cross(probe.transform.forward, Vector3.up);
                    if (tangent.sqrMagnitude < 1e-6f) tangent = Vector3.right;
                    tangent.Normalize();
                    Vector3 sideCandidate = fragCol.transform.position + tangent * step;
                    if (IsCandidateInside(lumen, sideCandidate, fragRadius)) candidate = sideCandidate;
                    else
                    {
                        sideCandidate = fragCol.transform.position - tangent * step;
                        if (IsCandidateInside(lumen, sideCandidate, fragRadius)) candidate = sideCandidate;
                        else if (enforceRadiusContainment && lumen is ISphereLumenBounds sphereLumen)
                            candidate = sphereLumen.ClampInsideLumen(candidate, fragRadius);
                        else continue;
                    }
                }

                Rigidbody rb = body.GetComponent<Rigidbody>();
                if (rb != null && !rb.isKinematic)
                {
                    rb.MovePosition(candidate);
                    rb.WakeUp();
                }
                else
                {
                    body.transform.position = candidate;
                }
            }
        }

        bool IsCandidateInside(ILumenBounds lumen, Vector3 candidate, float fragRadius)
        {
            if (lumen == null) return true;
            if (enforceRadiusContainment && lumen is ISphereLumenBounds sphereLumen)
                return sphereLumen.IsSphereInsideLumen(candidate, fragRadius);
            return lumen.IsInsideLumen(candidate);
        }
    }
}
