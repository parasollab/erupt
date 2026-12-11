using NUnit.Framework;

namespace Erupt.Interaction.Backends.Tests
{
    /// <summary>
    /// When the hand on a held controller is drawn, and which controller model goes with it.
    /// The rule reads no device, so every case is stated here as plain facts and a clock.
    /// </summary>
    public class ControllerHandsPolicyTests
    {
        private ControllerHandsPolicy policy;

        // A held controller with a hand pose, the rig on its controller, nothing in the way.
        private static ControllerHandInputs Held(ControllerHandPose pose = ControllerHandPose.ConformingToController) =>
            new ControllerHandInputs
            {
                switchedOn = true,
                platformReady = true,
                pose = pose,
                controllerInUse = true,
                trackedByXrHands = false,
                controllerInHand = true,
                handPoseValid = true,
            };

        [SetUp]
        public void SetUp() => policy = new ControllerHandsPolicy { HideDelay = 0.25f };

        [Test]
        public void AHeldController_ShowsTheHandAroundMetasModel_AndNotTheRigsVisual()
        {
            ControllerHandVisibility show = policy.Decide(Held(), 10.0);

            Assert.AreEqual(ControllerHandState.Shown, show.state);
            Assert.IsTrue(show.runHand);
            Assert.IsTrue(show.hand);
            Assert.IsTrue(show.deviceController, "The conforming hand is shaped around the device maker's model.");
            Assert.IsFalse(show.rigController, "The controller is not drawn twice.");
        }

        [Test]
        public void ANaturalHand_IsDrawnWithNoControllerInIt()
        {
            ControllerHandVisibility show = policy.Decide(Held(ControllerHandPose.Natural), 10.0);

            Assert.AreEqual(ControllerHandState.Shown, show.state);
            Assert.IsTrue(show.hand);
            Assert.IsFalse(show.deviceController, "A natural hand is not shaped around the controller.");
            Assert.IsFalse(show.rigController);
        }

        [Test]
        public void SwitchedOff_NothingIsShownOrRun_AndTheRigKeepsItsVisual()
        {
            ControllerHandInputs inputs = Held();
            inputs.switchedOn = false;
            ControllerHandVisibility show = policy.Decide(inputs, 10.0);

            Assert.AreEqual(ControllerHandState.SwitchedOff, show.state);
            Assert.IsFalse(show.runHand);
            Assert.IsFalse(show.hand);
            Assert.IsFalse(show.deviceController);
            Assert.IsTrue(show.rigController);
        }

        [Test]
        public void WithoutTheDevice_NothingIsShown()
        {
            // The editor: the switch is on and the rig's controller object is active, as it is
            // with the device simulator, and there is no hand data to draw.
            ControllerHandInputs inputs = Held();
            inputs.platformReady = false;
            ControllerHandVisibility show = policy.Decide(inputs, 10.0);

            Assert.AreEqual(ControllerHandState.PlatformNotReady, show.state);
            Assert.IsFalse(show.runHand);
            Assert.IsFalse(show.hand);
            Assert.IsTrue(show.rigController);
        }

        [Test]
        public void WithTheRigOnTrackedHands_NoHandIsDrawn_WhateverTheDeviceSays()
        {
            // XRI deactivated the controller object: the user works with bare hands, and the
            // rig draws those. A device that still calls the controller held changes nothing.
            ControllerHandInputs inputs = Held();
            inputs.controllerInUse = false;
            ControllerHandVisibility show = policy.Decide(inputs, 10.0);

            Assert.AreEqual(ControllerHandState.ControllerNotInUse, show.state);
            Assert.IsFalse(show.runHand, "The hand object does not even run: nothing of it can overlap the tracked hand.");
            Assert.IsFalse(show.hand);
            Assert.IsFalse(show.deviceController);
        }

        [Test]
        public void AHandThatXrHandsTracks_IsLeftToTheRigsHandVisual()
        {
            ControllerHandInputs inputs = Held();
            inputs.trackedByXrHands = true;
            ControllerHandVisibility show = policy.Decide(inputs, 10.0);

            Assert.AreEqual(ControllerHandState.DrawnByTrackedHands, show.state);
            Assert.IsFalse(show.runHand);
            Assert.IsFalse(show.hand, "Never two hands on one side.");
            Assert.IsTrue(show.rigController);
        }

        [Test]
        public void AControllerThatIsNotHeld_ShowsNoHand_ButTheHandKeepsRunning()
        {
            ControllerHandInputs inputs = Held();
            inputs.controllerInHand = false;
            inputs.handPoseValid = false;
            ControllerHandVisibility show = policy.Decide(inputs, 10.0);

            Assert.AreEqual(ControllerHandState.ControllerNotInHand, show.state);
            Assert.IsTrue(show.runHand, "The hand object is what learns that the controller was picked up.");
            Assert.IsFalse(show.hand);
            Assert.IsTrue(show.rigController, "A controller lying on the table is still drawn, by the rig.");
        }

        [Test]
        public void AHeldControllerWithNoHandPose_ShowsNoHand_AndSaysSo()
        {
            ControllerHandInputs inputs = Held();
            inputs.handPoseValid = false;
            ControllerHandVisibility show = policy.Decide(inputs, 10.0);

            Assert.AreEqual(ControllerHandState.NoHandPose, show.state);
            Assert.IsTrue(show.runHand);
            Assert.IsFalse(show.hand);
            Assert.IsTrue(show.rigController);
        }

