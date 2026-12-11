using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Layouts;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;
using UnityEngine.TestTools;
using Erupt.Interaction;

namespace Erupt.Interaction.Backends.Tests
{
    /// <summary>
    /// The two buttons that raise Activate on a controller: the one the activate action is
    /// bound to (the Menu button) and the lower face button of the same controller (X on the
    /// left), which a first-time user can find by feel. Driven by simulated controllers.
    /// </summary>
    public class XriControllerBackendTests
    {
        /// <summary>The buttons of a Touch controller that matter here, under the usages the OpenXR layouts give them.</summary>
        public struct TestControllerState : IInputStateTypeInfo
        {
            public FourCC format => new FourCC('E', 'T', 'C', 'B');

            [InputControl(name = "menu", layout = "Button", bit = 0)]
            [InputControl(name = "primaryButton", layout = "Button", bit = 1, usage = "PrimaryButton")]
            [InputControl(name = "secondaryButton", layout = "Button", bit = 2, usage = "SecondaryButton")]
            public int buttons;
        }

        [InputControlLayout(stateType = typeof(TestControllerState), commonUsages = new[] { "LeftHand", "RightHand" })]
        public class TestController : UnityEngine.InputSystem.XR.XRController
        {
        }

        private readonly InputTestFixture input = new InputTestFixture();
        private TestController left, right;
        private GameObject backendGo;
        private XriControllerBackend backend;
        private readonly List<InteractionIntent> intents = new();

        [SetUp]
        public void SetUp()
        {
            input.Setup();
            // As in the desktop tests: past the moment the editor entered play mode, or a
            // headless run drops the state events stamped around it.
            input.currentTime = 1e6;

            InputSystem.RegisterLayout<TestController>();
            left = InputSystem.AddDevice<TestController>();
            InputSystem.SetDeviceUsage(left, UnityEngine.InputSystem.CommonUsages.LeftHand);
            right = InputSystem.AddDevice<TestController>();
            InputSystem.SetDeviceUsage(right, UnityEngine.InputSystem.CommonUsages.RightHand);

            intents.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(backendGo);
            input.TearDown();
        }

        // The scenes' left backend: its activate action is the Menu button of the left controller.
        private static InputAction MenuOf(string hand) =>
            new InputAction("Menu", InputActionType.Button, $"<XRController>{{{hand}}}/menu");

        private void Build(InputAction activate, bool faceButton = true)
        {
            // Wired before the backend wakes, as a scene's is.
            backendGo = new GameObject("Left Controller Backend");
            backendGo.SetActive(false);
            backend = backendGo.AddComponent<XriControllerBackend>();
            backend.ActivateOnFaceButton = faceButton;
            if (activate != null) backend.ActivateAction = new InputActionProperty(activate);
            backend.Raw += intents.Add;
            backendGo.SetActive(true);
        }

        private static ButtonControl Button(InputDevice device, string name) => (ButtonControl)device[name];

        private IEnumerator Click(ButtonControl button)
        {
            input.Press(button);
            yield return null;
            yield return null;   // held: one press is one intent
            input.Release(button);
            yield return null;
        }

        private int Activations => intents.Count(i => i.Kind == IntentKind.Activate);

        [UnityTest]
        public IEnumerator TheMenuButton_IsActivate_AsBefore()
        {
            Build(MenuOf("LeftHand"));
            yield return null;

            yield return Click(Button(left, "menu"));
            Assert.AreEqual(1, Activations);
        }

        [UnityTest]
        public IEnumerator TheLowerFaceButtonOfTheSameController_IsActivateToo()
        {
            Build(MenuOf("LeftHand"));
            yield return null;
            Assert.IsTrue(backend.ActivateOnFaceButton, "On by default.");

            yield return Click(Button(left, "primaryButton"));
            Assert.AreEqual(1, Activations, "X on the left controller opens the panel, as the Menu button does.");

            yield return Click(Button(left, "primaryButton"));
            Assert.AreEqual(2, Activations, "And closes it again: one intent for each press.");
        }

