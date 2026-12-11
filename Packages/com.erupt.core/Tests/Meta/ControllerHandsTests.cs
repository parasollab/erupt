using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.XR.Hands;

namespace Erupt.Interaction.Backends.Tests
{
    /// <summary>
    /// <see cref="ControllerHands"/> on a rig laid out as the scenes' is, with a stand-in for
    /// the headset: what it switches on the manager, what it builds and shows, what it hides
    /// of the rig, and that it gives all of it back. And, with the real SDK in the editor,
    /// that it does nothing at all.
    /// </summary>
    public class ControllerHandsTests
    {
        /// <summary>A headset that answers what the test tells it to.</summary>
        private sealed class FakeDevice : IControllerHandsDevice
        {
            public bool pluginReady = true, managerReady = true, managerPresent = true, posesAccepted = true;
            public bool leftInHand, rightInHand, leftPoseValid, rightPoseValid, leftTracked, rightTracked;
            public Pose leftPose = new Pose(new Vector3(-0.2f, 1.1f, 0.3f), Quaternion.Euler(10f, 20f, 30f));
            public Pose rightPose = new Pose(new Vector3(0.2f, 1.2f, 0.4f), Quaternion.Euler(40f, 50f, 60f));
            public OVRManager.ControllerDrivenHandPosesType poseType = OVRManager.ControllerDrivenHandPosesType.None;
            public int managersCreated, controllersConfigured;

            public bool PluginReady => pluginReady;
            public bool ManagerReady => managerReady;
            public bool ManagerPresent => managerPresent;

            public void CreateManager(Transform parent)
            {
                managersCreated++;
                managerPresent = true;
            }

            public OVRManager.ControllerDrivenHandPosesType PoseType
            {
                get => poseType;
                set => poseType = value;
            }

            public bool PosesAccepted => posesAccepted;
            public bool ControllerInHand(Handedness side) => side == Handedness.Left ? leftInHand : rightInHand;
            public Pose ControllerPose(Handedness side) => side == Handedness.Left ? leftPose : rightPose;
            public bool HandPoseValid(GameObject hand) => hand.name.Contains("Left") ? leftPoseValid : rightPoseValid;
            public bool TrackedByXrHands(Handedness side) => side == Handedness.Left ? leftTracked : rightTracked;
            public void ConfigureController(GameObject instance, Handedness side) => controllersConfigured++;
            public Material keptMaterial;
            public void KeepHandMaterial(GameObject hand, Material material) => keptMaterial = material;
            public string Describe(Handedness side, GameObject hand) => "fake";

            public void Hold(Handedness side, bool held)
            {
                if (side == Handedness.Left) leftInHand = leftPoseValid = held;
                else rightInHand = rightPoseValid = held;
            }
        }

        private GameObject rig, offset, leftController, rightController, leftVisual, rightVisual, templates, handTemplate, controllerTemplate;
        private ControllerHands hands;
        private FakeDevice device;

        [SetUp]
        public void SetUp()
        {
            // As in the scenes: the controllers under the Camera Offset, each with its visual.
            rig = new GameObject("XR Origin");
            rig.transform.SetPositionAndRotation(new Vector3(5f, 0f, -3f), Quaternion.Euler(0f, 90f, 0f));
            offset = Child(rig, "Camera Offset");
            leftController = Child(offset, "Left Controller");
            rightController = Child(offset, "Right Controller");
            leftVisual = Child(leftController, "Left Controller Visual");
            rightVisual = Child(rightController, "Right Controller Visual");

            // Stand-ins for Meta's prefabs: what is shown and where does not depend on what they draw.
            templates = new GameObject("Templates");
            handTemplate = Child(templates, "Hand");
            controllerTemplate = Child(templates, "OVRControllerPrefab");

            device = new FakeDevice();
            hands = offset.AddComponent<ControllerHands>();
            hands.Device = device;
            hands.HideDelay = 0f;
            hands.ControllerPrefab = controllerTemplate;
            hands.Configure(Handedness.Left, leftController, leftVisual, handTemplate);
            hands.Configure(Handedness.Right, rightController, rightVisual, handTemplate);

            // A frame runs between this and the test: the component starts when the test has
            // arranged its case, not on the defaults above.
            hands.enabled = false;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(rig);
            Object.DestroyImmediate(templates);
        }

        private static GameObject Child(GameObject parent, string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent.transform, false);
            return child;
        }