        [Test]
        public void ADropOutShorterThanTheDelay_DoesNotSwapTheControllerModel()
        {
            Assert.IsTrue(policy.Decide(Held(), 10.00).hand);

            ControllerHandInputs dropped = Held();
            dropped.handPoseValid = false;
            ControllerHandVisibility during = policy.Decide(dropped, 10.10);
            Assert.IsTrue(during.hand, "0.1 s without a pose, with a delay of 0.25 s.");
            Assert.IsTrue(during.deviceController);
            Assert.IsFalse(during.rigController);

            Assert.IsTrue(policy.Decide(dropped, 10.25).hand, "At the delay exactly, still shown.");

            ControllerHandVisibility after = policy.Decide(dropped, 10.26);
            Assert.IsFalse(after.hand, "Past the delay, gone.");
            Assert.IsTrue(after.rigController);
            Assert.AreEqual(ControllerHandState.NoHandPose, after.state);
        }

        [Test]
        public void TheDelayRunsFromTheLastGoodFrame()
        {
            ControllerHandInputs dropped = Held();
            dropped.controllerInHand = false;
            dropped.handPoseValid = false;

            policy.Decide(Held(), 10.0);
            policy.Decide(dropped, 10.2);
            policy.Decide(Held(), 10.3);
            Assert.IsTrue(policy.Decide(dropped, 10.5).hand, "0.2 s after the last good frame at 10.3.");
            Assert.IsFalse(policy.Decide(dropped, 10.6).hand);
        }

        [Test]
        public void PuttingTheControllerDown_HidesTheHandAtOnce_AndTheDelayDoesNotBringItBack()
        {
            policy.Decide(Held(), 10.0);

            ControllerHandInputs down = Held();
            down.controllerInUse = false;
            Assert.IsFalse(policy.Decide(down, 10.01).hand, "No delay for the change to tracked hands.");

            // Back on the controller a moment later, before the device has a hand pose again.
            ControllerHandInputs back = Held();
            back.handPoseValid = false;
            Assert.IsFalse(policy.Decide(back, 10.02).hand, "The hand of before the gap is not carried over it.");
        }

        [Test]
        public void TheSwitch_AndAHandTrackedByXrHands_AlsoActAtOnce()
        {
            policy.Decide(Held(), 10.0);
            ControllerHandInputs off = Held();
            off.switchedOn = false;
            Assert.IsFalse(policy.Decide(off, 10.01).hand);

            policy.Decide(Held(), 11.0);
            ControllerHandInputs tracked = Held();
            tracked.trackedByXrHands = true;
            Assert.IsFalse(policy.Decide(tracked, 11.01).hand);
        }

        [Test]
        public void WithNoDelay_ADropOutHidesTheHandOnTheNextFrame()
        {
            policy.HideDelay = 0f;
            policy.Decide(Held(), 10.0);

            ControllerHandInputs dropped = Held();
            dropped.handPoseValid = false;
            Assert.IsFalse(policy.Decide(dropped, 10.011).hand);
        }

        [Test]
        public void WhateverTheInputs_NeverTwoControllers_AndNeverAHandWithoutItsConditions()
        {
            int cases = 0;
            for (int bits = 0; bits < 64; bits++)
            {
                foreach (ControllerHandPose pose in new[] { ControllerHandPose.ConformingToController, ControllerHandPose.Natural })
                {
                    var inputs = new ControllerHandInputs
                    {
                        switchedOn = (bits & 1) != 0,
                        platformReady = (bits & 2) != 0,
                        controllerInUse = (bits & 4) != 0,
                        trackedByXrHands = (bits & 8) != 0,
                        controllerInHand = (bits & 16) != 0,
                        handPoseValid = (bits & 32) != 0,
                        pose = pose,
                    };

                    // A fresh rule each time: what is shown must follow from this frame alone.
                    ControllerHandVisibility show = new ControllerHandsPolicy().Decide(inputs, 10.0);
                    string what = $"inputs {bits}, {pose}";

                    Assert.IsFalse(show.deviceController && show.rigController, "Two controllers on one side: " + what);
                    Assert.IsTrue(show.deviceController || show.rigController || (show.hand && pose == ControllerHandPose.Natural),
                        "No controller at all, and not because a natural hand stands in for it: " + what);
                    Assert.IsTrue(!show.hand || show.runHand, "A hand on show that does not run: " + what);
                    Assert.IsTrue(!show.deviceController || show.hand, "Meta's controller model without the hand it belongs to: " + what);
                    Assert.AreEqual(show.hand, show.state == ControllerHandState.Shown, "The state and what is shown disagree: " + what);

                    bool allowed = inputs.switchedOn && inputs.platformReady && inputs.controllerInUse && !inputs.trackedByXrHands &&
                                   inputs.controllerInHand && inputs.handPoseValid;
                    Assert.AreEqual(allowed, show.hand, "The hand is shown exactly when every condition holds: " + what);
                    cases++;
                }
            }

            Assert.AreEqual(128, cases);
        }
    }
}