        [UnityTest]
        public IEnumerator NoOtherButton_IsActivate()
        {
            Build(MenuOf("LeftHand"));
            yield return null;

            yield return Click(Button(left, "secondaryButton"));
            Assert.AreEqual(0, Activations, "Y is left alone: a scene may have its own use for it.");

            yield return Click(Button(right, "primaryButton"));
            Assert.AreEqual(0, Activations, "A on the other controller is not this controller's button.");

            yield return Click(Button(right, "menu"));
            Assert.AreEqual(0, Activations);
        }

        [UnityTest]
        public IEnumerator BothButtonsInOneFrame_AreOneActivate()
        {
            Build(MenuOf("LeftHand"));
            yield return null;

            // Two intents would open the panel and close it again.
            input.Press(Button(left, "menu"), queueEventOnly: true);
            input.Press(Button(left, "primaryButton"));
            yield return null;
            yield return null;
            input.Release(Button(left, "menu"), queueEventOnly: true);
            input.Release(Button(left, "primaryButton"));
            yield return null;

            Assert.AreEqual(1, Activations);
        }

        [UnityTest]
        public IEnumerator SwitchedOff_OnlyTheMenuButtonIsActivate()
        {
            Build(MenuOf("LeftHand"), faceButton: false);
            yield return null;

            yield return Click(Button(left, "primaryButton"));
            Assert.AreEqual(0, Activations);
            yield return Click(Button(left, "menu"));
            Assert.AreEqual(1, Activations);

            // And while the app runs.
            backend.ActivateOnFaceButton = true;
            yield return Click(Button(left, "primaryButton"));
            Assert.AreEqual(2, Activations);
            backend.ActivateOnFaceButton = false;
            yield return Click(Button(left, "primaryButton"));
            Assert.AreEqual(2, Activations);
        }

        [UnityTest]
        public IEnumerator ABackendWithoutAnActivateAction_GetsNoSecondButton()
        {
            // The scenes' right backend: no Menu button on that controller, and so no A either.
            // With a button on both backends one press would be two intents.
            Build(null);
            yield return null;

            yield return Click(Button(right, "primaryButton"));
            yield return Click(Button(left, "primaryButton"));
            Assert.AreEqual(0, Activations);
        }

        [UnityTest]
        public IEnumerator ActivateBoundToTheRightController_TakesThatControllersFaceButton()
        {
            Build(MenuOf("RightHand"));
            yield return null;

            yield return Click(Button(left, "primaryButton"));
            Assert.AreEqual(0, Activations);
            yield return Click(Button(right, "primaryButton"));
            Assert.AreEqual(1, Activations, "A on the right controller.");
        }

        [UnityTest]
        public IEnumerator ADisabledBackend_LetsGoOfTheButton()
        {
            Build(MenuOf("LeftHand"));
            yield return null;

            backend.enabled = false;
            yield return Click(Button(left, "primaryButton"));
            Assert.AreEqual(0, Activations);

            backend.enabled = true;
            yield return Click(Button(left, "primaryButton"));
            Assert.AreEqual(1, Activations);
        }

        [Test]
        public void TheFaceButton_IsOnTheHandTheActivateActionNames()
        {
            // As the XRI default actions bind the Menu button, per controller type.
            var menu = new InputAction("Menu", InputActionType.Button);
            menu.AddBinding("<OculusTouchController>{LeftHand}/menu");
            menu.AddBinding("<QuestTouchPlusController>{LeftHand}/menu");
            Assert.AreEqual("<XRController>{LeftHand}/{PrimaryButton}", XriControllerBackend.FaceButtonPath(menu));

            Assert.AreEqual("<XRController>{RightHand}/{PrimaryButton}",
                XriControllerBackend.FaceButtonPath(new InputAction("Menu", InputActionType.Button, "<XRController>{RightHand}/menu")));

            // No hand named: a face button on either controller would be a guess.
            Assert.IsNull(XriControllerBackend.FaceButtonPath(new InputAction("Menu", InputActionType.Button, "<Keyboard>/tab")));
            Assert.IsNull(XriControllerBackend.FaceButtonPath(new InputAction("Empty", InputActionType.Button)));
            Assert.IsNull(XriControllerBackend.FaceButtonPath(null));
        }
    }
}
