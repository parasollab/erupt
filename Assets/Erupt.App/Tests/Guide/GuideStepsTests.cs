using NUnit.Framework;
using Erupt.Interaction;

namespace Erupt.App.Guide.Tests
{
    /// <summary>
    /// The guide's tour as a function of the app's state: which step each state amounts to,
    /// whatever order the user did things in, and what the card says for it.
    /// </summary>
    public class GuideStepsTests
    {
        private static GuideSignals Fresh => new GuideSignals { Available = true };

        private static GuideSignals With(System.Action<Box> set)
        {
            var box = new Box { S = Fresh };
            set(box);
            return box.S;
        }

        private sealed class Box { public GuideSignals S; }

        [Test]
        public void TheTour_InTheOrderTheCardAsksFor()
        {
            GuideSignals s = Fresh;
            Assert.AreEqual(GuideStep.SelectHand, GuideSteps.Resolve(s));
            s.HandSelected = true;
            Assert.AreEqual(GuideStep.SetStart, GuideSteps.Resolve(s));
            s.HasStart = true;
            Assert.AreEqual(GuideStep.MoveHand, GuideSteps.Resolve(s));
            s.HandMoved = true;
            Assert.AreEqual(GuideStep.SetGoal, GuideSteps.Resolve(s));
            s.HasGoal = s.GoalDiffers = true;
            Assert.AreEqual(GuideStep.Plan, GuideSteps.Resolve(s));
            s.Planning = true;
            Assert.AreEqual(GuideStep.Planning, GuideSteps.Resolve(s));
            // The plan is there: the tour is over, whatever is selected. Running the plan is
            // not part of it.
            s.Planning = false;
            s.HasPlan = true;
            Assert.AreEqual(GuideStep.Done, GuideSteps.Resolve(s));
            s.HandSelected = false;
            Assert.AreEqual(GuideStep.Done, GuideSteps.Resolve(s));
            s.MenuMinimised = true;
            Assert.AreEqual(GuideStep.Done, GuideSteps.Resolve(s), "No button is asked for any more, so no menu has to come back.");
        }

        // The card's last word asks for nothing: no control, nothing pointed at, and no mention
        // of starting over (that is for whoever runs the demonstration).
        [Test]
        public void Done_AsksForNothing()
        {
            GuideSignals s = With(b => { b.S.HasStart = b.S.HasGoal = b.S.GoalDiffers = b.S.HasPlan = true; });
            GuideText text = GuideSteps.Describe(GuideStep.Done, s, Modality.Controller);
            Assert.AreEqual("Done", text.Title);
            Assert.AreEqual(GuideSteps.Count, text.Number);
            Assert.IsNull(text.Key);
            Assert.IsNull(text.Hint);
            Assert.AreEqual(GuideTarget.None, text.Target);
            Assert.IsTrue(text.Waiting, "No hint and no help line either.");
            StringAssert.DoesNotContain("estart", text.Body);
            StringAssert.DoesNotContain("xecute", text.Body);
        }

        // After the tour the user goes on by themselves: a new start or a new goal makes the
        // plan an old one, and the card is with them again.
        [Test]
        public void AfterDone_ANewGoal_TakesTheTourUpAgain()
        {
            GuideSignals s = With(b => { b.S.HandSelected = b.S.HasStart = b.S.HasGoal = b.S.GoalDiffers = true; });
            // HasPlan is false: the plan there is was made for another goal.
            Assert.AreEqual(GuideStep.Plan, GuideSteps.Resolve(s));
        }

        [Test]
        public void TheNumberedSteps_CountFromOneToFive()
        {
            GuideSignals s = Fresh;
            Assert.AreEqual(1, GuideSteps.NumberOf(GuideStep.SelectHand, s));
            Assert.AreEqual(2, GuideSteps.NumberOf(GuideStep.SetStart, s));
            Assert.AreEqual(3, GuideSteps.NumberOf(GuideStep.MoveHand, s));
            Assert.AreEqual(4, GuideSteps.NumberOf(GuideStep.SetGoal, s));
            Assert.AreEqual(5, GuideSteps.NumberOf(GuideStep.Plan, s));
            Assert.AreEqual(5, GuideSteps.NumberOf(GuideStep.Planning, s));
            Assert.AreEqual(5, GuideSteps.Count);
            Assert.AreEqual(GuideSteps.Count, GuideSteps.NumberOf(GuideStep.Done, s));
            Assert.AreEqual(0, GuideSteps.NumberOf(GuideStep.Restarting, s));
        }