        // A colour read back from a material has been through the colour space conversion.
        private static void AssertColour(Color expected, Color actual)
        {
            Assert.AreEqual(expected.r, actual.r, 1e-3f, "red");
            Assert.AreEqual(expected.g, actual.g, 1e-3f, "green");
            Assert.AreEqual(expected.b, actual.b, 1e-3f, "blue");
            Assert.AreEqual(expected.a, actual.a, 1e-3f, "alpha");
        }

        // The hand object has to run for a frame before it can have a pose.
        private IEnumerator Frames(int count = 3)
        {
            for (int i = 0; i < count; i++) yield return null;
        }

        [Test]
        public void TheTwoPoses_AreTheSdksTwoSettings()
        {
            Assert.AreEqual(OVRManager.ControllerDrivenHandPosesType.ConformingToController,
                ControllerHands.ToMeta(ControllerHandPose.ConformingToController));
            Assert.AreEqual(OVRManager.ControllerDrivenHandPosesType.Natural, ControllerHands.ToMeta(ControllerHandPose.Natural));
            Assert.AreEqual(ControllerHandPose.ConformingToController, hands.Pose, "Conforming is the default.");
            Assert.IsTrue(hands.ShowControllerHands, "On by default.");
        }

        [UnityTest]
        public IEnumerator AHeldController_GetsItsHand_AndMetasModelWhereTheHeadsetPutsIt()
        {
            device.Hold(Handedness.Left, true);
            hands.enabled = true;
            yield return Frames();

            Assert.AreEqual(OVRManager.ControllerDrivenHandPosesType.ConformingToController, device.poseType,
                "The component is what turns the poses on, on whichever manager the scene has.");

            Assert.AreEqual(ControllerHandState.Shown, hands.Shown(Handedness.Left).state);
            GameObject hand = hands.HandObject(Handedness.Left);
            Assert.IsNotNull(hand);
            Assert.IsTrue(hand.activeInHierarchy);
            Assert.AreSame(offset.transform, hand.transform.parent, "The hand is in tracking space, where the runtime's root pose is.");

            GameObject controller = hands.ControllerObject(Handedness.Left);
            Assert.IsNotNull(controller);
            Assert.IsTrue(controller.activeInHierarchy);
            Assert.AreSame(offset.transform, controller.transform.parent);
            Assert.Less(Vector3.Distance(device.leftPose.position, controller.transform.localPosition), 1e-5f);
            Assert.Less(Quaternion.Angle(device.leftPose.rotation, controller.transform.localRotation), 1e-2f);
            Assert.AreEqual(1, controller.transform.childCount, "One instance of the controller prefab.");
            Assert.AreEqual(2, device.controllersConfigured, "Each side's model is told which side it is, once, before its first frame.");

            Assert.IsFalse(leftVisual.activeSelf, "The rig's visual is hidden: the controller is not drawn twice.");
            Assert.IsTrue(leftController.activeSelf, "The rig's controller object, with its rays and the tier 1 anchor, is left alone.");

            // The other side is not held, and is as the rig has it.
            Assert.AreEqual(ControllerHandState.ControllerNotInHand, hands.Shown(Handedness.Right).state);
            Assert.IsTrue(rightVisual.activeSelf);
            GameObject other = hands.ControllerObject(Handedness.Right);
            Assert.IsTrue(other == null || !other.activeSelf, "No model of Meta's on the side that is not held.");
        }

        [UnityTest]
        public IEnumerator TheControllerModel_FollowsTheHeadsetsPoseEveryFrame()
        {
            device.Hold(Handedness.Right, true);
            hands.enabled = true;
            yield return Frames();

            device.rightPose = new Pose(new Vector3(0.5f, 0.9f, 0.1f), Quaternion.Euler(0f, 170f, 0f));
            yield return null;

            Transform controller = hands.ControllerObject(Handedness.Right).transform;
            Assert.Less(Vector3.Distance(new Vector3(0.5f, 0.9f, 0.1f), controller.localPosition), 1e-5f);
            Assert.Less(Quaternion.Angle(Quaternion.Euler(0f, 170f, 0f), controller.localRotation), 1e-2f);
        }

