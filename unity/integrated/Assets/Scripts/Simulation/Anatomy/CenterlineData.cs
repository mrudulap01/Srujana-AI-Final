using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SurgiTwin.Simulation.Anatomy
{
    /// <summary>One path from centerlines.json, already converted to Unity space (metres).</summary>
    public class PathData
    {
        public string id, type, radiusSource, provenance, targetStone;
        public bool patientSpecific;
        public Vector3[] points;
        public float[] radii;
    }

    public class SideData
    {
        public string kidneyId;
        public PathData ureter;
        public List<PathData> calyces = new List<PathData>();
    }

    /// <summary>Reader for Member 2's centerlines.json (contract 4, schema 1.0).</summary>
    public class CenterlineFile
    {
        public string schemaVersion, patientId, studyId;
        public bool isSynthetic;
        public Vector3 unityFlip = new Vector3(-1f, 1f, 1f);
        public List<string> limitations = new List<string>();
        public Dictionary<string, SideData> sides = new Dictionary<string, SideData>();

        public static CenterlineFile Parse(string json)
        {
            JObject doc = JObject.Parse(json);
            var f = new CenterlineFile();

            f.schemaVersion = (string)doc["schema_version"];
            if (f.schemaVersion != "1.0")
                throw new FormatException("Unsupported centerlines schema_version '" + f.schemaVersion + "' (expected 1.0).");

            f.patientId = (string)doc["patient_id"];
            f.studyId = (string)doc["study_id"];
            f.isSynthetic = doc["is_synthetic"] != null && (bool)doc["is_synthetic"];

            JToken cs = doc["coordinate_system"];
            JArray flip = cs != null ? cs["unity_from_glb"] as JArray : null;
            if (flip == null || flip.Count != 3)
                throw new FormatException("coordinate_system.unity_from_glb is missing in centerlines.json.");
            f.unityFlip = new Vector3((float)flip[0], (float)flip[1], (float)flip[2]);

            JArray lim = doc["limitations"] as JArray;
            if (lim != null)
                foreach (JToken l in lim) f.limitations.Add((string)l);

            JObject sides = doc["sides"] as JObject;
            if (sides == null) throw new FormatException("centerlines.json has no 'sides'.");

            foreach (KeyValuePair<string, JToken> kv in sides)
            {
                JToken s = kv.Value;
                var sd = new SideData();
                sd.kidneyId = (string)s["kidney_id"];
                sd.ureter = ParsePath(s["ureter"], f.unityFlip);

                JArray cal = s["calyces"] as JArray;
                if (cal != null)
                    foreach (JToken c in cal) sd.calyces.Add(ParsePath(c, f.unityFlip));

                f.sides[kv.Key] = sd;
            }
            return f;
        }

        static PathData ParsePath(JToken t, Vector3 flip)
        {
            if (t == null) throw new FormatException("A path is missing in centerlines.json.");

            JArray pts = t["points_m"] as JArray;
            JArray rad = t["radii_m"] as JArray;
            if (pts == null || rad == null || pts.Count < 2 || pts.Count != rad.Count)
                throw new FormatException("Path '" + (string)t["id"] + "': points_m and radii_m must have the same length (>= 2).");

            var p = new PathData();
            p.id = (string)t["id"];
            p.type = (string)t["type"];
            p.radiusSource = (string)t["radius_source"];
            p.targetStone = (string)t["target_stone"];
            p.patientSpecific = t["patient_specific"] != null && (bool)t["patient_specific"];

            p.points = new Vector3[pts.Count];
            p.radii = new float[pts.Count];
            for (int i = 0; i < pts.Count; i++)
            {
                JArray a = pts[i] as JArray;
                if (a == null || a.Count != 3) throw new FormatException("Bad point " + i + " in path '" + p.id + "'.");
                // Apply the axis flip from the file ONCE, here.
                p.points[i] = new Vector3(flip.x * (float)a[0], flip.y * (float)a[1], flip.z * (float)a[2]);
                p.radii[i] = (float)rad[i];
            }

            var seen = new List<string>();
            JArray segs = t["provenance_segments"] as JArray;
            if (segs != null)
                foreach (JToken sg in segs)
                {
                    string pv = (string)sg["provenance"];
                    if (pv != null && !seen.Contains(pv)) seen.Add(pv);
                }
            p.provenance = string.Join(", ", seen.ToArray());
            return p;
        }
    }
}