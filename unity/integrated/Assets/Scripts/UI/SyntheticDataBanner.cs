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
        private const string FallbackSyntheticWarningText = "SYNTHETIC / TEST DATA - NOT A PATIENT SCAN";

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

        public void BindBannerText(TMP_Text target)
        {
            bannerText = target;
            RefreshBanner();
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

            bool isSynthetic =
                packageLoader != null &&
                packageLoader.State == PackageState.Loaded &&
                packageLoader.Metadata != null &&
                packageLoader.Metadata.is_synthetic;

            if (!isSynthetic)
            {
                bannerText.text = string.Empty;
                return;
            }

            string warning = packageLoader.Metadata.data_warning;
            bannerText.text = !string.IsNullOrWhiteSpace(warning) ? warning : FallbackSyntheticWarningText;
        }
    }
}
