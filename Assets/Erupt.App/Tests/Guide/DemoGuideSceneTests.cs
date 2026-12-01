#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.MoveIt;
using Erupt.Ui;
using RosMessageTypes.Moveit;

namespace Erupt.App.Guide.Tests
{
    /// <summary>
    /// The guide in the reference scene: it is there with nothing wired, follows what the user
    /// does through one planned motion, points at the thing each step is about, and starts the
    /// demonstration over.
    /// </summary>
    public class DemoGuideSceneTests : GuideSceneFixture
    {
        private GuideCard Card => guide.Card;
        private GuidePointer Pointer => guide.Pointer;

        // The whole tour, done the way the card asks.
        private IEnumerator PlanAMotion()
        {
            yield return SelectHand();
            yield return Press("set-start");
            yield return MoveHand(new Vector3(0f, -0.12f, 0.15f));
            yield return Press("set-goal");
            yield return Press("plan");
            yield return Until(() => guide.Step == GuideStep.Done, 3f, "the plan");
        }

        [UnityTest]
        public IEnumerator TheGuide_IsThereWithNothingWired_AndStartsAtTheHand()
        {
            Assert.AreEqual(GuideStep.SelectHand, guide.Step);
            Assert.AreSame(robot, guide.Robot);
            Assert.IsTrue(Card.gameObject.activeInHierarchy, "The card is showing.");
            Assert.AreEqual("STEP 1 OF 5", Card.Counter);
            Assert.AreEqual("Select the robot's hand", Card.Title);
            Assert.IsNotEmpty(Card.Key, "The card names the control to use.");
            Assert.IsEmpty(Card.Note, "No hint yet, and nothing went wrong.");

            // The pointer is on the ball of the robot's hand, beside it.
            Assert.AreSame(Handle, Pointer.WorldTarget);
            Assert.IsTrue(Pointer.ArrowShowing);
            Assert.Less(Vector3.Distance(Pointer.ArrowTip, Handle.position), 0.25f, "The arrow's tip is at the handle.");

            // The card belongs to the tier UI (it hides with it) and has its switch in Settings.
            CollectionAssert.Contains(ui.Widgets.Select(w => w.Id).ToArray(), GuideCard.WidgetId);
            CollectionAssert.Contains(ui.Settings.Sections.ToArray(), DemoGuide.SettingsSection);

            // It stands beside the robot, in the view, upright and facing the viewer, and
            // neither it nor its arrow is between the viewer and the hand.
            yield return Seconds(0.3f);
            Transform cardTransform = Card.Canvas.transform;
            Vector3 view = cam.WorldToViewportPoint(cardTransform.position);
            Assert.Greater(view.z, 0f, "The card is in front of the viewer.");
            Assert.That(Vector3.Distance(cardTransform.position, robot.transform.position), Is.InRange(0.5f, 1.6f), "It stands beside the robot.");
            Assert.AreEqual(0f, Vector3.Dot(cardTransform.forward, Vector3.up), 1e-3f, "It stands upright.");
            Assert.Greater(Vector3.Dot(cardTransform.forward, cardTransform.position - cam.transform.position), 0f, "It faces the viewer.");
            var cardCollider = Card.Canvas.GetComponent<Collider>();
            Physics.SyncTransforms();
            Vector3 eye = cam.transform.position;
            foreach (Vector3 point in new[] { Handle.position, robot.transform.position + Vector3.up * 0.3f })
                Assert.IsFalse(cardCollider.Raycast(new Ray(eye, (point - eye).normalized), out _, Vector3.Distance(eye, point)),
                    "The card is not in front of the robot.");
        }

