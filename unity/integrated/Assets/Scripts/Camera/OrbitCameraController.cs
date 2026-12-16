using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace SurgiTwin.CameraControl
{
    /// <summary>
    /// Orbit, zoom, and pan camera controller for inspecting small anatomical models.
    /// Designed for metre-scale scenes (1 unit = 1 metre, Y up) using the New Input System.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class OrbitCameraController : MonoBehaviour
    {
        [Tooltip("Optional transform used only to initialize or update the orbit pivot position. Defaults to world origin if null.")]
        [SerializeField] private Transform target;

        [Tooltip("Orbit rotation speed in degrees per pixel of mouse drag.")]
        [SerializeField] private float rotateSpeed = 0.2f;

        [Tooltip("Zoom sensitivity as a fraction of the current distance per scroll step.")]
        [SerializeField] private float zoomSpeed = 0.22f;

        [Tooltip("Minimum allowed distance from the camera to the pivot in metres.")]
        [SerializeField] private float minDistance = 0.012f;

        [Tooltip("Maximum allowed distance from the camera to the pivot in metres.")]
        [SerializeField] private float maxDistance = 1.5f;

        [Tooltip("Pan speed multiplier scaled proportionally to the current camera distance.")]
        [SerializeField] private float panSpeed = 1f;

        [Tooltip("Minimum camera pitch angle in degrees.")]
        [SerializeField] private float minPitch = -89f;

        [Tooltip("Maximum camera pitch angle in degrees.")]
        [SerializeField] private float maxPitch = 89f;

        private Camera cachedCamera;

        private Vector3 pivot;
        private float yaw;
        private float pitch;
        private float distance;

        private Vector3 homePivot;
        private float homeYaw;
        private float homePitch;
        private float homeDistance;

        private bool isOrbiting;
        private bool isPanning;

        private void Awake()
        {
            cachedCamera = GetComponent<Camera>();

            pivot = target != null ? target.position : Vector3.zero;

            Vector3 offset = transform.position - pivot;
            float rawDistance = offset.magnitude;

            if (rawDistance > 1e-5f)
            {
                yaw = Mathf.Atan2(offset.x, offset.z) * Mathf.Rad2Deg;
                // Negate asin because Unity's +X Euler rotation pitches (0, 0, +distance) toward -Y.
                pitch = -Mathf.Asin(Mathf.Clamp(offset.y / rawDistance, -1f, 1f)) * Mathf.Rad2Deg;
                pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
                distance = Mathf.Clamp(rawDistance, minDistance, maxDistance);
            }
            else
            {
                yaw = 0f;
                pitch = 0f;
                distance = Mathf.Clamp(0.5f, minDistance, maxDistance);
            }

            homePivot = pivot;
            homeYaw = yaw;
            homePitch = pitch;
            homeDistance = distance;

            ApplyTransform();
        }

        private void OnDisable()
        {
            isOrbiting = false;
            isPanning = false;
        }

        private void LateUpdate()
        {
            Mouse mouse = Mouse.current;
            if (mouse != null)
            {
                HandleMouseInput(mouse);
            }
            else
            {
                isOrbiting = false;
                isPanning = false;
            }

            ApplyTransform();
        }

        /// <summary>
        /// Restores the camera to the initial pivot, orientation, and distance captured on Awake.
        /// </summary>
        public void ResetView()
        {
            pivot = homePivot;
            yaw = homeYaw;
            pitch = homePitch;
            distance = homeDistance;
            ApplyTransform();
        }

        /// <summary>
        /// Sets the orbit pivot to the given transform's position (or world origin if null).
        /// </summary>
        public void SetTarget(Transform newTarget)
        {
            target = newTarget;
            pivot = newTarget != null ? newTarget.position : Vector3.zero;
            ApplyTransform();
        }

        /// <summary>
        /// Centers the pivot on the bounds center and adjusts distance to frame the bounds.
        /// </summary>
        public void FocusOn(Bounds bounds)
        {
            pivot = bounds.center;
            distance = Mathf.Clamp(bounds.extents.magnitude * 2.0f, minDistance, maxDistance);
            ApplyTransform();
        }

        /// <summary>
        /// Frames the given bounds AND stores it as the new ResetView home pose.
        /// </summary>
        public void FrameAsHome(Bounds bounds)
        {
            pivot = bounds.center;
            distance = Mathf.Clamp(bounds.extents.magnitude * 2.0f, minDistance, maxDistance);
            homePivot = pivot;
            homeDistance = distance;
            ApplyTransform();
        }

        /// <summary>
        /// Programmatic zoom helper (+steps zooms in, -steps zooms out), callable from UI buttons.
        /// </summary>
        public void ZoomBy(float steps)
        {
            float stepFactor = Mathf.Clamp(1f - zoomSpeed, 0.05f, 0.99f);
            distance = Mathf.Clamp(distance * Mathf.Pow(stepFactor, steps), minDistance, maxDistance);
            ApplyTransform();
        }

        private void HandleMouseInput(Mouse mouse)
        {
            Vector2 delta = mouse.delta.ReadValue();

            // Capture UI hit state only when the button is pressed so active drags continue over UI.
            if (mouse.leftButton.wasPressedThisFrame)
            {
                isOrbiting = !IsPointerOverUI();
            }

            if (isOrbiting && mouse.leftButton.isPressed)
            {
                yaw += delta.x * rotateSpeed;
                pitch = Mathf.Clamp(pitch + delta.y * rotateSpeed, minPitch, maxPitch);
            }
            else if (!mouse.leftButton.isPressed)
            {
                isOrbiting = false;
            }

            if (mouse.rightButton.wasPressedThisFrame)
            {
                isPanning = !IsPointerOverUI();
            }

            if (isPanning && mouse.rightButton.isPressed)
            {
                float worldPerPixel = GetWorldUnitsPerPixel();
                Vector3 panOffset = (transform.right * delta.x + transform.up * delta.y) * (worldPerPixel * panSpeed);
                pivot -= panOffset;
            }
            else if (!mouse.rightButton.isPressed)
            {
                isPanning = false;
            }

            float scrollY = mouse.scroll.ReadValue().y;
            if (!Mathf.Approximately(scrollY, 0f) && !IsPointerOverUI())
            {
                // Raw Win32 drivers emit +/-120 per detent whereas normalized Input System devices/trackpads emit ~+/-1..3.
                float scrollSteps = Mathf.Abs(scrollY) > 20f ? scrollY / 120f : scrollY;
                ZoomBy(scrollSteps);
            }
        }

        private float GetWorldUnitsPerPixel()
        {
            if (Screen.height <= 0)
            {
                return 0f;
            }

            if (cachedCamera != null && !cachedCamera.orthographic)
            {
                float verticalSpan = 2f * distance * Mathf.Tan(cachedCamera.fieldOfView * 0.5f * Mathf.Deg2Rad);
                return verticalSpan / Screen.height;
            }

            return distance / Screen.height;
        }

        private bool IsPointerOverUI()
        {
            if (SurgiTwin.Surgical.EndoscopeCameraRig.IsPointerBusyOnWindow) return true;
            if (SurgiTwin.Surgical.SimulationControlPanel.IsPointerBusyOnPanel) return true;
            return EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        }

        private void ApplyTransform()
        {
            Quaternion orbitRotation = Quaternion.Euler(pitch, yaw, 0f);
            transform.position = pivot + orbitRotation * new Vector3(0f, 0f, distance);
            transform.LookAt(pivot, Vector3.up);
        }
    }
}