        [UnityTest]
        public IEnumerator WhenXriChangesToTrackedHands_TheHandAndTheModelGo_AndTheVisualIsBack()
        {
            device.Hold(Handedness.Left, true);
            hands.enabled = true;
            yield return Frames();
            Assert.AreEqual(ControllerHandState.Shown, hands.Shown(Handedness.Left).state);

            // What XRInputModalityManager does when the user puts the controllers down. The
            // headset may go on calling the controller held; that must change nothing.
            leftController.SetActive(false);
            yield return null;

            Assert.AreEqual(ControllerHandState.ControllerNotInUse, hands.Shown(Handedness.Left).state);
            Assert.IsFalse(hands.HandObject(Handedness.Left).activeSelf, "Nothing of the hand on the controller is left to overlap the tracked hand.");
            Assert.IsFalse(hands.ControllerObject(Handedness.Left).activeSelf);
            Assert.IsTrue(leftVisual.activeSelf, "The rig's visual is as it was, for when the controller object comes back.");

            leftController.SetActive(true);
            yield return Frames();
            Assert.AreEqual(ControllerHandState.Shown, hands.Shown(Handedness.Left).state, "Picked up again.");
            Assert.IsFalse(leftVisual.activeSelf);
        }

        [UnityTest]
        public IEnumerator PutDownButStillTracked_TheRigDrawsTheController_AndNoHand()
        {
            device.Hold(Handedness.Left, true);
            hands.enabled = true;
            yield return Frames();

            device.Hold(Handedness.Left, false);
            yield return Frames(2);

            Assert.AreEqual(ControllerHandState.ControllerNotInHand, hands.Shown(Handedness.Left).state);
            Assert.IsFalse(hands.ControllerObject(Handedness.Left).activeSelf);
            Assert.IsTrue(leftVisual.activeSelf);
            Assert.IsTrue(hands.HandObject(Handedness.Left).activeSelf, "The hand object keeps running; it draws nothing without a pose.");
        }

        [UnityTest]
        public IEnumerator AHandThatXrHandsTracks_IsNotDrawnASecondTime()
        {
            device.Hold(Handedness.Left, true);
            device.leftTracked = true;
            hands.enabled = true;
            yield return Frames();

            Assert.AreEqual(ControllerHandState.DrawnByTrackedHands, hands.Shown(Handedness.Left).state);
            Assert.IsNull(hands.HandObject(Handedness.Left), "Not even built.");
            Assert.IsTrue(leftVisual.activeSelf);

            device.leftTracked = false;
            yield return Frames();
            Assert.AreEqual(ControllerHandState.Shown, hands.Shown(Handedness.Left).state);
        }

        [UnityTest]
        public IEnumerator ANaturalHand_HasNoControllerInIt()
        {
            hands.Pose = ControllerHandPose.Natural;
            device.Hold(Handedness.Left, true);
            hands.enabled = true;
            yield return Frames();

            Assert.AreEqual(OVRManager.ControllerDrivenHandPosesType.Natural, device.poseType);
            ControllerHandVisibility shown = hands.Shown(Handedness.Left);
            Assert.IsTrue(shown.hand);
            Assert.IsFalse(shown.deviceController);
            Assert.IsFalse(shown.rigController);
            Assert.IsFalse(leftVisual.activeSelf);
            GameObject controller = hands.ControllerObject(Handedness.Left);
            Assert.IsTrue(controller == null || !controller.activeSelf);

            // Changed while the app runs: the manager is told, and the model comes with the hand.
            hands.Pose = ControllerHandPose.ConformingToController;
            yield return Frames(2);
            Assert.AreEqual(OVRManager.ControllerDrivenHandPosesType.ConformingToController, device.poseType);
            Assert.IsTrue(hands.Shown(Handedness.Left).deviceController);
            Assert.IsTrue(hands.ControllerObject(Handedness.Left).activeSelf);
        }

        [UnityTest]
        public IEnumerator SwitchedOff_TheRigAndTheManagerAreAsTheyWereBefore()
        {
            device.poseType = OVRManager.ControllerDrivenHandPosesType.Natural; // What the scene's manager was set to.
            device.Hold(Handedness.Left, true);
            hands.enabled = true;
            yield return Frames();
            Assert.AreEqual(OVRManager.ControllerDrivenHandPosesType.ConformingToController, device.poseType);
            Assert.IsFalse(leftVisual.activeSelf);

            hands.ShowControllerHands = false;
            yield return null;

            Assert.AreEqual(ControllerHandState.SwitchedOff, hands.Shown(Handedness.Left).state);
            Assert.AreEqual(OVRManager.ControllerDrivenHandPosesType.Natural, device.poseType, "The manager has its own setting back.");
            Assert.IsTrue(leftVisual.activeSelf);
            Assert.IsFalse(hands.HandObject(Handedness.Left).activeSelf);
            Assert.IsFalse(hands.ControllerObject(Handedness.Left).activeSelf);

            hands.ShowControllerHands = true;
            yield return Frames();
            Assert.AreEqual(ControllerHandState.Shown, hands.Shown(Handedness.Left).state);
        }