        [UnityTest]
        public IEnumerator TheTour_FollowsWhatTheUserDoes_AndPointsAtEachThing()
        {
            // 1. The hand.
            yield return SelectHand();
            Assert.AreEqual(GuideStep.SetStart, guide.Step);
            Assert.AreEqual("STEP 2 OF 5", Card.Counter);
            Assert.AreEqual("Press Set Start", Card.Title);
            Assert.AreSame(ui.TierTwo.ButtonFor("set-start"), Pointer.Button, "The pointer frames the button to press.");
            Assert.IsNotNull(Pointer.Frame);
            Assert.IsTrue(Pointer.Frame.transform.IsChildOf(ui.TierTwo.ButtonFor("set-start").transform), "The frame rides the button.");
            Assert.IsFalse(Pointer.ArrowShowing, "One target at a time.");
            Assert.IsFalse(Pointer.Frame.GetComponentsInChildren<Graphic>(true).Any(g => g.raycastTarget), "The frame takes no press meant for the button.");

            // 2. Set Start: the hand is to be moved, which needs no menu.
            yield return Press("set-start");
            Assert.IsTrue(moveIt.HasStart);
            Assert.AreEqual(GuideStep.MoveHand, guide.Step);
            Assert.AreEqual("STEP 3 OF 5", Card.Counter);
            Assert.AreSame(Handle, Pointer.WorldTarget);
            Assert.IsNull(Pointer.Frame, "The frame left the button.");

            // 3. The hand is carried somewhere else and let go.
            yield return MoveHand(new Vector3(0f, -0.12f, 0.15f));
            Assert.AreEqual(GuideStep.SetGoal, guide.Step);
            Assert.AreSame(ui.TierTwo.ButtonFor("set-goal"), Pointer.Button);

            // 4. Set Goal, 5. Plan.
            yield return Press("set-goal");
            Assert.AreEqual(GuideStep.Plan, guide.Step);
            Assert.AreEqual("STEP 5 OF 5", Card.Counter);
            Assert.AreSame(ui.TierTwo.ButtonFor("plan"), Pointer.Button);
            yield return Press("plan");

            // The plan arrived: the tour is over. The card asks for nothing more, points at
            // nothing, and leaves starting over to whoever runs the demonstration.
            yield return Until(() => guide.Step == GuideStep.Done, 3f, "the plan");
            Assert.AreEqual(SelectionKind.Trajectory, selection.CurrentKind);
            Assert.AreEqual("STEP 5 OF 5", Card.Counter);
            Assert.AreEqual("Done", Card.Title);
            yield return null;
            Assert.IsFalse(Pointer.IsPointing, "Nothing is pointed at: not Execute, not Restart demo.");
            Assert.IsNull(Pointer.Frame);
            Assert.IsEmpty(Card.Key);
            StringAssert.DoesNotContain("estart", Card.Body);
            Assert.IsTrue(robot.Ghosts.IsPreviewPlaying, "The plan's preview plays, which is what the card talks about.");
            Assert.AreEqual(0, bus.CountOn(CommandTopic), "Nothing was sent to the robot: the tour does not run the plan.");
            Assert.IsFalse(Card.ConfirmRestart, "Nothing is lost by a restart now: one press.");

            // The plan's menu still has Execute, for someone who wants it; the card stays as it is.
            yield return Press("execute");
            Assert.AreEqual(1, bus.CountOn(CommandTopic));
            yield return RosRobotArrives();
            Assert.AreEqual(GuideStep.Done, guide.Step);
            Assert.IsFalse(Pointer.IsPointing);

            // A new start begins another round.
            yield return SelectHand();
            yield return Press("set-start");
            Assert.AreEqual(GuideStep.MoveHand, guide.Step);
            Assert.AreEqual("STEP 3 OF 5", Card.Counter);
        }