        // The user let go of the selection half-way (a press on empty space clears it): the
        // card asks for the hand again, as part of the step its menu is needed for.
        [Test]
        public void ALostSelection_IsAskedForAgain_AsPartOfTheStepItServes()
        {
            GuideSignals s = With(b => { b.S.HasStart = true; b.S.HandMoved = true; });
            Assert.AreEqual(GuideStep.SelectHand, GuideSteps.Resolve(s));
            Assert.AreEqual(4, GuideSteps.NumberOf(GuideStep.SelectHand, s), "Selecting the hand again serves Set Goal.");

            s.HasGoal = s.GoalDiffers = true;
            Assert.AreEqual(GuideStep.SelectHand, GuideSteps.Resolve(s));
            Assert.AreEqual(5, GuideSteps.NumberOf(GuideStep.SelectHand, s), "... and then Plan.");

            // The first time round it is step 1, and the card says what the tour is about.
            StringAssert.Contains("plan a motion", GuideSteps.Describe(GuideStep.SelectHand, Fresh, Modality.Controller).Body);
            StringAssert.Contains("menu", GuideSteps.Describe(GuideStep.SelectHand, s, Modality.Controller).Body);
        }

        // Moving the hand needs neither the selection nor the menu, so it is asked for first.
        [Test]
        public void MovingTheHand_ComesBeforeSelectingIt()
        {
            GuideSignals s = With(b => b.S.HasStart = true);
            Assert.AreEqual(GuideStep.MoveHand, GuideSteps.Resolve(s), "Not selected, and still: move the hand.");
            s.MenuMinimised = true;
            Assert.AreEqual(GuideStep.MoveHand, GuideSteps.Resolve(s));
        }

        // Things done in another order: the goal before the start, or both in the same place.
        [Test]
        public void AGoalWhereTheStartIs_IsNoGoalYet()
        {
            GuideSignals s = With(b => { b.S.HandSelected = true; b.S.HasGoal = true; });
            Assert.AreEqual(GuideStep.SetStart, GuideSteps.Resolve(s), "A goal alone: the start is still missing.");

            s.HasStart = true;   // set where the goal is
            Assert.IsFalse(s.GoalUsable);
            Assert.AreEqual(GuideStep.MoveHand, GuideSteps.Resolve(s), "Start and goal in one place: the hand has to go somewhere.");
            s.HandMoved = true;
            Assert.AreEqual(GuideStep.SetGoal, GuideSteps.Resolve(s));
            s.GoalDiffers = true;
            Assert.AreEqual(GuideStep.Plan, GuideSteps.Resolve(s));
        }

        [Test]
        public void AFailedPlan_SendsTheHandSomewhereElse()
        {
            GuideSignals s = With(b => { b.S.HandSelected = true; b.S.HasStart = b.S.HasGoal = b.S.GoalDiffers = true; b.S.PlanFailed = true; });
            Assert.AreEqual(GuideStep.MoveHand, GuideSteps.Resolve(s));
            GuideText text = GuideSteps.Describe(GuideStep.MoveHand, s, Modality.Controller);
            Assert.AreEqual("Try another place", text.Title);
            StringAssert.Contains("no way", text.Notice);

            s.HandMoved = true;
            Assert.AreEqual(GuideStep.SetGoal, GuideSteps.Resolve(s), "Moved: the goal is set again, which clears the failure.");
        }

        // A menu the user put away is brought back before the card asks for one of its buttons.
        [Test]
        public void AMenuThatWasPutAway_IsBroughtBackFirst()
        {
            GuideSignals s = With(b => { b.S.HandSelected = true; b.S.MenuMinimised = true; });
            Assert.AreEqual(GuideStep.ShowMenu, GuideSteps.Resolve(s));
            Assert.AreEqual(2, GuideSteps.NumberOf(GuideStep.ShowMenu, s), "It serves Set Start.");
            Assert.AreEqual(GuideTarget.MenuTab, GuideSteps.Describe(GuideStep.ShowMenu, s, Modality.Controller).Target);

            s.HasStart = s.HandMoved = true;
            Assert.AreEqual(4, GuideSteps.NumberOf(GuideSteps.Resolve(s), s));
            s.HasGoal = s.GoalDiffers = true;
            Assert.AreEqual(GuideStep.ShowMenu, GuideSteps.Resolve(s));
            Assert.AreEqual(5, GuideSteps.NumberOf(GuideSteps.Resolve(s), s));

            // Without a selection there is no menu to bring back.
            s = With(b => b.S.MenuMinimised = true);
            Assert.AreEqual(GuideStep.SelectHand, GuideSteps.Resolve(s));
        }

        [Test]
        public void WhatIsHappening_ComesBeforeWhatIsNext()
        {
            GuideSignals s = With(b => { b.S.HasStart = b.S.HasGoal = b.S.GoalDiffers = b.S.HasPlan = true; });
            s.Restarting = true;
            s.Planning = true;
            Assert.AreEqual(GuideStep.Restarting, GuideSteps.Resolve(s));
            s.Restarting = false;
            Assert.AreEqual(GuideStep.Planning, GuideSteps.Resolve(s), "A new plan is being asked for: the old one is not the last word.");
            Assert.AreEqual(GuideStep.Unavailable, GuideSteps.Resolve(default), "No robot, no guide.");
        }

