using System.Collections.Generic;
using UnityEngine;
using SurgiTwin.Simulation.Navigation;

namespace SurgiTwin.Simulation.Instruments
{
    /// <summary>
    /// Draws the scope: a straight shaft that follows the centerline, then the bending section
    /// (whose points are computed by ScopeKinematics and passed in by ScopeController).
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class ScopeShaftMesh : MonoBehaviour
    {
        public float radius = 0.0014f;          // 2.8 mm diameter
        [Range(6, 48)] public int sides = 16;
        public float visibleLength = 0.30f;     // total drawn length (straight part + bending section)
        [Range(8, 200)] public int straightRings = 48;
        [Range(4, 64)] public int bendRings = 24;

        /// <summary>Number of steps the bending section is divided into.</summary>
        public int BendRings { get { return Mathf.Max(2, bendRings); } }

        Mesh mesh;
        Material ownMaterial;
        Vector3[] verts;
        int[] tris;
        int builtSides = -1, builtStraight = -1, builtBend = -1;

        void Awake()
        {
            var mr = GetComponent<MeshRenderer>();
            if (mr.sharedMaterial == null)
            {
                var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                m.SetColor("_BaseColor", new Color(0.12f, 0.12f, 0.14f));
                mr.sharedMaterial = m;
                ownMaterial = m;
            }
        }

        void OnDestroy()
        {
            if (mesh != null) Destroy(mesh);
            if (ownMaterial != null) Destroy(ownMaterial);
        }

        public void Rebuild(CenterlinePath path, float depth, float bendLength, float rollDeg,
                            Vector3[] bendPos, Quaternion[] bendRot)
        {
            int Rb = BendRings;
            if (bendPos == null || bendRot == null || bendPos.Length < Rb + 1 || bendRot.Length < Rb + 1) return;

            if (mesh == null)
            {
                mesh = new Mesh { name = "ScopeShaft" };
                mesh.MarkDynamic();
                GetComponent<MeshFilter>().sharedMesh = mesh;
            }

            int S = Mathf.Max(6, sides);
            int Rs = Mathf.Max(2, straightRings);
            int R = Rs + Rb;
            int ringVerts = (R + 1) * S;
            int capStart = ringVerts;           // S cap-ring vertices, then 1 centre vertex
            int total = ringVerts + S + 1;

            bool topologyChanged = verts == null || builtSides != S || builtStraight != Rs || builtBend != Rb;
            if (topologyChanged)
            {
                verts = new Vector3[total];
                tris = BuildTriangles(S, R, capStart);
                builtSides = S;
                builtStraight = Rs;
                builtBend = Rb;
                mesh.Clear();
            }

            float Lb = Mathf.Max(0.005f, bendLength);
            float Lv = Mathf.Max(visibleLength, Lb + 0.01f);
            float Ls = Lv - Lb;                 // straight part length
            float db = depth - Lb;              // path distance where the bending section starts
            float d0 = db - Ls;                 // path distance of the first drawn ring

            Quaternion rollQ = Quaternion.AngleAxis(rollDeg, Vector3.forward);

            Vector3 lastCentre = Vector3.zero;
            for (int i = 0; i <= R; i++)
            {
                Vector3 p;
                Quaternion q;
                if (i <= Rs)
                {
                    float d = d0 + Ls * i / Rs;
                    path.Sample(d, out p, out q);
                    q = q * rollQ;
                }
                else
                {
                    p = bendPos[i - Rs];
                    q = bendRot[i - Rs];
                }

                Vector3 right = q * Vector3.right;
                Vector3 up = q * Vector3.up;

                for (int j = 0; j < S; j++)
                {
                    float a = (float)j / S * Mathf.PI * 2f;
                    Vector3 w = p + (Mathf.Cos(a) * right + Mathf.Sin(a) * up) * radius;
                    Vector3 local = transform.InverseTransformPoint(w);
                    verts[i * S + j] = local;
                    if (i == R) verts[capStart + j] = local;
                }
                lastCentre = p;
            }
            verts[capStart + S] = transform.InverseTransformPoint(lastCentre);

            mesh.SetVertices(verts);
            if (topologyChanged) mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
        }

        static int[] BuildTriangles(int S, int R, int capStart)
        {
            var t = new List<int>();
            for (int i = 0; i < R; i++)
            {
                for (int j = 0; j < S; j++)
                {
                    int a = i * S + j;
                    int b = i * S + (j + 1) % S;
                    int c = (i + 1) * S + j;
                    int d = (i + 1) * S + (j + 1) % S;
                    // outward-facing winding (we look at the scope from outside)
                    t.Add(a); t.Add(b); t.Add(c);
                    t.Add(b); t.Add(d); t.Add(c);
                }
            }
            int centre = capStart + S;
            for (int j = 0; j < S; j++)
            {
                t.Add(centre);
                t.Add(capStart + j);
                t.Add(capStart + (j + 1) % S);
            }
            return t.ToArray();
        }
    }
}