        // The user does it their own way: loses the selection, sets the goal where the start is,
        // puts the menu away. The card is right about where they are each time.
        [UnityTest]
        public IEnumerator WhateverTheUserDoes_TheCardShowsWhereTheyAre()
        {
            yield return SelectHand();
            yield return Press("set-start");
            // The goal, without having moved: still "move the hand".
            yield return Press("set-goal");
            Assert.IsTrue(moveIt.HasGoal);
            Assert.AreEqual(GuideStep.MoveHand, guide.Step, "Start and goal are in one place.");

            yield return MoveHand(new Vector3(0f, -0.12f, 0.15f));
            // A press on empty space clears the selection.
            selection.ClearSelection();
            yield return null;
            Assert.AreEqual(GuideStep.SelectHand, guide.Step);
            Assert.AreEqual("STEP 4 OF 5", Card.Counter, "Selecting the hand again is part of setting the goal.");
            Assert.AreSame(Handle, Pointer.WorldTarget);

            yield return SelectHand();
            Assert.AreEqual(GuideStep.SetGoal, guide.Step);

            // The menu put away: the pointer goes to the tab that brings it back.
            ui.TierTwo.MinimiseButton.onClick.Invoke();
            yield return null;
            yield return null;
            Assert.AreEqual(GuideStep.ShowMenu, guide.Step);
            Assert.AreEqual("STEP 4 OF 5", Card.Counter);
            Assert.AreSame(ui.TierTwo.RestoreButton, Pointer.Button);
            ui.TierTwo.RestoreButton.onClick.Invoke();
            yield return null;
            yield return null;
            Assert.AreEqual(GuideStep.SetGoal, guide.Step);
            Assert.AreSame(ui.TierTwo.ButtonFor("set-goal"), Pointer.Button, "The frame is on the new menu's button.");

            // The planner finds no way: the hand goes somewhere else.
            yield return Press("set-goal");
            planError = MoveItErrorCodesMsg.PLANNING_FAILED;
            yield return Press("plan");
            yield return null;
            Assert.AreEqual(GuideStep.MoveHand, guide.Step);
            Assert.AreEqual("Try another place", Card.Title);
            StringAssert.Contains("no way", Card.Note);
            planError = null;
            yield return MoveHand(new Vector3(0f, 0f, 0.12f));
            Assert.AreEqual(GuideStep.SetGoal, guide.Step);
            yield return Press("set-goal");
            Assert.AreEqual(GuideStep.Plan, guide.Step);
            Assert.IsEmpty(Card.Note, "A new goal: the failure is forgotten.");
        }

        // After a while on one step the card explains again, and then says whom to ask. The
        // guide's clock is the test's here: how long a frame takes on this machine has no say.
        [UnityTest]
        public IEnumerator AUserWhoIsStuck_GetsAHint_ThenIsToldWhomToAsk()
        {
            float now = 1000f;
            guide.Clock = () => now;

            // The clock is the step's own: it starts when the step does.
            yield return SelectHand();
            Assert.AreEqual(GuideStep.SetStart, guide.Step);
            Assert.IsEmpty(Card.Note);
            now += guide.HintSeconds - 1f;
            yield return null;
            Assert.IsEmpty(Card.Note, "Not yet.");

            now += 2f;
            yield return null;
            Assert.IsNotEmpty(Card.Note, "A second explanation.");
            Assert.AreNotEqual(GuideSteps.HelpLine, Card.Note);
            StringAssert.Contains("the button", Card.Note);

            now = 1000f + guide.HelpSeconds + 1f;
            yield return null;
            Assert.AreEqual(GuideSteps.HelpLine, Card.Note);

            // The next step starts without either.
            yield return Press("set-start");
            Assert.AreEqual(GuideStep.MoveHand, guide.Step);
            Assert.IsEmpty(Card.Note);
        }

        // While the ROS side is out of reach the card says so, once the absence has lasted,
        // and stops saying it when the connection is back.
        [UnityTest]
        public IEnumerator WithTheRosSideAway_TheCardSaysSo_OnceItHasLasted()
        {
            float now = 1000f;
            guide.Clock = () => now;
            yield return null;
            Assert.IsEmpty(Card.Note);

            bus.HasConnectionThread = false;
            yield return null;
            now += 1f;
            yield return null;
            Assert.IsEmpty(Card.Note, "A hiccup is not an absence.");
            now += 10f;
            yield return null;
            Assert.AreEqual(GuideSteps.OfflineNotice, Card.Note);

            bus.HasConnectionThread = true;
            yield return null;
            yield return null;
            Assert.IsEmpty(Card.Note);
        }

