using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SurgiTwin.Core;
using SurgiTwin.Integration;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SurgiTwin.Patient
{
    /// <summary>
    /// Controls the PatientSelection scene: loads patients/studies via <see cref="ApiPatientDataSource"/>
    /// (with automatic fallback to <see cref="MockPatientDataSource"/>), displays model metadata flags,
    /// downloads the selected package, populates <see cref="SessionContext"/>, and opens SurgicalEnvironment.
    /// </summary>
    public class PatientSelectionController : MonoBehaviour
    {
        [Header("Dependencies")]
        [SerializeField] private BackendClient backendClient;
        [SerializeField] private SceneLoader sceneLoader;

        [Header("UI References")]
        [SerializeField] private RectTransform studyListContent;
        [SerializeField] private TMP_Text statusChipText;
        [SerializeField] private TMP_Text detailText;
        [SerializeField] private TMP_Text progressText;
        [SerializeField] private Button refreshButton;
        [SerializeField] private Button backButton;
        [SerializeField] private Button loadAndOpenButton;

        private readonly List<GameObject> spawnedRows = new List<GameObject>();
        private readonly List<Image> rowBackgrounds = new List<Image>();

        private IPatientDataSource dataSource;
        private PatientRecord selectedPatient;
        private StudyRecord selectedStudy;
        private int selectedRowIndex = -1;
        private bool isBusy;

        private void Awake()
        {
            if (backendClient == null)
            {
                backendClient = FindFirstObjectByType<BackendClient>();
            }

            if (sceneLoader == null)
            {
                sceneLoader = FindFirstObjectByType<SceneLoader>();
            }

            dataSource = new ApiPatientDataSource(backendClient);

            if (refreshButton != null)
            {
                refreshButton.onClick.AddListener(OnRefreshClicked);
            }

            if (backButton != null)
            {
                backButton.onClick.AddListener(OnBackClicked);
            }

            if (loadAndOpenButton != null)
            {
                loadAndOpenButton.onClick.AddListener(OnLoadAndOpenClicked);
                loadAndOpenButton.interactable = false;
            }
        }

        private async void Start()
        {
            await RefreshPatientsAsync();
        }

        private void OnDestroy()
        {
            if (refreshButton != null)
            {
                refreshButton.onClick.RemoveListener(OnRefreshClicked);
            }

            if (backButton != null)
            {
                backButton.onClick.RemoveListener(OnBackClicked);
            }

            if (loadAndOpenButton != null)
            {
                loadAndOpenButton.onClick.RemoveListener(OnLoadAndOpenClicked);
            }
        }

        public void OnRefreshClicked()
        {
            if (!isBusy)
            {
                _ = RefreshPatientsAsync();
            }
        }

        public void OnBackClicked()
        {
            if (sceneLoader != null)
            {
                sceneLoader.LoadMainMenu();
            }
        }

        public void OnLoadAndOpenClicked()
        {
            if (!isBusy && selectedStudy != null)
            {
                _ = LoadSelectedModelAndOpenAsync();
            }
        }

        public async Task RefreshPatientsAsync()
        {
            SetBusy(true, "Loading patients...");
            ClearSelection();
            ClearStudyRows();

            IReadOnlyList<PatientRecord> patients;
            try
            {
                patients = await dataSource.GetPatientsAsync();
            }
            catch (Exception ex)
            {
                Debug.LogError($"PatientSelectionController: Unexpected error loading patients: {ex.Message}");
                patients = Array.Empty<PatientRecord>();
            }

            bool isOnline = backendClient != null && backendClient.IsOnline;
            UpdateStatusChip(isOnline);

            int rowCount = 0;
            foreach (PatientRecord patient in patients)
            {
                if (patient == null)
                {
                    continue;
                }

                if (patient.studies == null || patient.studies.Length == 0)
                {
                    CreateStudyRow(patient, null, rowCount++);
                }
                else
                {
                    foreach (StudyRecord study in patient.studies)
                    {
                        CreateStudyRow(patient, study, rowCount++);
                    }
                }
            }

            if (rowCount == 0)
            {
                SetDetailText("No patients or studies available.");
                SetProgressText(isOnline ? "No studies found on backend." : "Offline mock data empty.");
            }
            else
            {
                SetDetailText("Select a study from the list to inspect its 3D model flags and structures.");
                SetProgressText($"Loaded {rowCount} study entry(s).");
            }

            SetBusy(false);
        }

        private async void SelectRow(int rowIdx, PatientRecord patient, StudyRecord study)
        {
            if (isBusy)
            {
                return;
            }

            selectedRowIndex = rowIdx;
            selectedPatient = patient;
            selectedStudy = study;
            HighlightSelectedRow();

            if (loadAndOpenButton != null)
            {
                loadAndOpenButton.interactable = study != null;
            }

            if (study == null)
            {
                SetDetailText($"Patient: {patient?.patient_id ?? "-"}\nNo studies registered for this patient.");
                return;
            }

            SetDetailText($"Patient: {patient.patient_id}\nStudy: {study.study_id}\nLoading model metadata...");
            await LoadStudyMetadataPreviewAsync(study);
        }

        private async Task LoadStudyMetadataPreviewAsync(StudyRecord study)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"<b>Patient:</b> {selectedPatient?.patient_id ?? study.patient_id}");
            sb.AppendLine($"<b>Study:</b> {study.study_id}");
            sb.AppendLine($"<b>Scan Date:</b> {(string.IsNullOrEmpty(study.scan_date) ? "N/A" : study.scan_date)}");
            sb.AppendLine($"<b>Study Status:</b> {(string.IsNullOrEmpty(study.status) ? "N/A" : study.status)}");
            sb.AppendLine($"<b>Model Status:</b> {(string.IsNullOrEmpty(study.model_status) ? "N/A" : study.model_status)}");

            if (!string.IsNullOrWhiteSpace(study.status_message))
            {
                sb.AppendLine($"<b>Message:</b> {study.status_message}");
            }

            sb.AppendLine();

            if (backendClient != null && backendClient.IsOnline)
            {
                BackendResult<ModelApiDto> modelRes = await backendClient.GetModelByStudyAsync(study.study_id);
                UpdateStatusChip(backendClient.IsOnline);
                if (modelRes.Success && modelRes.Data != null)
                {
                    AppendMetadataSummary(sb, modelRes.Data.is_synthetic, modelRes.Data.metadata);
                    SetDetailText(sb.ToString());
                    return;
                }

                if (backendClient.IsOnline)
                {
                    sb.AppendLine($"<b>Model Unavailable:</b> {modelRes.Error}");
                    SetDetailText(sb.ToString());
                    return;
                }
            }

            // Offline fallback: inspect mock metadata.json if present under StreamingAssets
            if (!string.IsNullOrWhiteSpace(study.model_folder))
            {
                string metaPath = Path.Combine(Application.streamingAssetsPath, study.model_folder, "metadata.json");
                if (File.Exists(metaPath))
                {
                    try
                    {
                        JObject meta = JObject.Parse(await File.ReadAllTextAsync(metaPath));
                        bool isSynth = meta.Value<bool?>("is_synthetic") ?? false;
                        AppendMetadataSummary(sb, isSynth, meta);
                        SetDetailText(sb.ToString());
                        return;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"PatientSelectionController: Could not read local mock metadata: {ex.Message}");
                    }
                }
            }

            sb.AppendLine("<b>Model Details:</b> Not available in offline preview.");
            SetDetailText(sb.ToString());
        }

        private static void AppendMetadataSummary(StringBuilder sb, bool isSynthetic, JObject metadata)
        {
            sb.AppendLine($"<b>is_synthetic:</b> {isSynthetic}");
            if (metadata == null)
            {
                sb.AppendLine("<i>No metadata object returned.</i>");
                return;
            }

            string warning = metadata.Value<string>("data_warning");
            if (!string.IsNullOrWhiteSpace(warning))
            {
                sb.AppendLine($"<b>Warning:</b> {warning}");
            }

            JToken structures = metadata["structures"];
            if (structures is JArray arr && arr.Count > 0)
            {
                sb.AppendLine($"<b>Structures ({arr.Count}):</b>");
                foreach (JToken item in arr)
                {
                    string id = item.Value<string>("id") ?? "unknown";
                    string type = item.Value<string>("type") ?? "-";
                    string side = item.Value<string>("side") ?? "-";
                    string prov = item.Value<string>("provenance") ?? "-";
                    sb.AppendLine($"  • {id} [{type}, side={side}] — provenance: {prov}");
                }
            }
            else
            {
                sb.AppendLine("<b>Structures:</b> none listed");
            }
        }

        private async Task LoadSelectedModelAndOpenAsync()
        {
            if (selectedStudy == null)
            {
                return;
            }

            SetBusy(true, $"Resolving & downloading model for {selectedStudy.study_id}...");

            ModelFolderResult result;
            try
            {
                result = await dataSource.ResolveModelFolderAsync(selectedStudy);
            }
            catch (Exception ex)
            {
                Debug.LogError($"PatientSelectionController: Model resolve failed: {ex.Message}");
                result = new ModelFolderResult
                {
                    Success = false,
                    Folder = string.Empty,
                    Error = "Failed to download or locate the model package."
                };
            }

            UpdateStatusChip(backendClient != null && backendClient.IsOnline);

            if (!result.Success || string.IsNullOrWhiteSpace(result.Folder))
            {
                string errMsg = string.IsNullOrWhiteSpace(result.Error)
                    ? "Model download failed or model is unavailable."
                    : result.Error;
                SetProgressText($"Error: {errMsg}");
                SetBusy(false);
                return;
            }

            SessionContext.SelectedPatient = selectedPatient;
            SessionContext.SelectedStudy = selectedStudy;
            SessionContext.ModelFolder = result.Folder;

            SetProgressText("Model ready. Opening surgical view...");
            SetBusy(false);

            if (sceneLoader != null)
            {
                sceneLoader.LoadSurgicalEnvironment();
            }
            else
            {
                SetProgressText("Error: SceneLoader reference is missing.");
            }
        }

        private void CreateStudyRow(PatientRecord patient, StudyRecord study, int index)
        {
            if (studyListContent == null)
            {
                return;
            }

            var rowGo = new GameObject($"StudyRow_{index}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            rowGo.transform.SetParent(studyListContent, false);

            var le = rowGo.GetComponent<LayoutElement>();
            le.minHeight = 84f;
            le.preferredHeight = 84f;

            var bg = rowGo.GetComponent<Image>();
            bg.color = new Color(0.118f, 0.176f, 0.353f, 0.95f);

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            labelGo.transform.SetParent(rowGo.transform, false);
            var labelRt = labelGo.GetComponent<RectTransform>();
            labelRt.anchorMin = Vector2.zero;
            labelRt.anchorMax = Vector2.one;
            labelRt.offsetMin = new Vector2(14f, 6f);
            labelRt.offsetMax = new Vector2(-14f, -6f);

            var tmp = labelGo.GetComponent<TextMeshProUGUI>();
            tmp.fontSize = 22f;
            tmp.enableAutoSizing = false;
            tmp.color = Color.white;
            tmp.alignment = TextAlignmentOptions.MidlineLeft;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.overflowMode = TextOverflowModes.Ellipsis;

            if (study == null)
            {
                tmp.text = $"{patient.patient_id} | (no studies)";
            }
            else
            {
                string date = string.IsNullOrEmpty(study.scan_date) ? "-" : study.scan_date;
                string status = string.IsNullOrEmpty(study.status) ? "-" : study.status;
                string mstat = string.IsNullOrEmpty(study.model_status) ? "-" : study.model_status;
                tmp.text = $"<b>{patient.patient_id}</b>  |  {study.study_id}\nDate: {date}  |  Status: {status}  |  Model: {mstat}";
            }

            Button btn = rowGo.GetComponent<Button>();
            btn.targetGraphic = bg;
            int capturedIndex = index;
            PatientRecord capturedPatient = patient;
            StudyRecord capturedStudy = study;
            btn.onClick.AddListener(() => SelectRow(capturedIndex, capturedPatient, capturedStudy));

            spawnedRows.Add(rowGo);
            rowBackgrounds.Add(bg);
        }

        private void ClearStudyRows()
        {
            for (int i = 0; i < spawnedRows.Count; i++)
            {
                if (spawnedRows[i] != null)
                {
                    Destroy(spawnedRows[i]);
                }
            }

            spawnedRows.Clear();
            rowBackgrounds.Clear();
        }

        private void ClearSelection()
        {
            selectedRowIndex = -1;
            selectedPatient = null;
            selectedStudy = null;
            if (loadAndOpenButton != null)
            {
                loadAndOpenButton.interactable = false;
            }
        }

        private void HighlightSelectedRow()
        {
            for (int i = 0; i < rowBackgrounds.Count; i++)
            {
                if (rowBackgrounds[i] != null)
                {
                    rowBackgrounds[i].color = i == selectedRowIndex
                        ? new Color(0.122f, 0.435f, 0.922f, 1f)
                        : new Color(0.118f, 0.176f, 0.353f, 0.95f);
                }
            }
        }

        private void UpdateStatusChip(bool isOnline)
        {
            if (statusChipText == null)
            {
                return;
            }

            statusChipText.text = isOnline ? "BACKEND: ONLINE" : "BACKEND: OFFLINE (mock data)";
            statusChipText.color = isOnline
                ? new Color(0.133f, 0.827f, 0.933f, 1f)
                : new Color(1.0f, 0.78f, 0.35f, 1f);
        }

        private void SetBusy(bool busy, string message = null)
        {
            isBusy = busy;
            if (refreshButton != null)
            {
                refreshButton.interactable = !busy;
            }

            if (loadAndOpenButton != null)
            {
                loadAndOpenButton.interactable = !busy && selectedStudy != null;
            }

            if (message != null)
            {
                SetProgressText(message);
            }
        }

        private void SetDetailText(string text)
        {
            if (detailText != null)
            {
                detailText.text = text;
                ScrollRect parentScroll = detailText.GetComponentInParent<ScrollRect>();
                if (parentScroll != null)
                {
                    Canvas.ForceUpdateCanvases();
                    parentScroll.verticalNormalizedPosition = 1f;
                }
            }
        }

        private void SetProgressText(string text)
        {
            if (progressText != null)
            {
                progressText.text = text;
            }
        }
    }
}
