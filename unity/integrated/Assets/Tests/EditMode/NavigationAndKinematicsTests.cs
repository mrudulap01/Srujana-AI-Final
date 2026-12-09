using System.Collections.Generic;
using NUnit.Framework;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Navigation;
using UnityEngine;

namespace SurgiTwin.Tests.EditMode
{
    public class NavigationAndKinematicsTests
    {
        private readonly List<GameObject> cleanup = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            for (int i = cleanup.Count - 1; i >= 0; i--)
            {
                if (cleanup[i] != null) Object.DestroyImmediate(cleanup[i]);
            }
            cleanup.Clear();
        }

        private CenterlinePath CreatePath(List<Vector3> pts, int samplesPerSegment = 32)
        {
            var go = new GameObject("Path_" + cleanup.Count);
            cleanup.Add(go);
            var p = go.AddComponent<CenterlinePath>();
            p.samplesPerSegment = samplesPerSegment;
            p.SetLocalPoints(pts);
            return p;
        }

        [Test]
        public void CenterlinePath_StraightLengthExtrapolationQuarterCircleAndControlDistances()
        {
            var straight = CreatePath(new List<Vector3>
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(0f, 0f, 0.04f),
                new Vector3(0f, 0f, 0.10f)
            });

            Assert.AreEqual(0.10f, straight.Length, 1e-4f);
            Assert.AreEqual(0f, straight.ControlPointDistance(0), 1e-4f);
            Assert.AreEqual(0.04f, straight.ControlPointDistance(1), 1e-4f);
            Assert.AreEqual(0.10f, straight.ControlPointDistance(2), 1e-4f);

            // Extrapolate before start and past end
            straight.Sample(-0.02f, out Vector3 beforePos, out _);
            straight.Sample(0.13f, out Vector3 afterPos, out _);
            Assert.LessOrEqual(Vector3.Distance(beforePos, new Vector3(0f, 0f, -0.02f)), 1e-4f);
            Assert.LessOrEqual(Vector3.Distance(afterPos, new Vector3(0f, 0f, 0.13f)), 1e-4f);

            // Quarter circle arc length within 1%
            const float radius = 0.04f;
            var arcPts = new List<Vector3>();
            const int arcSegs = 24;
            for (int i = 0; i <= arcSegs; i++)
            {
                float a = (Mathf.PI * 0.5f) * i / arcSegs;
                arcPts.Add(new Vector3(radius * Mathf.Sin(a), 0f, radius * (1f - Mathf.Cos(a))));
            }
            CenterlinePath arc = CreatePath(arcPts, 16);
            float expectedArc = 0.5f * Mathf.PI * radius;
            float relErr = Mathf.Abs(arc.Length - expectedArc) / expectedArc;
            Assert.Less(relErr, 0.01f, $"Quarter-circle length {arc.Length:F6} differs from {expectedArc:F6} by {relErr:P3}");
        }

        [Test]
        public void PathNetwork_NamesAndJunctionDepth()
        {
            CenterlinePath trunk = CreatePath(new List<Vector3>
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(0f, 0f, 0.06f),
                new Vector3(0f, 0f, 0.12f)
            });

            var go = new GameObject("Net");
            cleanup.Add(go);
            var net = go.AddComponent<PathNetwork>();
            net.trunk = trunk;
            net.branches.Add(trunk);
            net.branchNames.Add("Upper calyx");
            net.junctionIndex = 1;

            Assert.AreEqual("main", net.NameOf(-1));
            Assert.AreEqual("Upper calyx", net.NameOf(0));
            Assert.AreEqual("branch 2", net.NameOf(2));
            Assert.AreEqual(0.06f, net.JunctionDepth(trunk), 1e-4f);
        }

        [Test]
        public void ScopeKinematics_Zero90AndMirror60Degrees()
        {
            const float L = 0.025f;
            CenterlinePath straight = CreatePath(new List<Vector3>
            {
                Vector3.zero,
                new Vector3(0f, 0f, 0.10f)
            });

            const int steps = 40;
            var pos = new Vector3[steps + 1];
            var rot = new Quaternion[steps + 1];

            // Zero bend stays on path
            ScopeKinematics.ComputeBendSection(straight, 0.02f, L, 0f, 0f, steps, pos, rot);
            Assert.LessOrEqual(Vector3.Distance(pos[steps], new Vector3(0f, 0f, 0.045f)), 1e-4f);

            // 90 deg bend: along = lateral = L * 2 / pi = 15.915 mm within 0.5 mm
            ScopeKinematics.ComputeBendSection(straight, 0.02f, L, 90f, 0f, steps, pos, rot);
            Vector3 tipDelta = pos[steps] - pos[0];
            float expected = L * 2f / Mathf.PI; // ~0.0159155 m
            Assert.LessOrEqual(Mathf.Abs(tipDelta.z - expected), 0.0005f, $"Along {tipDelta.z * 1000f:F2}mm vs {expected * 1000f:F2}mm");
            Assert.LessOrEqual(Mathf.Abs(Mathf.Abs(tipDelta.y) - expected), 0.0005f, $"Lateral {Mathf.Abs(tipDelta.y) * 1000f:F2}mm vs {expected * 1000f:F2}mm");

            // +/-60 deg mirror across path axis
            var posPos = new Vector3[steps + 1];
            var posNeg = new Vector3[steps + 1];
            var rotDummy = new Quaternion[steps + 1];
            ScopeKinematics.ComputeBendSection(straight, 0.02f, L, 60f, 0f, steps, posPos, rotDummy);
            ScopeKinematics.ComputeBendSection(straight, 0.02f, L, -60f, 0f, steps, posNeg, rotDummy);

            Assert.AreEqual(posPos[steps].z, posNeg[steps].z, 1e-4f);
            Assert.AreEqual(posPos[steps].x, posNeg[steps].x, 1e-4f);
            Assert.AreEqual(posPos[steps].y, -posNeg[steps].y, 1e-4f);
        }
    }
}
