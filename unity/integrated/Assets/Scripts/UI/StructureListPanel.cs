using System.Collections.Generic;
using SurgiTwin.Visualization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SurgiTwin.UI
{
    /// <summary>
    /// Dynamically builds a vertical list of visibility toggles for all structures tracked
    /// by <see cref="StructureRegistry"/> without requiring prefabs or sprites.
    /// </summary>
    public class StructureListPanel : MonoBehaviour
    {
        private const float RowHeight = 30f;
        private const float BackgroundSize = 20f;
        private const float CheckmarkSize = 12f;
        private const float RowFontSize = 13f;

        [Tooltip("Registry providing the loaded anatomical structures and visibility API.")]
        [SerializeField] private StructureRegistry registry;

        [Tooltip("Selector cleared if the currently selected structure is hidden.")]
        [SerializeField] private StructureSelector selector;

        [Tooltip("Parent RectTransform (with VerticalLayoutGroup) under which structure rows are created.")]
        [SerializeField] private RectTransform contentRoot;

        private readonly List<GameObject> spawnedRows = new List<GameObject>();
        private readonly Dictionary<SelectableStructure, Toggle> rowToggles = new Dictionary<SelectableStructure, Toggle>();
        private bool isLightTheme;
        private bool subscribed;

        public StructureRegistry Registry => registry;
        public StructureSelector Selector => selector;

        private void Awake()
        {
            ResolveDependencies();
        }

        private void OnEnable()
        {
            ResolveDependencies();
            SubscribeRegistry();
            RebuildRows();
        }

        private void OnDisable()
        {
            UnsubscribeRegistry();
        }

        private void ResolveDependencies()
        {
            if (registry == null)
            {
                registry = FindFirstObjectByType<StructureRegistry>(FindObjectsInactive.Include);
            }
            if (selector == null)
            {
                selector = FindFirstObjectByType<StructureSelector>(FindObjectsInactive.Include);
            }
        }

        private void SubscribeRegistry()
        {
            if (subscribed || registry == null) return;
            registry.StructuresChanged += RebuildRows;
            registry.VisibilityChanged += HandleVisibilityChanged;
            subscribed = true;
        }

        private void UnsubscribeRegistry()
        {
            if (!subscribed || registry == null) return;
            registry.StructuresChanged -= RebuildRows;
            registry.VisibilityChanged -= HandleVisibilityChanged;
            subscribed = false;
        }

        public void Configure(
            StructureRegistry targetRegistry,
            StructureSelector targetSelector,
            RectTransform targetRoot,
            bool lightTheme = false)
        {
            if (targetRegistry != null && targetRegistry != registry)
            {
                UnsubscribeRegistry();
                registry = targetRegistry;
            }
            if (targetSelector != null) selector = targetSelector;
            if (targetRoot != null) contentRoot = targetRoot;
            isLightTheme = lightTheme;
            ResolveDependencies();
            if (isActiveAndEnabled) SubscribeRegistry();
            RebuildRows();
        }

        public void BindContentRoot(RectTransform targetRoot)
        {
            contentRoot = targetRoot;
            ResolveDependencies();
            if (isActiveAndEnabled) SubscribeRegistry();
            RebuildRows();
        }

        public void RebuildRowsPublic()
        {
            ResolveDependencies();
            if (isActiveAndEnabled) SubscribeRegistry();
            RebuildRows();
        }

        public void SetLightTheme(bool light)
        {
            if (isLightTheme == light) return;
            isLightTheme = light;
            RebuildRows();
        }

        public void ShowAllStructures()
        {
            if (registry != null)
            {
                registry.ShowAll();
            }
        }

        private void RebuildRows()
        {
            ClearRows();

            if (registry == null || contentRoot == null)
            {
                return;
            }

            IReadOnlyList<SelectableStructure> structures = registry.Structures;
            for (int i = 0; i < structures.Count; i++)
            {
                SelectableStructure structure = structures[i];
                if (structure == null)
                {
                    continue;
                }

                CreateRow(structure);
            }
        }

        private void ClearRows()
        {
            for (int i = 0; i < spawnedRows.Count; i++)
            {
                GameObject row = spawnedRows[i];
                if (row != null)
                {
                    row.transform.SetParent(null);
                    Destroy(row);
                }
            }

            spawnedRows.Clear();
            rowToggles.Clear();
        }

        private void CreateRow(SelectableStructure structure)
        {
            GameObject rowGo = new GameObject($"Row_{structure.DisplayName}", typeof(RectTransform), typeof(LayoutElement));
            rowGo.transform.SetParent(contentRoot, false);

            RectTransform rowRect = rowGo.GetComponent<RectTransform>();
            rowRect.anchorMin = new Vector2(0f, 1f);
            rowRect.anchorMax = new Vector2(1f, 1f);
            rowRect.pivot = new Vector2(0.5f, 1f);
            rowRect.sizeDelta = new Vector2(0f, RowHeight);

            LayoutElement rowLayout = rowGo.GetComponent<LayoutElement>();
            rowLayout.minHeight = RowHeight;
            rowLayout.preferredHeight = RowHeight;

            // Grey 20x20 background square (no sprite needed).
            GameObject backgroundGo = new GameObject("Background", typeof(RectTransform), typeof(Image));
            backgroundGo.transform.SetParent(rowRect, false);

            RectTransform backgroundRect = backgroundGo.GetComponent<RectTransform>();
            backgroundRect.anchorMin = new Vector2(0f, 0.5f);
            backgroundRect.anchorMax = new Vector2(0f, 0.5f);
            backgroundRect.pivot = new Vector2(0f, 0.5f);
            backgroundRect.anchoredPosition = new Vector2(4f, 0f);
            backgroundRect.sizeDelta = new Vector2(BackgroundSize, BackgroundSize);

            Image backgroundImage = backgroundGo.GetComponent<Image>();
            backgroundImage.sprite = null;
            backgroundImage.color = isLightTheme
                ? new Color(0.78f, 0.83f, 0.90f, 1f)
                : new Color(0.118f, 0.176f, 0.353f, 1f);

            // Cyan/blue checkmark square centered inside background (no sprite needed).
            GameObject checkmarkGo = new GameObject("Checkmark", typeof(RectTransform), typeof(Image));
            checkmarkGo.transform.SetParent(backgroundRect, false);

            RectTransform checkmarkRect = checkmarkGo.GetComponent<RectTransform>();
            checkmarkRect.anchorMin = new Vector2(0.5f, 0.5f);
            checkmarkRect.anchorMax = new Vector2(0.5f, 0.5f);
            checkmarkRect.pivot = new Vector2(0.5f, 0.5f);
            checkmarkRect.anchoredPosition = Vector2.zero;
            checkmarkRect.sizeDelta = new Vector2(CheckmarkSize, CheckmarkSize);

            Image checkmarkImage = checkmarkGo.GetComponent<Image>();
            checkmarkImage.sprite = null;
            checkmarkImage.color = isLightTheme
                ? new Color(0.10f, 0.42f, 0.86f, 1f)
                : new Color(0.133f, 0.827f, 0.933f, 1f);
            checkmarkImage.raycastTarget = false;

            // TMP_Text label "<DisplayName> (<StructureType>)".
            GameObject labelGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            labelGo.transform.SetParent(rowRect, false);

            RectTransform labelRect = labelGo.GetComponent<RectTransform>();
            labelRect.anchorMin = new Vector2(0f, 0f);
            labelRect.anchorMax = new Vector2(1f, 1f);
            labelRect.offsetMin = new Vector2(BackgroundSize + 10f, 0f);
            labelRect.offsetMax = new Vector2(-4f, 0f);

            TMP_Text label = labelGo.GetComponent<TextMeshProUGUI>();
            string typeLabel = string.IsNullOrEmpty(structure.StructureType) ? "unknown" : structure.StructureType;
            label.text = $"{structure.DisplayName} ({typeLabel})";
            label.fontSize = RowFontSize;
            label.enableAutoSizing = false;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.color = isLightTheme ? new Color(0.08f, 0.12f, 0.22f, 1f) : Color.white;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;

            Toggle toggle = rowGo.AddComponent<Toggle>();
            Navigation nav = toggle.navigation;
            nav.mode = Navigation.Mode.None;
            toggle.navigation = nav;
            toggle.targetGraphic = backgroundImage;
            toggle.graphic = checkmarkImage;
            toggle.SetIsOnWithoutNotify(registry.IsVisible(structure));

            SelectableStructure capturedStructure = structure;
            toggle.onValueChanged.AddListener(isOn => HandleToggleChanged(capturedStructure, isOn));

            spawnedRows.Add(rowGo);
            rowToggles[structure] = toggle;
        }

        private void HandleToggleChanged(SelectableStructure structure, bool isOn)
        {
            if (registry == null || structure == null)
            {
                return;
            }

            registry.SetVisible(structure, isOn);

            if (!isOn && selector != null && selector.Selected == structure)
            {
                selector.ClearSelection();
            }
        }

        private void HandleVisibilityChanged(SelectableStructure structure, bool isVisible)
        {
            if (structure == null)
            {
                return;
            }

            if (rowToggles.TryGetValue(structure, out Toggle toggle) && toggle != null)
            {
                toggle.SetIsOnWithoutNotify(isVisible);
            }
        }
    }
}
