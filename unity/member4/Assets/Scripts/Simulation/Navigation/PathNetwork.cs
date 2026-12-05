using System.Collections.Generic;
using UnityEngine;

namespace SurgiTwin.Simulation.Navigation
{
    /// <summary>
    /// Holds the main path (ureter up to the pelvis centre) and one full path per calyx
    /// (= main path + the calyx). Every branch shares the same control points up to the junction.
    /// </summary>
    public class PathNetwork : MonoBehaviour
    {
        public CenterlinePath trunk;
        public List<CenterlinePath> branches = new List<CenterlinePath>();
        public List<string> branchNames = new List<string>();
        [Tooltip("Index of the junction (pelvis centre) control point in every path.")]
        public int junctionIndex;

        public float JunctionDepth(CenterlinePath p)
        {
            return p != null ? p.ControlPointDistance(junctionIndex) : 0f;
        }

        public string NameOf(int branchIndex)
        {
            if (branchIndex < 0) return "main";
            return branchIndex < branchNames.Count ? branchNames[branchIndex] : "branch " + branchIndex;
        }
    }
}
