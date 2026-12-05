using UnityEngine;

namespace SurgiTwin.Integration
{
    /// <summary>
    /// Holds orientation, uniform scale, and position offset adjustments applied to loaded GLB models.
    /// This is the sole place where any coordinate or unit conversion may happen.
    /// Note: The final GLB export/coordinate convention must be confirmed with Member 2.
    /// </summary>
    public class ModelOrientationConfig : MonoBehaviour
    {
        [Tooltip("Euler rotation in degrees applied to the loaded model root. Final GLB convention must be confirmed with Member 2.")]
        [SerializeField] private Vector3 eulerRotation = Vector3.zero;

        [Tooltip("Uniform scale factor applied to the loaded model root (1 = 1 metre per unit). Final GLB convention must be confirmed with Member 2.")]
        [SerializeField] private float uniformScale = 1f;

        [Tooltip("Local position offset in metres applied to the loaded model root. Final GLB convention must be confirmed with Member 2.")]
        [SerializeField] private Vector3 positionOffset = Vector3.zero;

        /// <summary>
        /// Applies the configured local position offset, Euler rotation, and uniform scale to the target transform.
        /// Final GLB convention must be confirmed with Member 2.
        /// </summary>
        public void Apply(Transform target)
        {
            if (target == null)
            {
                return;
            }

            // Final GLB orientation and unit convention must be confirmed with Member 2.
            target.localPosition = positionOffset;
            target.localRotation = Quaternion.Euler(eulerRotation);
            target.localScale = Vector3.one * uniformScale;
        }
    }
}
