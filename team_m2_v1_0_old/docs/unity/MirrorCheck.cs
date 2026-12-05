// UNTESTED: written without access to Unity. Review before use.
// Attach to the parent GameObject that holds the instantiated patient_model GLBs (identity transform).
// Logs each renderer's world-space bounds centre (Unity metres) so you can compare with README_TEST.txt.
using UnityEngine;

public class MirrorCheck : MonoBehaviour
{
    [ContextMenu("Log structure positions")]
    public void Log()
    {
        foreach (var r in GetComponentsInChildren<Renderer>())
        {
            var c = r.bounds.center;
            Debug.Log($"{r.gameObject.name}: centre = ({c.x:F4}, {c.y:F4}, {c.z:F4}) m, size = {r.bounds.size.x:F4} x {r.bounds.size.y:F4} x {r.bounds.size.z:F4} m");
        }
    }
}
