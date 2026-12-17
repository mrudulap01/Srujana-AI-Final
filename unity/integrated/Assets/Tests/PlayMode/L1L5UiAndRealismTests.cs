using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using SurgiTwin.Simulation.Anatomy;
using SurgiTwin.Simulation.Events;
using SurgiTwin.Simulation.Fragmentation;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Laser;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SurgiTwin.Tests.PlayMode
{
    public class L1L5UiAndRealismTests
    {
        private readonly List<InputDevice> disabledKeyboards = new List<InputDevice>();
        private readonly List<InputDevice> disabledMice = new List<InputDevice>();
        private Keyboard virtualKb;
        private Mouse virtualMouse;
        private InputSettings.BackgroundBehavior prevBg;
        private bool prevRunInBg;
#if UNITY_EDITOR
        private InputSettings.EditorInputBehaviorInPlayMode prevEditorInput;
#endif

        [SetUp]
        public void SetUp()
        {
            prevRunInBg = Application.runInBackground;
            Application.runInBackground = true;
            prevBg = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
#if UNITY_EDITOR
            prevEditorInput = InputSystem.settings.editorInputBehaviorInPlayMode;
            InputSystem.settings.editorInputBehaviorInPlayMode =
                InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
#endif
            foreach (InputDevice dev in InputSystem.devices)
            {
                if (dev is Keyboard kb && kb.enabled)
                {
                    InputSystem.DisableDevice(kb);
                    disabledKeyboards.Add(kb);
                }
                else if (dev is Mouse ms && ms.enabled)
                {
                    InputSystem.DisableDevice(ms);
                    disabledMice.Add(ms);
                }
            }
            virtualKb = InputSystem.AddDevice<Keyboard>("L1UiTestKb");
            virtualKb.MakeCurrent();
            virtualMouse = InputSystem.AddDevice<Mouse>("L1UiTestMouse");
            virtualMouse.MakeCurrent();
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
        }

        [TearDown]
        public void TearDown()
        {
            if (virtualKb != null && virtualKb.added)
            {
                InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
                InputSystem.RemoveDevice(virtualKb);
            }
            if (virtualMouse != null && virtualMouse.added)
            {
                InputSystem.QueueStateEvent(virtualMouse, new MouseState());
                InputSystem.RemoveDevice(virtualMouse);
            }
            foreach (InputDevice dev in disabledKeyboards)
            {
                if (dev != null && dev.added) InputSystem.EnableDevice(dev);
            }
            foreach (InputDevice dev in disabledMice)
            {
                if (dev != null && dev.added) InputSystem.EnableDevice(dev);
            }
            disabledKeyboards.Clear();
            disabledMice.Clear();
            InputSystem.settings.backgroundBehavior = prevBg;
#if UNITY_EDITOR
            InputSystem.settings.editorInputBehaviorInPlayMode = prevEditorInput;
#endif
            Application.runInBackground = prevRunInBg;
        }

        [UnityTearDown]
        public IEnumerator RestoreCleanTestScene()
        {
            foreach (SessionRecorder rec in Object.FindObjectsByType<SessionRecorder>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (rec != null) rec.StopRecording();
            }
            LumenGuard.Current = null;
            if (FragmentManager.Existing != null) Object.DestroyImmediate(FragmentManager.Existing.gameObject);

            Scene clean = SceneManager.CreateScene("PostL1CleanTestScene_" + Guid.NewGuid().ToString("N").Substring(0, 6));
            SceneManager.SetActiveScene(clean);
            Scene surg = SceneManager.GetSceneByName("SurgicalEnvironment");
            if (surg.IsValid() && surg.isLoaded)
            {
                AsyncOperation op = SceneManager.UnloadSceneAsync(surg);
                while (op != null && !op.isDone) yield return null;
            }
            yield return null;
        }

        private IEnumerator WaitForSceneReady()
        {
            var op = SceneManager.LoadSceneAsync("SurgicalEnvironment", LoadSceneMode.Single);
            while (!op.isDone) yield return null;
            float timeout = Time.realtimeSinceStartup + 8f;
            while (Time.realtimeSinceStartup < timeout)
            {
                var sc = Object.FindFirstObjectByType<ScopeController>();
                if (sc != null && sc.path != null && sc.path.IsValid) break;
                yield return null;
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator HamburgerMenu_OpenCloseWithP_KeepsScopeKeysWorking()
        {
            yield return WaitForSceneReady();

            Type panelType = Type.GetType("SurgiTwin.Surgical.SimulationControlPanel, Assembly-CSharp");
            Assert.NotNull(panelType, "SimulationControlPanel type not found.");
            object panel = Object.FindFirstObjectByType(panelType, FindObjectsInactive.Include);
            Assert.NotNull(panel, "SimulationControlPanel instance missing in SurgicalEnvironment.");

            PropertyInfo isOpenProp = panelType.GetProperty("IsDrawerOpen");
            Assert.IsFalse((bool)isOpenProp.GetValue(panel), "Hamburger drawer must start closed by default.");

            // Press P to open drawer
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState(Key.P));
            yield return null;
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
            yield return null;
            Assert.IsTrue((bool)isOpenProp.GetValue(panel), "Pressing P should open hamburger drawer.");

            // Drive scope forward with W while drawer is OPEN
            ScopeController scope = Object.FindFirstObjectByType<ScopeController>();
            Assert.NotNull(scope);
            float dBefore = scope.Depth;
            float end = Time.realtimeSinceStartup + 0.45f;
            while (Time.realtimeSinceStartup < end)
            {
                InputSystem.QueueStateEvent(virtualKb, new KeyboardState(Key.W));
                yield return null;
            }
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
            yield return null;
            Assert.Greater(scope.Depth, dBefore + 0.002f, "W key must still advance scope while drawer is open.");

            // Press P again to close drawer
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState(Key.P));
            yield return null;
            InputSystem.QueueStateEvent(virtualKb, new KeyboardState());
            yield return null;
            Assert.IsFalse((bool)isOpenProp.GetValue(panel), "Pressing P again should close hamburger drawer.");
        }

        [UnityTest]
        public IEnumerator EndoscopeWindow_DragResizeClampsAndDoesNotFireLaser()
        {
            yield return WaitForSceneReady();

            Type rigType = Type.GetType("SurgiTwin.Surgical.EndoscopeCameraRig, Assembly-CSharp");
            Assert.NotNull(rigType, "EndoscopeCameraRig type not found.");
            object rig = Object.FindFirstObjectByType(rigType, FindObjectsInactive.Include);
            Assert.NotNull(rig, "EndoscopeCameraRig missing in SurgicalEnvironment.");

            LaserMachine laser = Object.FindFirstObjectByType<LaserMachine>();
            Assert.NotNull(laser, "LaserMachine missing in SurgicalEnvironment.");
            laser.SetReady(true);
            int pulsesBefore = laser.TotalPulses;

            MethodInfo beginDrag = rigType.GetMethod("BeginWindowDrag");
            MethodInfo dragResize = rigType.GetMethod("DragWindowResize");
            MethodInfo endDrag = rigType.GetMethod("EndWindowDrag");
            MethodInfo resetWin = rigType.GetMethod("ResetWindow");
            PropertyInfo panelRectProp = rigType.GetProperty("PreviewPanelRect");
            PropertyInfo busyProp = rigType.GetProperty("IsPointerBusyOnWindow");

            beginDrag.Invoke(rig, new object[] { true });
            Assert.IsTrue((bool)busyProp.GetValue(null), "IsPointerBusyOnWindow must be true while resizing.");

            // Simulate huge resize delta -> should clamp to <= 60% of Screen.height and >= 200 px
            dragResize.Invoke(rig, new object[] { new Vector2(-3000f, 3000f) });

            // Left-click mouse while dragging PiP -> must NOT fire laser
            var pressedMouse = new MouseState { buttons = 1 };
            InputSystem.QueueStateEvent(virtualMouse, pressedMouse);
            yield return null;
            InputSystem.QueueStateEvent(virtualMouse, new MouseState());
            yield return null;
            Assert.AreEqual(pulsesBefore, laser.TotalPulses, "Dragging/resizing PiP window must not fire the laser.");

            endDrag.Invoke(rig, new object[] { true });
            var rt = (RectTransform)panelRectProp.GetValue(rig);
            Assert.NotNull(rt);
            Canvas rootCanvas = rt.GetComponentInParent<Canvas>();
            float scale = rootCanvas != null && rootCanvas.scaleFactor > 0.01f ? rootCanvas.scaleFactor : 1f;
            float physicalWidthPx = rt.sizeDelta.x * scale;
            Assert.GreaterOrEqual(physicalWidthPx, 198f);
            float maxExpected = Mathf.Max(200f, Screen.height * 0.60f) + 2f;
            Assert.LessOrEqual(physicalWidthPx, maxExpected);

            resetWin.Invoke(rig, null);
        }

        [UnityTest]
        public IEnumerator SidePanel_LightDarkTheme_Resize_AndStructuresTabWork()
        {
            yield return WaitForSceneReady();

            Type panelType = Type.GetType("SurgiTwin.Surgical.SimulationControlPanel, Assembly-CSharp");
            Assert.NotNull(panelType);
            object panel = Object.FindFirstObjectByType(panelType, FindObjectsInactive.Include);
            Assert.NotNull(panel);

            // 1. Theme toggle: Light mode turns MainCamera light and reverts cleanly to Dark
            MethodInfo setTheme = panelType.GetMethod("SetLightTheme");
            PropertyInfo isLightProp = panelType.GetProperty("IsLightTheme");
            setTheme.Invoke(panel, new object[] { true });
            Assert.IsTrue((bool)isLightProp.GetValue(panel));
            Assert.Greater(Camera.main.backgroundColor.r, 0.7f, "Light mode background must be bright neutral.");
            setTheme.Invoke(panel, new object[] { false });
            Assert.IsFalse((bool)isLightProp.GetValue(panel));
            Assert.Less(Camera.main.backgroundColor.r, 0.2f, "Dark mode background must be dark neutral.");

            // 2. Drawer resize clamps cleanly and persists
            MethodInfo setWidth = panelType.GetMethod("SetDrawerWidth");
            MethodInfo resetWidth = panelType.GetMethod("ResetDrawerWidth");
            PropertyInfo widthProp = panelType.GetProperty("DrawerWidth");
            setWidth.Invoke(panel, new object[] { 999f, false });
            float maxClamped = (float)widthProp.GetValue(panel);
            Assert.LessOrEqual(maxClamped, 620.5f);
            setWidth.Invoke(panel, new object[] { 100f, false });
            Assert.AreEqual(320f, (float)widthProp.GetValue(panel), 0.5f);
            resetWidth.Invoke(panel, null);

            // 3. Structures accordion shows active structure toggles once opened
            MethodInfo setExpanded = panelType.GetMethod("SetExpanded");
            MethodInfo openAcc = panelType.GetMethod("OpenAccordion");
            Type accEnum = panelType.GetNestedType("AccordionSection");
            object structsVal = Enum.Parse(accEnum, "Structures");
            setExpanded.Invoke(panel, new object[] { true });
            openAcc.Invoke(panel, new object[] { structsVal });
            yield return null;

            PropertyInfo hostProp = panelType.GetProperty("StructuresListHost");
            var host = (RectTransform)hostProp.GetValue(panel);
            Assert.NotNull(host);
            var toggles = host.GetComponentsInChildren<UnityEngine.UI.Toggle>(false);
            Assert.GreaterOrEqual(toggles.Length, 1, "3. Structures accordion must display active structure visibility rows.");

            setExpanded.Invoke(panel, new object[] { false });

            // 4. Endoscope tip light: OFF at 0%, smooth monotonic intensity above URP 0.001f threshold for 1%..100%
            Type rigType = Type.GetType("SurgiTwin.Surgical.EndoscopeCameraRig, Assembly-CSharp");
            Assert.NotNull(rigType);
            var rigComp = Object.FindFirstObjectByType(rigType, FindObjectsInactive.Include) as Component;
            Assert.NotNull(rigComp);
            MethodInfo setBright = rigType.GetMethod("SetLightBrightness");
            Camera endoCam = rigType.GetProperty("EndoscopeCamera")?.GetValue(rigComp) as Camera;
            Assert.NotNull(endoCam, "EndoscopeCamera must exist.");
            Light spotLight = null;
            foreach (Light l in endoCam.GetComponentsInChildren<Light>(true))
            {
                if (l.type == LightType.Spot) { spotLight = l; break; }
            }
            Assert.NotNull(spotLight, "Endoscope TipSpotLight must exist.");

            setBright.Invoke(rigComp, new object[] { 0f });
            Assert.IsFalse(spotLight.enabled, "Light must turn OFF at 0%.");

            float[] pcts = { 0.02f, 0.25f, 0.63f, 0.64f, 1.0f };
            float prevIntensity = 0f;
            foreach (float pct in pcts)
            {
                setBright.Invoke(rigComp, new object[] { pct });
                Assert.IsTrue(spotLight.enabled, $"Light must stay ON at {pct * 100f:F0}%.");
                Assert.Greater(spotLight.intensity, 0.0011f, $"Light intensity at {pct * 100f:F0}% must stay above URP 0.001 cull floor.");
                Assert.Greater(spotLight.intensity, prevIntensity, $"Light must grow gradually at {pct * 100f:F0}%.");
                prevIntensity = spotLight.intensity;
            }
        }
    }
}
