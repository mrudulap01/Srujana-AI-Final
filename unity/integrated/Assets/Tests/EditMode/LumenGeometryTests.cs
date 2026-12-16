using System.Collections.Generic;
using NUnit.Framework;
using SurgiTwin.Simulation.Anatomy;
using UnityEngine;

namespace SurgiTwin.Tests.EditMode
{
    public class LumenGeometryTests
    {
        private readonly List<Object> cleanup = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = cleanup.Count - 1; i >= 0; i--)
            {
                if (cleanup[i] != null) Object.DestroyImmediate(cleanup[i]);
            }
            cleanup.Clear();
            LumenBuilder.smoothLumenGeometry = true;
        }

        [Test]
        public void EncloseStone_BuildsSmoothDomeAndEnclosesEntireStoneSphere()
        {
            LumenBuilder.smoothLumenGeometry = true;

            var pts = new Vector3[11];
            var rad = new float[11];
            for (int i = 0; i <= 10; i++)
            {
                pts[i] = new Vector3(i * 0.002f, 0f, 0f); // 20 mm calyx
                rad[i] = 0.003f;
            }
            Vector3 stoneCenter = pts[10];
            float stoneRadius = 0.0045f;
            float enclose = stoneRadius + 0.001f;

            LumenBuilder.EncloseStone(ref pts, ref rad, enclose);

            // Origin neck at hub (index 0) must not explode outward when stone is far enough along calyx
            Assert.Less(rad[0], 0.0035f, "Neck at hub should stay close to calyx base radius.");
            // Dome apex tapers smoothly down to a closed tip instead of a flat cylindrical cliff
            Assert.LessOrEqual(rad[rad.Length - 1], 0.0005f, "Dome apex should close smoothly.");

            var field = new LumenField { hub = pts[0], hubRadius = 0.007f };
            field.tubePts.Add(pts);
            field.tubeRad.Add(rad);

            Assert.IsTrue(field.ContainsSphere(stoneCenter, stoneRadius),
                "Original stone sphere must remain completely enclosed.");
            Assert.Less(field.SignedClearance(stoneCenter + Vector3.right * (enclose + 0.002f)), 0f,
                "Points past the dome apex must be outside the lumen (no phantom extension past wall).");
        }

        [Test]
        public void BuildHubAndTube_SeamlessJunctionLeavesNoMissingBoundaryBand()
        {
            LumenBuilder.smoothLumenGeometry = true;

            var field = new LumenField
            {
                hub = Vector3.zero,
                hubRadius = 0.007f,
            };
            var tubePts = new List<Vector3>();
            var tubeRad = new List<float>();
            for (int i = 0; i <= 10; i++)
            {
                tubePts.Add(new Vector3(i * 0.002f, 0f, 0f));
                tubeRad.Add(0.0035f);
            }
            field.tubePts.Add(tubePts.ToArray());
            field.tubeRad.Add(tubeRad.ToArray());

            Mesh tubeMesh = LumenBuilder.BuildTube(field, 0, true, "CalyxTube", 24);
            Mesh hubMesh = LumenBuilder.BuildHub(field, "HubMesh");
            cleanup.Add(tubeMesh);
            cleanup.Add(hubMesh);

            Assert.Greater(tubeMesh.triangles.Length, 0);
            Assert.Greater(hubMesh.triangles.Length, 0);

            // Verify tube has kept vertices touching/overlapping inside the hub boundary (distance <= hubRadius)
            // so there is no gap between the tube mouth and hub sphere.
            float minDistFromHubCenter = float.MaxValue;
            Vector3[] tubeVerts = tubeMesh.vertices;
            int[] tubeTris = tubeMesh.triangles;
            for (int i = 0; i < tubeTris.Length; i++)
            {
                minDistFromHubCenter = Mathf.Min(minDistFromHubCenter, tubeVerts[tubeTris[i]].magnitude);
            }
            Assert.LessOrEqual(minDistFromHubCenter, field.hubRadius + 0.0005f,
                "Tube seam must reach/overlap the hub sphere without leaving an open band.");
        }
    }
}
