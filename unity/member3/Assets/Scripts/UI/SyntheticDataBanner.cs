using SurgiTwin.Integration;
using TMPro;
using UnityEngine;

namespace SurgiTwin.UI
{
    /// <summary>
    /// Displays a warning banner when the loaded patient model package is marked as synthetic/test data.
    /// </summary>
    public class SyntheticDataBanner : MonoBehaviour
    {
        private const string SyntheticWarningText = "KiTS23 DEMO DATA - STONE IS SYNTHETIC - NOT A PATIENT SCAN";

        [Tooltip("TextMeshPro label used to display the synthetic data warning.")]
        [SerializeField] private TMP_Text bannerText;

        [Tooltip("Package loader whose Metadata.is_synthetic flag controls this banner.")]
        [SerializeField] private PatientModelPackageLoader packageLoader;

        private void OnEnable()
        {
            if (packageLoader != null)
            {
                packageLoader.OnPackageFinished += HandlePackageFinished;
            }

            RefreshBanner();
        }

        private void OnDisable()
        {
            if (packageLoader != null)
            {
                packageLoader.OnPackageFinished -= HandlePackageFinished;
            }
        }

        private void HandlePackageFinished(bool success)
        {
            RefreshBanner();
        }

        private void RefreshBanner()
        {
            if (bannerText == null)
            {
                return;
            }

            bool showSyntheticBanner =
                packageLoader != null &&
                packageLoader.State == PackageState.Loaded &&
                packageLoader.Metadata != null &&
                packageLoader.Metadata.is_synthetic;

            bannerText.text = showSyntheticBanner ? SyntheticWarningText : string.Empty;
        }
    }
}
