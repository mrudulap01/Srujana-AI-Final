using System;
using System.Collections.Generic;
using SurgiTwin.CameraControl;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace SurgiTwin.Visualization
{
    /// <summary>
    /// Handles mouse-click selection, MaterialPropertyBlock highlighting, and camera framing
    /// for <see cref="SelectableStructure"/> objects in the scene.
    /// </summary>
    public class StructureSelector : MonoBehaviour
    {
        [Tooltip("Camera used for raycasting mouse clicks. Falls back to Camera.main if unassigned.")]
        [SerializeField] private Camera viewCamera;

        [Tooltip("Orbit camera controller used to focus on the selected structure's bounds.")]
        [SerializeField] private OrbitCameraController orbitCamera;

        [Tooltip("Tint color applied to the selected structure via MaterialPropertyBlock.")]
        [SerializeField] private Color highlightColor = new Color(0.3f, 0.8f, 1f, 1f);

        [Tooltip("Primary shader color property name used when highlighting renderers.")]
        [SerializeField] private string colorProperty = "_BaseColor";

        [Tooltip("Maximum total mouse movement in pixels between press and release to count as a click.")]
        [SerializeField] private float clickMaxMovePixels = 5f;

        private const string FallbackColorProperty = "baseColorFactor";

        private readonly List<Renderer> selectedRenderers = new List<Renderer>();
        private readonly List<Renderer> focusRenderers = new List<Renderer>();
        private readonly HashSet<Renderer> warnedRenderers = new HashSet<Renderer>();

        private MaterialPropertyBlock propertyBlock;
        private SelectableStructure selected;
        private bool isTrackingClick;
        private float totalMouseMove;

        /// <summary>
        /// Currently selected structure, or null if nothing is selected.
        /// </summary>
        public SelectableStructure Selected => selected;

        /// <summary>
        /// Invoked whenever the selected structure changes (passes null when cleared).
        /// </summary>
        public event Action<SelectableStructure> SelectionChanged;

        private void Awake()
        {
            propertyBlock = new MaterialPropertyBlock();
        }

        private void OnDisable()
        {
            isTrackingClick = false;
            totalMouseMove = 0f;
        }

        private void Update()
        {
            Mouse mouse = Mouse.current;
            if (mouse == null)
            {
                isTrackingClick = false;
                totalMouseMove = 0f;
                return;
            }

            if (mouse.leftButton.wasPressedThisFrame)
            {
                isTrackingClick = !IsPointerOverUI();
                totalMouseMove = 0f;
            }
            else if (isTrackingClick && (mouse.leftButton.isPressed || mouse.leftButton.wasReleasedThisFrame))
            {
                totalMouseMove += mouse.delta.ReadValue().magnitude;
            }

            if (mouse.leftButton.wasReleasedThisFrame)
            {
                if (isTrackingClick && totalMouseMove < clickMaxMovePixels)
                {
                    TrySelectAtPosition(mouse.position.ReadValue());
                }

                isTrackingClick = false;
                totalMouseMove = 0f;
            }
        }

        /// <summary>
        /// Clears the current selection and removes any highlight property blocks.
        /// </summary>
        public void ClearSelection()
        {
            if (selected == null)
            {
                return;
            }

            ClearHighlight();
            selected = null;
            Debug.Log("Selection cleared.", this);
            SelectionChanged?.Invoke(null);
        }

        /// <summary>
        /// Combines all active Renderer bounds under the selected structure and frames them
        /// with the assigned <see cref="OrbitCameraController"/>.
        /// </summary>
        public void FocusSelected()
        {
            if (selected == null)
            {
                Debug.LogWarning("StructureSelector: Cannot focus because no structure is selected.", this);
                return;
            }

            if (orbitCamera == null)
            {
                Debug.LogWarning("StructureSelector: Cannot focus because orbitCamera is not assigned.", this);
                return;
            }

            focusRenderers.Clear();
            selected.GetComponentsInChildren(false, focusRenderers);
            if (focusRenderers.Count == 0)
            {
                Debug.LogWarning($"StructureSelector: Selected structure '{selected.DisplayName}' has no active Renderers to focus on.", selected);
                return;
            }

            Bounds combinedBounds = focusRenderers[0].bounds;
            for (int i = 1; i < focusRenderers.Count; i++)
            {
                combinedBounds.Encapsulate(focusRenderers[i].bounds);
            }

            focusRenderers.Clear();
            orbitCamera.FocusOn(combinedBounds);
        }

        private void TrySelectAtPosition(Vector2 screenPosition)
        {
            Camera activeCamera = viewCamera != null ? viewCamera : Camera.main;
            if (activeCamera == null)
            {
                return;
            }

            Ray ray = activeCamera.ScreenPointToRay(screenPosition);
            if (Physics.Raycast(ray, out RaycastHit hit))
            {
                SelectableStructure hitStructure = hit.collider.GetComponentInParent<SelectableStructure>();
                if (hitStructure != null)
                {
                    Select(hitStructure);
                    return;
                }
            }

            ClearSelection();
        }

        private void Select(SelectableStructure structure)
        {
            if (structure == selected)
            {
                return;
            }

            ClearHighlight();
            selected = structure;
            ApplyHighlight(selected);

            Debug.Log($"Selected structure: {selected.DisplayName}", selected);
            SelectionChanged?.Invoke(selected);
        }

        private void ApplyHighlight(SelectableStructure structure)
        {
            if (structure == null)
            {
                return;
            }

            if (propertyBlock == null)
            {
                propertyBlock = new MaterialPropertyBlock();
            }

            int primaryPropertyId = !string.IsNullOrEmpty(colorProperty) ? Shader.PropertyToID(colorProperty) : 0;
            int fallbackPropertyId = Shader.PropertyToID(FallbackColorProperty);
            bool hasPrimaryName = !string.IsNullOrEmpty(colorProperty);

            selectedRenderers.Clear();
            structure.GetComponentsInChildren(false, selectedRenderers);

            for (int i = 0; i < selectedRenderers.Count; i++)
            {
                Renderer targetRenderer = selectedRenderers[i];
                if (targetRenderer == null)
                {
                    continue;
                }

                Material sharedMat = targetRenderer.sharedMaterial;
                if (sharedMat != null && hasPrimaryName && sharedMat.HasProperty(primaryPropertyId))
                {
                    propertyBlock.Clear();
                    propertyBlock.SetColor(primaryPropertyId, highlightColor);
                    targetRenderer.SetPropertyBlock(propertyBlock);
                }
                else if (sharedMat != null && sharedMat.HasProperty(fallbackPropertyId))
                {
                    propertyBlock.Clear();
                    propertyBlock.SetColor(fallbackPropertyId, highlightColor);
                    targetRenderer.SetPropertyBlock(propertyBlock);
                }
                else if (warnedRenderers.Add(targetRenderer))
                {
                    Debug.LogWarning(
                        $"StructureSelector: Renderer '{targetRenderer.name}' material lacks '{colorProperty}' and '{FallbackColorProperty}'; skipping highlight.",
                        targetRenderer);
                }
            }
        }

        private void ClearHighlight()
        {
            for (int i = 0; i < selectedRenderers.Count; i++)
            {
                Renderer targetRenderer = selectedRenderers[i];
                if (targetRenderer != null)
                {
                    targetRenderer.SetPropertyBlock(null);
                }
            }

            selectedRenderers.Clear();
        }

        private bool IsPointerOverUI()
        {
            return EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        }
    }
}