        [UnityTest]
        public IEnumerator Disabled_ItGivesEverythingBackToo()
        {
            device.Hold(Handedness.Left, true);
            device.Hold(Handedness.Right, true);
            hands.enabled = true;
            yield return Frames();
            Assert.IsFalse(leftVisual.activeSelf);
            Assert.IsFalse(rightVisual.activeSelf);

            hands.enabled = false;

            Assert.AreEqual(OVRManager.ControllerDrivenHandPosesType.None, device.poseType);
            Assert.IsTrue(leftVisual.activeSelf);
            Assert.IsTrue(rightVisual.activeSelf);
            Assert.IsFalse(hands.HandObject(Handedness.Left).activeSelf);
            Assert.IsFalse(hands.ControllerObject(Handedness.Right).activeSelf);
        }

        [UnityTest]
        public IEnumerator AVisualThatWasOff_IsNotSwitchedOnWhenItIsGivenBack()
        {
            rightVisual.SetActive(false); // A scene that hides the rig's model on purpose.
            device.Hold(Handedness.Right, true);
            hands.enabled = true;
            yield return Frames();
            Assert.AreEqual(ControllerHandState.Shown, hands.Shown(Handedness.Right).state);

            device.Hold(Handedness.Right, false);
            yield return Frames(2);
            Assert.IsFalse(rightVisual.activeSelf);
        }

        [UnityTest]
        public IEnumerator WithoutMetasControllerPrefab_TheRigsVisualStays()
        {
            hands.ControllerPrefab = null;
            device.Hold(Handedness.Left, true);
            hands.enabled = true;
            yield return Frames();

            ControllerHandVisibility shown = hands.Shown(Handedness.Left);
            Assert.IsTrue(shown.hand);
            Assert.IsFalse(shown.deviceController);
            Assert.IsTrue(shown.rigController, "A controller that cannot be drawn Meta's way is still drawn.");
            Assert.IsTrue(leftVisual.activeSelf);
        }

        [UnityTest]
        public IEnumerator TheHands_AreDrawnTranslucent_WithTheComponentsColours()
        {
            Shader shader = Shader.Find("Erupt/Controller Hand");
            Assert.IsNotNull(shader, "The hand shader is part of the package.");
            Assume.That(shader.isSupported, "This run has no graphics device that can tell whether the shader is supported.");

            // A hand that draws something, with a material of its own as Meta's prefab has.
            var own = new Material(shader) { name = "own" };
            var body = handTemplate.AddComponent<MeshRenderer>();
            body.sharedMaterial = own;
            body.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;

            hands.HandShader = shader;
            hands.FillColor = new Color(0.2f, 0.4f, 0.6f, 0.05f);
            hands.OutlineColor = new Color(1f, 0.9f, 0.8f, 0.7f);
            hands.OutlineSharpness = 4f;
            device.Hold(Handedness.Left, true);
            device.Hold(Handedness.Right, true);
            hands.enabled = true;
            yield return Frames();

            var left = hands.HandObject(Handedness.Left).GetComponent<MeshRenderer>();
            var right = hands.HandObject(Handedness.Right).GetComponent<MeshRenderer>();
            Material look = left.sharedMaterial;
            Assert.AreNotSame(own, look);
            Assert.AreSame(shader, look.shader);
            Assert.AreSame(look, right.sharedMaterial, "One material for both hands.");
            AssertColour(new Color(0.2f, 0.4f, 0.6f, 0.05f), look.GetColor("_FillColor"));
            AssertColour(new Color(1f, 0.9f, 0.8f, 0.7f), look.GetColor("_OutlineColor"));
            Assert.AreEqual(4f, look.GetFloat("_OutlineSharpness"), 1e-6f);
            Assert.AreEqual(UnityEngine.Rendering.ShadowCastingMode.Off, left.shadowCastingMode, "A hand that is mostly not there casts no shadow.");
            Assert.AreSame(look, device.keptMaterial, "Meta's mesh renderer is told, or it would put its own material back.");
            Assert.Greater(look.renderQueue, 3000, "Drawn after the world-space UI, so that a menu behind the hand shows through it.");

            // Tuned while the app runs.
            hands.FillColor = new Color(0f, 0f, 0f, 0f);
            yield return null;
            AssertColour(new Color(0f, 0f, 0f, 0f), left.sharedMaterial.GetColor("_FillColor"));

            // And switched back to the hand prefab's own look.
            hands.TranslucentHands = false;
            yield return null;
            Assert.AreSame(own, left.sharedMaterial);
            Assert.AreSame(own, right.sharedMaterial);
            Assert.AreEqual(UnityEngine.Rendering.ShadowCastingMode.On, left.shadowCastingMode);
            Assert.AreSame(own, device.keptMaterial);

            hands.TranslucentHands = true;
            yield return null;
            Assert.AreSame(shader, left.sharedMaterial.shader);

            Object.DestroyImmediate(own);
        }