        [UnityTest]
        public IEnumerator Restart_SendsTheRobotBack_AndLoadsTheSceneAgain()
        {
            int reloads = 0;
            guide.ReloadScene = () => reloads++;
            yield return PlanAMotion();
            // The person ran the plan as well: the ROS robot is at the goal.
            yield return Press("execute");
            yield return RosRobotArrives();
            int requestsBefore = planRequests.Count;
            int plans = moveIt.Results.Count(r => r != null);
            double[] executedEnd = LastCommand.points[^1].positions;
            // The user has dragged the Unity robot somewhere since; the ROS robot is where the plan ended.
            yield return MoveHand(new Vector3(0f, 0.1f, 0f));

            Card.RestartButton.onClick.Invoke();
            yield return null;
            Assert.AreEqual(GuideStep.Restarting, guide.Step);
            Assert.AreEqual("Starting over", Card.Title);
            Assert.IsFalse(Card.RestartButton.interactable, "No second restart on top of the first.");
            Assert.IsNull(selection.Current);
            Assert.IsFalse(moveIt.HasStart || moveIt.HasGoal, "The start and the goal are gone.");

            // A plan from where the ROS robot is to the profile's initial pose, sent to the robot.
            yield return Until(() => bus.CountOn(CommandTopic) == 2, 3f, "the way back to be sent");
            Assert.AreEqual(requestsBefore + 1, planRequests.Count);
            MotionPlanRequestMsg request = planRequests[^1];
            string[] ready = ReadyNames;
            double[] values = ReadyPositions;
            for (int i = 0; i < ready.Length; i++)
            {
                JointConstraintMsg constraint = request.goal_constraints[0].joint_constraints.Single(c => c.joint_name == ready[i]);
                Assert.AreEqual(values[i], constraint.position, 1e-6, $"{ready[i]} goes to its ready position");
            }
            string[] executed = LastCommandBefore(1).joint_names;
            for (int i = 0; i < executed.Length; i++)
            {
                int at = System.Array.IndexOf(request.start_state.joint_state.name, executed[i]);
                Assert.AreEqual(executedEnd[i], request.start_state.joint_state.position[at], 1e-6,
                    $"The way back starts where the ROS robot is ({executed[i]}), not where the Unity robot was left.");
            }
            Assert.AreEqual(0, reloads, "The scene waits for the robot.");

            yield return RosRobotArrives();
            yield return Until(() => reloads == 1, 3f, "the scene to be loaded again");
            Assert.AreEqual(plans, moveIt.Results.Count(r => r != null), "The way back is not one of the user's plans.");
        }

        // Half-way through, one press on Restart only asks for another; the second restarts.
        [UnityTest]
        public IEnumerator MidTour_RestartAsksForASecondPress()
        {
            int reloads = 0;
            guide.ReloadScene = () => reloads++;
            yield return SelectHand();
            yield return Press("set-start");
            Assert.IsTrue(Card.ConfirmRestart);

            Card.RestartButton.onClick.Invoke();
            yield return null;
            Assert.AreNotEqual(GuideStep.Restarting, guide.Step, "One press does not restart.");
            Assert.AreEqual(GuideCard.ConfirmLabel, Card.RestartButton.GetComponentInChildren<TMPro.TextMeshProUGUI>().text);
            Assert.IsTrue(moveIt.HasStart, "Nothing was thrown away.");

            Card.RestartButton.onClick.Invoke();
            // The robot is at its ready pose already: nothing is sent, the scene is loaded again.
            yield return Until(() => reloads == 1, 3f, "the scene to be loaded again");
            Assert.AreEqual(0, bus.CountOn(CommandTopic));
        }

        [UnityTest]
        public IEnumerator WithoutRos_ARestartStillLoadsTheSceneAgain()
        {
            int reloads = 0;
            guide.ReloadScene = () => reloads++;
            bus.HasConnectionThread = false;
            Card.RestartButton.onClick.Invoke();
            yield return Until(() => reloads == 1, 3f, "the scene to be loaded again");
            Assert.AreEqual(0, bus.CountOn(CommandTopic));
        }

