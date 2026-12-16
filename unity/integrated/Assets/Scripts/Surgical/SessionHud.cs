using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SurgiTwin.Core;
using SurgiTwin.Integration;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace SurgiTwin.Surgical
{
    /// <summary>
    /// Top-right surgical session HUD: displays patient/study/session/event/online status,
    /// persistent research disclaimer, session end + PDF report generation, and back navigation.
    /// </summary>
    public class SessionHud : MonoBehaviour
    {
        public const string ResearchDisclaimerText = "RESEARCH PROTOTYPE - NOT FOR CLINICAL USE - illustrative rendering";

        [Header("Dependencies")]
        [SerializeField] private BackendClient backendClient;
        [SerializeField] private SimulationSessionRecorder recorder;
        [SerializeField] private SceneLoader sceneLoader;

        [Header("UI References")]
        [SerializeField] private TMP_Text statusChipText;
        [SerializeField] private TMP_Text disclaimerText;
        [SerializeField] private TMP_Text reportOutputText;
        [SerializeField] private Button endAndReportButton;
        [SerializeField] private Button backToPatientsButton;

        private bool isGeneratingReport;

        private void Awake()
        {
            if (backendClient == null)
            {
                backendClient = FindFirstObjectByType<BackendClient>();
            }

            if (recorder == null)
            {
                recorder = FindFirstObjectByType<SimulationSessionRecorder>();
            }

            if (sceneLoader == null)
            {
                sceneLoader = FindFirstObjectByType<SceneLoader>();
            }

            if (endAndReportButton != null)
            {
                endAndReportButton.onClick.AddListener(OnEndSessionAndReportClicked);
            }

            if (backToPatientsButton != null)
            {
                backToPatientsButton.onClick.AddListener(OnBackToPatientsClicked);
            }

            if (disclaimerText != null)
            {
                disclaimerText.text = ResearchDisclaimerText;
            }
        }

        public void BindUiTargets(TMP_Text statusChip, TMP_Text disclaimer, TMP_Text reportOut, Button endBtn, Button backBtn)
        {
            if (endAndReportButton != null) endAndReportButton.onClick.RemoveListener(OnEndSessionAndReportClicked);
            if (backToPatientsButton != null) backToPatientsButton.onClick.RemoveListener(OnBackToPatientsClicked);

            statusChipText = statusChip;
            if (disclaimer != null)
            {
                disclaimerText = disclaimer;
                disclaimerText.text = ResearchDisclaimerText;
            }
            reportOutputText = reportOut;
            endAndReportButton = endBtn;
            backToPatientsButton = backBtn;

            if (endAndReportButton != null) endAndReportButton.onClick.AddListener(OnEndSessionAndReportClicked);
            if (backToPatientsButton != null) backToPatientsButton.onClick.AddListener(OnBackToPatientsClicked);
            RefreshStatusChip();
        }

        private void OnEnable()
        {
            if (recorder != null)
            {
                recorder.OnSessionStateChanged += RefreshStatusChip;
            }

            RefreshStatusChip();
        }

        private void OnDisable()
        {
            if (recorder != null)
            {
                recorder.OnSessionStateChanged -= RefreshStatusChip;
            }
        }

        private void OnDestroy()
        {
            if (endAndReportButton != null)
            {
                endAndReportButton.onClick.RemoveListener(OnEndSessionAndReportClicked);
            }

            if (backToPatientsButton != null)
            {
                backToPatientsButton.onClick.RemoveListener(OnBackToPatientsClicked);
            }
        }

        public void OnEndSessionAndReportClicked()
        {
            if (!isGeneratingReport)
            {
                _ = EndSessionAndGenerateReportAsync();
            }
        }

        public void OnBackToPatientsClicked()
        {
            if (sceneLoader != null)
            {
                sceneLoader.LoadPatientSelection();
            }
            else if (Application.CanStreamedLevelBeLoaded(SceneLoader.PatientSelectionScene))
            {
                SceneManager.LoadScene(SceneLoader.PatientSelectionScene);
            }
        }

        public void RefreshStatusChip()
        {
            if (disclaimerText != null && disclaimerText.text != ResearchDisclaimerText)
            {
                disclaimerText.text = ResearchDisclaimerText;
            }

            if (statusChipText == null)
            {
                return;
            }

            string pid = SessionContext.SelectedPatient != null ? SessionContext.SelectedPatient.patient_id : "-";
            string sid = SessionContext.SelectedStudy != null ? SessionContext.SelectedStudy.study_id : "-";
            string sessId = recorder != null && !string.IsNullOrEmpty(recorder.ActiveSessionId) ? recorder.ActiveSessionId : "pending";
            int evCount = recorder != null ? recorder.RecordedEventCount : 0;
            bool offline = recorder == null || recorder.IsOfflineMode || backendClient == null || !backendClient.IsOnline;
            string conn = offline ? "OFFLINE" : "ONLINE";

            statusChipText.text =
                $"Patient: {pid} | Study: {sid}\n" +
                $"Session: {sessId} | Events: {evCount} | {conn}";
        }

        private async Task EndSessionAndGenerateReportAsync()
        {
            isGeneratingReport = true;
            if (endAndReportButton != null)
            {
                endAndReportButton.interactable = false;
            }

            try
            {
                if (recorder == null || backendClient == null || recorder.IsOfflineMode || !backendClient.IsOnline)
                {
                    string localPath = recorder != null && !string.IsNullOrEmpty(recorder.OfflineLogPath)
                        ? recorder.OfflineLogPath
                        : Path.Combine(Application.persistentDataPath, "session_events_<id>.jsonl");
                    SetReportText(
                        "Report generation requires an online backend connection.\n" +
                        $"Offline events are saved locally at:\n{localPath}");
                    return;
                }

                SetReportText("Ending session and flushing remaining events...");
                bool endedOk = await recorder.EndSessionNowAsync();
                string sessionId = recorder.ActiveSessionId;
                if (!endedOk || string.IsNullOrEmpty(sessionId))
                {
                    string err = !string.IsNullOrEmpty(recorder.LastError)
                        ? recorder.LastError
                        : "Could not end active session.";
                    SetReportText($"Session end failed: {err}");
                    return;
                }

                SetReportText("Generating report from session metrics...");
                BackendResult<ReportApiDto> repRes = await backendClient.CreateReportAsync(sessionId);
                if (!repRes.Success || repRes.Data == null)
                {
                    SetReportText($"Report generation failed: {repRes.Error}");
                    return;
                }

                ReportApiDto rep = repRes.Data;
                SetReportText($"Downloading PDF for {rep.report_id}...");
                BackendBytesResult pdfRes = await backendClient.DownloadReportPdfAsync(rep.report_id);
                if (!pdfRes.Success || pdfRes.Data == null || pdfRes.Data.Length == 0)
                {
                    SetReportText($"PDF download failed: {pdfRes.Error}");
                    return;
                }

                string reportsDir = Path.Combine(Application.persistentDataPath, "reports");
                Directory.CreateDirectory(reportsDir);
                string pdfPath = Path.Combine(reportsDir, $"{rep.report_id}.pdf");
                await File.WriteAllBytesAsync(pdfPath, pdfRes.Data);

                SetReportText(FormatReportSummary(rep, pdfPath));
                RefreshStatusChip();

                string fileUri = "file:///" + pdfPath.Replace("\\", "/");
                Application.OpenURL(fileUri);
            }
            catch (Exception ex)
            {
                Debug.LogError($"SessionHud: Failed generating report: {ex.Message}");
                SetReportText("Could not complete report generation. Check Console for details.");
            }
            finally
            {
                isGeneratingReport = false;
                if (endAndReportButton != null)
                {
                    endAndReportButton.interactable = true;
                }
            }
        }

        private static string FormatReportSummary(ReportApiDto rep, string pdfPath)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"<b>Report:</b> {rep.report_id} ({rep.procedure})");
            if (rep.summary != null)
            {
                JObject s = rep.summary;
                sb.AppendLine($"Events: {s.Value<int?>("event_count") ?? 0} | Collisions: {s.Value<int?>("collision_count") ?? 0}");
                sb.AppendLine($"Laser activations: {s.Value<int?>("laser_activation_count") ?? 0} | Pulses: {s.Value<int?>("laser_pulse_count") ?? 0} | Energy: {s.Value<double?>("laser_delivered_energy_j") ?? 0:0.##} J");
                sb.AppendLine($"Fragments generated: {s.Value<int?>("fragment_count_generated") ?? 0} | Residual: {s.Value<int?>("residual_fragment_count") ?? 0}");
                string warn = s.Value<string>("data_warning");
                if (!string.IsNullOrWhiteSpace(warn))
                {
                    sb.AppendLine($"Warning: {warn}");
                }
            }

            sb.AppendLine($"PDF saved: {pdfPath}");
            return sb.ToString();
        }

        private void SetReportText(string text)
        {
            if (reportOutputText != null)
            {
                reportOutputText.text = text;
            }
        }
    }
}
