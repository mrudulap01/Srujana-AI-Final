using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using SurgiTwin.Simulation.Accessories;
using SurgiTwin.Simulation.Basket;
using SurgiTwin.Simulation.Instruments;
using SurgiTwin.Simulation.Navigation;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace SurgiTwin.Tests.PlayMode
{
    public class AccessoriesPlayModeTests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();
        private readonly List<InputDevice> disabledKeyboards = new List<InputDevice>();
        private Keyboard virtualKeyboard;
        private InputSettings.BackgroundBehavior prevBg;
        private bool prevRunInBackground;
#if UNITY_EDITOR
        private InputSettings.EditorInputBehaviorInPlayMode prevEditorInput;
#endif

        private ScopeController scope;
        private BasketController basket;
        private InstrumentKit kit;

        [SetUp]
        public void SetUp()
        {
            prevRunInBackground = Application.runInBackground;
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
            }
            virtualKeyboard = InputSystem.AddDevice<Keyboard>("AccessoriesTestKb");
            virtualKeyboard.MakeCurrent();
            QueueKeys();
        }

        [TearDown]
        public void TearDown()
        {
            QueueKeys();
            foreach (InputDevice dev in disabledKeyboards)
            {
                if (dev != null && dev.added) InputSystem.EnableDevice(dev);
            }
            disabledKeyboards.Clear();
            if (virtualKeyboard != null && virtualKeyboard.added) InputSystem.RemoveDevice(virtualKeyboard);

            InputSystem.settings.backgroundBehavior = prevBg;
#if UNITY_EDITOR
            InputSystem.settings.editorInputBehaviorInPlayMode = prevEditorInput;
#endif
            Application.runInBackground = prevRunInBackground;

            for (int i = spawned.Count - 1; i >= 0; i--)
            {
                if (spawned[i] != null) Object.DestroyImmediate(spawned[i]);
            }
            spawned.Clear();
        }

        private void QueueKeys(params Key[] keys)
        {
            if (virtualKeyboard == null || !virtualKeyboard.added) return;
            var state = keys != null && keys.Length > 0 ? new KeyboardState(keys) : new KeyboardState();
            InputSystem.QueueStateEvent(virtualKeyboard, state);
        }

        private IEnumerator TapKey(Key key)
        {
            QueueKeys(key);
            yield return null;
            QueueKeys();
            yield return null;
        }

        private IEnumerator BuildKitRig(float startDepth = 0.005f)
        {
            var pathGo = new GameObject("AccTestPath");
            spawned.Add(pathGo);
            var trunk = pathGo.AddComponent<CenterlinePath>();
            trunk.SetLocalPoints(new List<Vector3>
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(0f, 0f, 0.14f)
            });

            var netGo = new GameObject("AccTestNet");
            spawned.Add(netGo);
            var net = netGo.AddComponent<PathNetwork>();
            net.trunk = trunk;
            net.junctionIndex = 1;

            var scopeGo = new GameObject("AccTestScope");
            scopeGo.SetActive(false);
            spawned.Add(scopeGo);
            scope = scopeGo.AddComponent<ScopeController>();
            scope.network = net;
            scope.path = trunk;
            scope.startDepth = startDepth;
            scope.minDepth = 0f;
            scope.showDebugHud = false;
            scope.collisionEnabled = false;

            basket = scopeGo.AddComponent<BasketController>();
            basket.scope = scope;
            basket.showPanel = false;

            kit = scopeGo.AddComponent<InstrumentKit>();
            kit.EnsureAccessories();
            scopeGo.SetActive(true);

            yield return null;
            yield return null;
        }

        [UnityTest]
        public IEnumerator Guidewire_PlaceAndRemoveFiresEventsOnceAndDoesNotBlockScope()
        {
            yield return BuildKitRig(0.02f);

            int placedCount = 0, removedCount = 0;
            string placedId = null, removedId = null;
            kit.AccessoryPlaced += id => { if (id == GuidewireController.AccessoryId) { placedCount++; placedId = id; } };
            kit.AccessoryRemoved += id => { if (id == GuidewireController.AccessoryId) { removedCount++; removedId = id; } };

            float depthBefore = scope.Depth;
            yield return TapKey(kit.guidewire.toggleKey); // Enter guidewire mode + initial insert
            Assert.IsTrue(kit.guidewire.IsModeActive);
            Assert.IsTrue(kit.guidewire.IsPlaced);
            Assert.AreEqual(1, placedCount);
            Assert.AreEqual("guidewire", placedId);

            // Advance wire with W without moving scope
            float tEnd = Time.realtimeSinceStartup + 0.25f;
            while (Time.realtimeSinceStartup < tEnd && kit.guidewire.Depth < 0.012f)
            {
                QueueKeys(Key.W);
                yield return null;
            }
            QueueKeys();
            yield return null;
            Assert.Greater(kit.guidewire.Depth, 0.011f);
            Assert.AreEqual(depthBefore, scope.Depth, 1e-4f);

            // Exit guidewire mode, verify scope still advances freely past wire
            yield return TapKey(kit.guidewire.toggleKey);
            Assert.IsFalse(kit.guidewire.IsModeActive);
            float scopeDeadline = Time.realtimeSinceStartup + 1.0f;
            while (Time.realtimeSinceStartup < scopeDeadline && scope.Depth < depthBefore + 0.005f)
            {
                QueueKeys(Key.W);
                yield return null;
            }
            QueueKeys();
            yield return null;
            Assert.Greater(scope.Depth, depthBefore + 0.002f);

            // Withdraw/remove guidewire once
            kit.guidewire.Remove();
            Assert.IsFalse(kit.guidewire.IsPlaced);
            Assert.AreEqual(1, removedCount);
            Assert.AreEqual("guidewire", removedId);
        }

        [UnityTest]
        public IEnumerator AccessSheath_PlaceAndRemoveFiresEventsOnceAndUpdatesBasketLimit()
        {
            yield return BuildKitRig(0.01f);

            float defaultLimit = basket.maxExtractableSizeM;
            int placed = 0, removed = 0;
            kit.AccessoryPlaced += id => { if (id == AccessSheathController.AccessoryId) placed++; };
            kit.AccessoryRemoved += id => { if (id == AccessSheathController.AccessoryId) removed++; };

            yield return TapKey(kit.accessSheath.toggleKey); // Place
            Assert.IsTrue(kit.accessSheath.IsPlaced);
            Assert.AreEqual(1, placed);
            Assert.AreEqual(0, removed);
            float expected = kit.settings.sheathInnerDiameterM - kit.settings.sheathExtractionMarginM;
            Assert.AreEqual(expected, basket.maxExtractableSizeM, 1e-5f);
            Assert.Greater(kit.accessSheath.PlacedDepthM, 0.05f);

            yield return TapKey(kit.accessSheath.toggleKey); // Remove
            Assert.IsFalse(kit.accessSheath.IsPlaced);
            Assert.AreEqual(1, placed);
            Assert.AreEqual(1, removed);
            Assert.AreEqual(defaultLimit, basket.maxExtractableSizeM, 1e-5f);
        }

        [UnityTest]
        public IEnumerator DJStent_PlaceAndRemoveFiresEventsOnceAndHonorsPrecondition()
        {
            yield return BuildKitRig(0.04f); // 4 cm depth initially

            int placed = 0, removed = 0;
            kit.AccessoryPlaced += id => { if (id == DJStentController.AccessoryId) placed++; };
            kit.AccessoryRemoved += id => { if (id == DJStentController.AccessoryId) removed++; };

            kit.requireScopeWithdrawnForStent = true;
            kit.SyncPreconditions();
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Withdraw scope"));
            yield return TapKey(kit.djStent.toggleKey); // Blocked because depth 4 cm > 1 cm
            Assert.IsFalse(kit.djStent.IsPlaced);
            Assert.AreEqual(0, placed);

            kit.requireScopeWithdrawnForStent = false;
            kit.SyncPreconditions();
            yield return TapKey(kit.djStent.toggleKey); // Place
            Assert.IsTrue(kit.djStent.IsPlaced);
            Assert.AreEqual(1, placed);

            yield return TapKey(kit.djStent.toggleKey); // Remove
            Assert.IsFalse(kit.djStent.IsPlaced);
            Assert.AreEqual(1, removed);
        }

        [UnityTest]
        public IEnumerator IrrigationSystem_ToggleAndPressureStepsFireEventsOnceAndClamp()
        {
            yield return BuildKitRig(0.01f);

            int placed = 0, removed = 0, changed = 0;
            kit.AccessoryPlaced += id => { if (id == IrrigationSystem.AccessoryId) placed++; };
            kit.AccessoryRemoved += id => { if (id == IrrigationSystem.AccessoryId) removed++; };
            kit.irrigation.IrrigationChanged += (_, __) => changed++;

            yield return TapKey(kit.irrigation.toggleKey); // ON
            Assert.IsTrue(kit.irrigation.IsPumpOn);
            Assert.AreEqual(1, placed);

            float p0 = kit.irrigation.PumpPressureCmH2O;
            yield return TapKey(kit.irrigation.pressureUpKey);
            Assert.Greater(kit.irrigation.PumpPressureCmH2O, p0);

            yield return TapKey(kit.irrigation.pressureDownKey);
            Assert.AreEqual(p0, kit.irrigation.PumpPressureCmH2O, 1e-4f);

            kit.irrigation.SetPressureCmH2O(9999f);
            Assert.AreEqual(kit.settings.maxPumpPressureCmH2O, kit.irrigation.PumpPressureCmH2O, 1e-4f);

            yield return TapKey(kit.irrigation.toggleKey); // OFF
            Assert.IsFalse(kit.irrigation.IsPumpOn);
            Assert.AreEqual(1, removed);
            Assert.GreaterOrEqual(changed, 4);
        }
    }
}
