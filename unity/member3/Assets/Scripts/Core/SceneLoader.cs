using UnityEngine;
using UnityEngine.SceneManagement;

namespace SurgiTwin.Core
{
    /// <summary>
    /// Handles loading between the application's core scenes and exiting the application.
    /// </summary>
    public class SceneLoader : MonoBehaviour
    {
        public const string MainMenuScene = "MainMenu";
        public const string PatientSelectionScene = "PatientSelection";
        public const string SurgicalEnvironmentScene = "SurgicalEnvironment";

        /// <summary>
        /// Loads the main menu scene.
        /// </summary>
        public void LoadMainMenu()
        {
            LoadScene(MainMenuScene);
        }

        /// <summary>
        /// Loads the patient selection scene.
        /// </summary>
        public void LoadPatientSelection()
        {
            LoadScene(PatientSelectionScene);
        }

        /// <summary>
        /// Loads the surgical environment scene.
        /// </summary>
        public void LoadSurgicalEnvironment()
        {
            LoadScene(SurgicalEnvironmentScene);
        }

        /// <summary>
        /// Stops Play Mode when running in the Unity Editor, or quits the built application.
        /// </summary>
        public void QuitApplication()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        private void LoadScene(string sceneName)
        {
            if (!Application.CanStreamedLevelBeLoaded(sceneName))
            {
                Debug.LogError(
                    $"[{nameof(SceneLoader)}] Cannot load scene '{sceneName}'. Ensure it is added to Build Profiles / Scenes In Build.",
                    this
                );
                return;
            }

            SceneManager.LoadScene(sceneName);
        }
    }
}
