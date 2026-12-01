using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Unity.Robotics.ROSTCPConnector;
using Erupt.App.Guide;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.MoveIt;
using Erupt.Robot;

namespace Erupt.App.Live.Tests
{
    // The reference scene's guide against the real stack: it follows a motion that MoveIt
    // really plans and the ROS robot really runs, and its restart really puts the robot back.
    public abstract partial class LiveSceneFixture
    {
        /// <summary>
        /// The guide's tour with a real planner behind it: every step follows from what MoveIt
        /// does, up to the plan. The plan is then run, and <b>Restart demo</b> pressed: the ROS
        /// robot is back at its profile's initial pose, the scene is loaded again on the same
        /// connection, what the user added has left the planning scene, and the guide starts
        /// over at its first step.
        /// </summary>
        protected IEnumerator AssertGuideFollowsAPlan_AndRestartPutsEverythingBack()
        {
            RobotInstance robot = Robots[0];
            string robotId = robot.Id;
            DemoGuide guide = Object.FindFirstObjectByType<DemoGuide>();
            Assert.IsNotNull(guide, "The scene has the guide.");
            MoveItRobotSession session = MoveIt.SessionFor(robot);
            yield return MoveRosRobotTo(robot, robot.Profile.initialPose);
            Context.Selection.ClearSelection();
            yield return LiveRos.Until(() => guide.Step == GuideStep.SelectHand, 10f, "the guide to be at its first step");
            Assert.IsTrue(guide.Card.gameObject.activeInHierarchy, "The card is showing.");
            Assert.IsEmpty(guide.Card.Note, "Connected, and nothing went wrong: the card has no notice.");

            ISelectable endEffector = EndEffectorOf(robot);
            Context.Selection.Select(endEffector);
            yield return LiveRos.Until(() => guide.Step == GuideStep.SetStart, 5f, "the guide to ask for Set Start");
            Assert.IsFalse(Press(endEffector, "set-start").IsRefused);
            yield return LiveRos.Until(() => guide.Step == GuideStep.MoveHand, 5f, "the guide to ask for the hand to be moved");
            yield return DragEndEffector(robot, robot.Model.EndEffector.position + RosOffset(robot, new Vector3(0.10f, 0.15f, -0.10f)));
            yield return LiveRos.Until(() => guide.Step == GuideStep.SetGoal, 5f, "the guide to ask for Set Goal");
            Assert.IsFalse(Press(endEffector, "set-goal").IsRefused);
            yield return LiveRos.Until(() => guide.Step == GuideStep.Plan, 5f, "the guide to ask for Plan");

            var outcome = new PlanOutcome();
            yield return PressPlan(robot, outcome);
            Assert.IsNull(outcome.Failure, $"MoveIt failed to plan for '{robot.Id}': {outcome.Failure}");
            yield return LiveRos.Until(() => guide.Step == GuideStep.Done, 5f, "the guide to see the plan: its tour ends there");
            Assert.IsFalse(guide.Pointer.IsPointing, "The card asks for nothing more.");
            Assert.IsEmpty(guide.Card.Note);

            // The tour does not run the plan. Someone does anyway, so that the restart has a
            // robot to bring back.
            TrajectorySelectable handle = MoveIt.Results.LastOrDefault(r => r != null && r.Result == outcome.Result);
            Assert.IsFalse(Press(handle, "execute").IsRefused);
            yield return LiveRos.Seconds(0.5f);
            yield return LiveRos.Until(() => !session.Client.IsFollowingExecution, 60f, $"'{robot.Id}' to run the plan");
            Assert.AreEqual(GuideStep.Done, guide.Step);

            // Something the user added on the way, and the robot dragged off where its ROS robot is.
            GameObject shape = AddShape(PrimitiveType.Sphere, robot.PlanningFrame, new Vector3(0.2f, -0.8f, 0.6f), Quaternion.identity, Vector3.one * 0.1f);
            string shapeId = IdOf(shape);
            yield return AssertInPlanningScene(robot, shape, shapeId);
            yield return DragEndEffector(robot, robot.Model.EndEffector.position + RosOffset(robot, new Vector3(-0.05f, -0.10f, 0.10f)));
            ROSConnection before = Connection;
            int exceptionsBefore = Exceptions.Count, errorsBefore = Errors.Count, refusalsBefore = Refusals.Count;

            guide.Card.RestartButton.onClick.Invoke();
            yield return LiveRos.Until(() => guide == null || guide.Step == GuideStep.Restarting, 5f, "the restart to begin");
            // The scene is loaded again once the robot is back: the guide of the old scene goes with it.
            yield return LiveRos.Until(() => guide == null, 90f, "the robot to get back and the scene to be loaded again");
            yield return null;
            yield return null;
            yield return Bind();
            Spawned.Clear();
            Assert.IsEmpty(Refusals.Skip(refusalsBefore).Select(r => r.Reason).ToList(), "The way back was planned and run without a refusal.");

            robot = Robot(robotId);
            yield return AssertConnected();
            Assert.AreSame(before, Connection, "The restarted scene uses the same connection.");
            Dictionary<string, double> ros = null;
            yield return RosJoints(robot, r => ros = r);
            foreach (JointValue joint in robot.Profile.InitialPose.joints)
                Assert.AreEqual(joint.value, ros[robot.Names.ToRos(joint.joint)], 0.01, $"After the restart the ROS robot's {joint.joint} is at its '{robot.Profile.initialPose}' position.");
            yield return AssertNotInPlanningScene(robot, shapeId, 15f);
            yield return AssertEveryPublisherIsInPlanningScene(robot);
            yield return AssertJointStatesMirrored(robot);

            DemoGuide again = Object.FindFirstObjectByType<DemoGuide>();
            Assert.IsNotNull(again, "The reloaded scene has its guide.");
            yield return LiveRos.Until(() => again.Step == GuideStep.SelectHand, 10f, "the guide to start over at its first step");
            Assert.IsFalse(MoveIt.HasStart || MoveIt.HasGoal, "No start and no goal are left.");
            Assert.IsEmpty(MoveIt.Results.Where(r => r != null).ToList(), "No plan is left.");
            yield return LiveRos.Seconds(1f);
            Assert.AreEqual(exceptionsBefore, Exceptions.Count, "The restart throws nothing:\n" + Join(Exceptions.Skip(exceptionsBefore)));
            List<string> errors = Errors.Skip(errorsBefore).Where(e => !IsHeadlessNoise(e)).ToList();
            Assert.IsEmpty(errors, "The restart logged errors:\n" + Join(errors));
        }
    }
}