        [UnityTest]
        public IEnumerator WithoutAShaderForTheTranslucentLook_TheHandKeepsItsOwnMaterial()
        {
            var own = new Material(Shader.Find("Sprites/Default")) { name = "own" };
            handTemplate.AddComponent<MeshRenderer>().sharedMaterial = own;

            hands.HandShader = null;
            hands.TranslucentHands = true;
            device.Hold(Handedness.Left, true);
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("No shader for the translucent hands"));
            hands.enabled = true;
            yield return Frames();

            Assert.AreEqual(ControllerHandState.Shown, hands.Shown(Handedness.Left).state, "The hand is still drawn.");
            Assert.AreSame(own, hands.HandObject(Handedness.Left).GetComponent<MeshRenderer>().sharedMaterial);

            Object.DestroyImmediate(own);
        }

        [UnityTest]
        public IEnumerator ASceneWithoutAManager_GetsOne_Once()
        {
            device.managerPresent = false;
            device.managerReady = false;
            device.Hold(Handedness.Left, true);
            hands.enabled = true;
            yield return Frames();

            Assert.AreEqual(1, device.managersCreated);
            Assert.AreEqual(ControllerHandState.PlatformNotReady, hands.Shown(Handedness.Left).state, "Nothing is asked of the headset before the manager runs.");
            Assert.AreEqual(OVRManager.ControllerDrivenHandPosesType.None, device.poseType);
            Assert.IsTrue(leftVisual.activeSelf);

            device.managerReady = true;
            yield return Frames();
            Assert.AreEqual(1, device.managersCreated);
            Assert.AreEqual(ControllerHandState.Shown, hands.Shown(Handedness.Left).state);
        }

        [UnityTest]
        public IEnumerator ASceneWithoutAManager_IsLeftWithoutOne_WhenTheComponentIsToldSo()
        {
            hands.CreateManagerIfMissing = false;
            device.managerPresent = false;
            device.managerReady = false;
            device.Hold(Handedness.Left, true);
            hands.enabled = true;
            yield return Frames();

            Assert.AreEqual(0, device.managersCreated);
            Assert.AreEqual(ControllerHandState.PlatformNotReady, hands.Shown(Handedness.Left).state);
            Assert.IsNull(hands.HandObject(Handedness.Left));
            Assert.IsTrue(leftVisual.activeSelf);
        }

        [UnityTest]
        public IEnumerator AManagerThatHasNotStartedYet_IsWaitedFor_NotDoubled()
        {
            device.managerPresent = true;
            device.managerReady = false;
            hands.enabled = true;
            yield return Frames();
            Assert.AreEqual(0, device.managersCreated, "The SDK allows one manager; a second would be destroyed, or destroy the scene's.");
        }

        [UnityTest]
        public IEnumerator InTheEditor_WithTheRealSdk_NothingHappens()
        {
            // No fake: the plugin does not run here, as it does not in any editor without a headset.
            hands.Device = null;
            hands.ShowControllerHands = true;
            hands.enabled = true;
            yield return Frames();

            Assert.AreEqual(ControllerHandState.PlatformNotReady, hands.Shown(Handedness.Left).state);
            Assert.AreEqual(ControllerHandState.PlatformNotReady, hands.Shown(Handedness.Right).state);
            Assert.IsNull(hands.HandObject(Handedness.Left));
            Assert.IsNull(hands.ControllerObject(Handedness.Left));
            Assert.IsTrue(leftVisual.activeSelf);
            Assert.IsTrue(rightVisual.activeSelf);
            Assert.IsNull(rig.GetComponentInChildren<OVRManager>(true), "No manager is added where there is no headset to manage.");
        }
    }
}