        [UnityTest]
        public IEnumerator SwitchedOffInSettings_TheGuideIsGone_AndTheAppWorksAsBefore()
        {
            yield return SelectHand();
            Assert.IsTrue(Pointer.IsPointing);

            ui.SummonTab(SettingsTab.TabId);
            yield return null;
            Button toggle = ui.TierThree.Canvas.GetComponentsInChildren<Button>(false).FirstOrDefault(b => b.name == "guide");
            Assert.IsNotNull(toggle, "The Settings tab has the guide's switch.");
            Assert.AreEqual("Guide: on", toggle.GetComponentInChildren<TMPro.TextMeshProUGUI>().text);
            toggle.onClick.Invoke();
            yield return null;
            yield return null;

            Assert.IsFalse(guide.ShowGuide);
            Assert.IsFalse(Card.gameObject.activeInHierarchy, "No card.");
            Assert.IsNull(Pointer.Frame, "No frame left on the menu.");
            Assert.IsFalse(Pointer.gameObject.activeInHierarchy);
            Assert.IsTrue(settings.Has(DemoGuide.EnabledKey), "The choice is kept for the next session.");
            Assert.IsFalse(UserSettings.GetBool(DemoGuide.EnabledKey, true));

            // The app is as it was without a guide.
            yield return Press("set-start");
            Assert.IsTrue(moveIt.HasStart);

            guide.ShowGuide = true;
            yield return null;
            yield return null;
            Assert.IsTrue(Card.gameObject.activeInHierarchy);
            Assert.AreEqual(GuideStep.MoveHand, guide.Step, "Switched on again, it is where the user is.");
        }

        // In a headset the guide puts the user in front of the robot (the rig starts across the
        // room). Without a headset it leaves the view to the desktop controls; the move itself
        // is the same either way, so it is made here by hand.
        [UnityTest]
        public IEnumerator TheUser_IsPutInFrontOfTheRobot_FacingIt()
        {
            var rig = Find<Unity.XR.CoreUtils.XROrigin>();
            Assert.IsNotNull(rig, "The reference scene has an XR rig.");
            Find<Erupt.Interaction.Backends.DesktopControls>().enabled = false;
            // The rig's camera where a standing user's head is, looking where the rig looks.
            cam.transform.SetPositionAndRotation(rig.transform.position + Vector3.up * 1.6f, rig.transform.rotation);
            yield return null;
            Vector3 robotAt = robot.transform.position;
            float before = Vector3.ProjectOnPlane(cam.transform.position - robotAt, Vector3.up).magnitude;
            Assert.Greater(before, 2.5f, "The rig starts across the room from the robot.");

            Assert.IsTrue(guide.PlaceUserInFrontOfRobot());

            Vector3 flat = Vector3.ProjectOnPlane(cam.transform.position - robotAt, Vector3.up);
            Assert.AreEqual(1.25f, flat.magnitude, 0.02f, "The head is at the guide's distance from the robot.");
            Assert.AreEqual(1.6f, cam.transform.position.y - rig.transform.position.y, 1e-3f, "At the height it was.");
            Assert.Greater(Vector3.Dot(Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up).normalized, -flat.normalized), 0.99f, "Looking at the robot.");
            Assert.AreEqual(0f, rig.transform.position.y, 1e-3f, "The rig stays on the floor.");
            yield return null;
        }

        private RosMessageTypes.Trajectory.JointTrajectoryMsg LastCommandBefore(int index) =>
            bus.PublishedOn(CommandTopic).OfType<RosMessageTypes.Trajectory.JointTrajectoryMsg>().ElementAt(index - 1);
    }

    /// <summary>A user who switched the guide off in an earlier session does not get it back.</summary>
    public class DemoGuideRememberedChoiceTests : GuideSceneFixture
    {
        protected override void SeedSettings(MemoryUserSettingsStore store) => store.SetFloat(DemoGuide.EnabledKey, 0f);

        [UnityTest]
        public IEnumerator TheGuide_StaysOff_ForAUserWhoSwitchedItOff()
        {
            yield return null;
            Assert.IsFalse(guide.ShowGuide);
            Assert.IsNotNull(guide.Card, "It is still there to be switched on.");
            Assert.IsFalse(guide.Card.gameObject.activeInHierarchy);
            CollectionAssert.Contains(ui.Settings.Sections.ToArray(), DemoGuide.SettingsSection);
        }
    }
}
#endif