        [Test]
        public void EveryStepThatAsksForSomething_SaysWhatWithAndPointsAtIt()
        {
            GuideSignals s = Fresh;
            foreach (GuideStep step in new[] { GuideStep.SelectHand, GuideStep.SetStart, GuideStep.MoveHand, GuideStep.SetGoal,
                                               GuideStep.Plan, GuideStep.ShowMenu })
            {
                GuideText text = GuideSteps.Describe(step, s, Modality.Controller);
                Assert.IsNotEmpty(text.Title, $"{step}");
                Assert.IsNotEmpty(text.Body, $"{step}");
                Assert.IsNotEmpty(text.Key, $"{step} names the control");
                Assert.IsNotEmpty(text.How, $"{step}");
                Assert.IsNotEmpty(text.Hint, $"{step} has a second explanation");
                Assert.AreNotEqual(GuideTarget.None, text.Target, $"{step} points at something");
                Assert.IsFalse(text.Waiting);
            }
            foreach (GuideStep step in new[] { GuideStep.Planning, GuideStep.Done, GuideStep.Restarting })
            {
                GuideText text = GuideSteps.Describe(step, s, Modality.Controller);
                Assert.IsTrue(text.Waiting, $"{step} asks for nothing");
                Assert.IsNull(text.Key);
                Assert.AreEqual(GuideTarget.None, text.Target);
            }
            Assert.AreEqual("set-start", GuideSteps.Describe(GuideStep.SetStart, s, Modality.Controller).Verb);
            Assert.AreEqual("set-goal", GuideSteps.Describe(GuideStep.SetGoal, s, Modality.Controller).Verb);
            Assert.AreEqual("plan", GuideSteps.Describe(GuideStep.Plan, s, Modality.Controller).Verb);
        }

        // The instructions name the control the user has: a trigger and a grip on a controller,
        // a pinch with tracked hands, the mouse buttons in the editor.
        [Test]
        public void TheWords_AreThoseOfTheInputInUse()
        {
            GuideSignals s = Fresh;
            Assert.AreEqual("TRIGGER", GuideSteps.Describe(GuideStep.SelectHand, s, Modality.Controller).Key);
            Assert.AreEqual("GRIP", GuideSteps.Describe(GuideStep.MoveHand, s, Modality.Controller).Key);
            Assert.AreEqual("PINCH", GuideSteps.Describe(GuideStep.SelectHand, s, Modality.Hand).Key);
            Assert.AreEqual("PINCH", GuideSteps.Describe(GuideStep.MoveHand, s, Modality.Hand).Key);
            Assert.AreEqual("LEFT CLICK", GuideSteps.Describe(GuideStep.SetStart, s, Modality.Mouse).Key);
            Assert.AreEqual("RIGHT BUTTON", GuideSteps.Describe(GuideStep.MoveHand, s, Modality.Mouse).Key);
            StringAssert.Contains("flashlight", GuideSteps.Describe(GuideStep.SelectHand, s, Modality.Controller).Hint);
        }

        [Test]
        public void WithoutTheRosSide_EveryStepSaysSo()
        {
            GuideSignals s = With(b => b.S.Offline = true);
            Assert.AreEqual(GuideSteps.OfflineNotice, GuideSteps.Describe(GuideStep.SelectHand, s, Modality.Controller).Notice);
            Assert.AreEqual(GuideSteps.OfflineNotice, GuideSteps.Describe(GuideStep.Plan, s, Modality.Controller).Notice);
            Assert.IsNull(GuideSteps.Describe(GuideStep.Done, s, Modality.Controller).Notice);
            Assert.IsNull(GuideSteps.Describe(GuideStep.Plan, Fresh, Modality.Controller).Notice);
        }

        // Where the guide puts the user: in front of the robot, on the side the rig starts on,
        // on the rig's floor, looking at the robot.
        [Test]
        public void TheUsersSpot_IsInFrontOfTheRobot_OnTheSideTheRigStartsOn()
        {
            var robot = new UnityEngine.Vector3(-4.35f, 0.94f, -0.61f);
            var rig = new UnityEngine.Vector3(-1f, 0f, 0f);
            UnityEngine.Pose spot = DemoGuide.UserSpot(robot, UnityEngine.Vector3.right, rig, 1.25f);

            Assert.AreEqual(0f, spot.position.y, 1e-6f, "On the rig's floor, not at the height of the counter the robot stands on.");
            var flat = new UnityEngine.Vector3(spot.position.x - robot.x, 0f, spot.position.z - robot.z);
            Assert.AreEqual(1.25f, flat.magnitude, 1e-4f);
            Assert.Greater(UnityEngine.Vector3.Dot(flat.normalized, new UnityEngine.Vector3(rig.x - robot.x, 0f, rig.z - robot.z).normalized), 0.999f,
                "On the line from the robot to where the rig starts.");
            Assert.Greater(UnityEngine.Vector3.Dot(spot.rotation * UnityEngine.Vector3.forward, -flat.normalized), 0.999f, "Looking at the robot.");

            // A rig that starts on top of the robot says nothing about a side: in front of the robot, then.
            spot = DemoGuide.UserSpot(robot, UnityEngine.Vector3.right, new UnityEngine.Vector3(robot.x, 0f, robot.z), 1f);
            Assert.AreEqual(robot.x + 1f, spot.position.x, 1e-4f);
            Assert.AreEqual(robot.z, spot.position.z, 1e-4f);
        }
    }
}
