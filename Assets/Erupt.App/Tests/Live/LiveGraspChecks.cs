using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.Grasp;
using Erupt.Plugins.MoveIt;
using Erupt.Robot;

namespace Erupt.App.Live.Tests
{
    /// <summary>Grasps: asked from a robot's grasp generator, shown, chosen and reached, against the real stack.</summary>
    public abstract partial class LiveSceneFixture
    {
        /// <summary>
        /// The grasp flow on one robot: a box is added in front of it, <b>Grasps</b> on the box's
        /// menu brings grasps from the robot's ROS side, <b>Reach Grasp</b> poses the robot at
        /// the chosen one. The check of the frames between the two sides: after reaching, the
        /// robot's end-effector link stands where the ROS side said the grasp puts it, and the
        /// translucent gripper shown at the grasp coincides with the robot's own gripper.
        /// </summary>
        /// <remarks>
        /// Needs the ROS side started with a grasp generator (<c>GRASP=true</c>, and a grasp
        /// server: GraspGenX, or <c>FAKE_GRASPS=true</c> for the stand-in). Without one the
        /// test is ignored: a stack without grasps is not a fault of the app.
        /// </remarks>
        protected static IEnumerator AssertGraspsAreShownAndReached(RobotInstance robot, IReadOnlyList<RobotInstance> others)
        {
            Assert.IsNotNull(Grasps, "The grasp plugin is registered.");
            GraspSession session = Grasps.SessionFor(robot);
            Assert.IsNotNull(session, $"The grasp plugin serves '{robot.Id}'.");

            bool silent = false;
            yield return LiveRos.Until(() => session.GeneratorPresent, 8f, t => silent = t);
            if (silent)
                Assert.Ignore($"The ROS side of '{robot.Id}' runs no grasp generator. Start it with GRASP=true and a grasp server " +
                              "(FAKE_GRASPS=true for the stand-in) to run this test.");
            yield return LiveRos.Until(() => session.GeneratorReady, 10f,
                $"the grasp generator of '{robot.Id}' to be ready ({session.Status?.message})");

            yield return SyncFromRos(robot);
            Context.Robots.SetActive(robot);
            Transform frame = robot.PlanningFrame;
            // An upright box the gripper can hold, in front of the robot and clear of everything.
            GameObject box = AddShape(PrimitiveType.Cube, frame, new Vector3(0.45f, -0.12f, 0.35f), Quaternion.identity,
                                      new Vector3(0.04f, 0.12f, 0.04f));
            string id = IdOf(box);
            yield return AssertInPlanningScene(robot, box, id);
            ISelectable selectable = box.GetComponent<ISelectable>();

            var before = new Dictionary<string, float[]>();
            foreach (RobotInstance other in others) before[other.Id] = other.Model.GetJointStatePositions();
            float[] start = robot.Model.GetJointStatePositions();

            int refusalsBefore = Refusals.Count;
            Grasps.NumberOfGrasps = 12;
            Assert.IsFalse(Press(selectable, GraspPlugin.GraspsVerb).IsRefused, "The Grasps verb is pressable.");
            yield return LiveRos.Until(() => Grasps.Current != null || Refusals.Count > refusalsBefore, 90f,
                $"the grasps of '{id}' from the ROS side of '{robot.Id}'");
            Assert.IsNotNull(Grasps.Current, "No grasps came: " + string.Join("; ", Refusals.Skip(refusalsBefore).Select(r => r.Reason)));

            GraspSet set = Grasps.Current;
            Assert.AreSame(robot, set.Robot);
            Assert.AreSame(box, set.Object);
            Assert.Greater(set.Count, 0);
            Assert.LessOrEqual(set.Count, 12);
            Assert.AreEqual(set.Count, Grasps.Widget.Outlines.Count, "One outline per grasp.");
            Assert.Greater(set.ReachableCount, 0,
                "No grasp is reachable: " + string.Join("; ", set.Grasps.Select(g => g.Reason).Distinct()));
            Assert.Greater(set.Width, 0.02f);
            Assert.Greater(set.Depth, 0.02f);
            foreach (GraspCandidate grasp in set.Grasps)
                Assert.Less(Vector3.Distance(GraspPoses.Fingertips(grasp.Grasp, set.Depth), box.transform.position), 0.12f,
                            "A grasp of the box has its fingertips at the box (the planning frame and the axes agree).");

            GraspCandidate chosen = set.Chosen;
            Assert.IsTrue(chosen.Reachable, "The first grasp offered is a reachable one.");
            Assert.IsFalse(Press(selectable, GraspPlugin.ReachVerb).IsRefused, "The Reach Grasp verb is pressable.");
            yield return null;
            Assert.IsEmpty(Refusals.Skip(refusalsBefore).Select(r => r.Reason).ToList(), "Reaching a reachable grasp raises no refusal.");

            // The robot in the scene is where the ROS side's joint state puts it, and that is where the grasp is.
            Transform link = robot.Model.FindLinkTransform(robot.Profile.endEffectorLink);
            Assert.Less(Vector3.Distance(link.position, chosen.Link.position), 0.003f,
                        $"The end-effector link of '{robot.Id}' stands where the grasp puts it (position).");
            Assert.Less(Quaternion.Angle(link.rotation, chosen.Link.rotation), 1f,
                        $"The end-effector link of '{robot.Id}' stands where the grasp puts it (orientation).");
            GripperSpec gripper = robot.Profile.gripper;
            Assert.IsTrue(robot.Model.TryGetJointAngle(gripper.driverJoint, out float opening));
            Assert.AreEqual(gripper.open, opening, 2e-3f, "The gripper goes there open.");

            // The translucent gripper at the grasp is the robot's gripper at the grasp.
            GameObject copy = Grasps.Widget.Gripper;
            Assert.IsNotNull(copy, $"'{robot.Id}' has a ghost prefab, so its gripper is shown at the chosen grasp.");
            Transform copied = copy.transform.GetChild(0);
            Assert.IsTrue(robot.Model.TryFindLinkTransform(copied.name, out Transform own), $"The copy is cut at a link of the robot ('{copied.name}').");
            Assert.Less(Vector3.Distance(copied.position, own.position), 0.003f, "The gripper copy coincides with the robot's gripper (position).");
            Assert.Less(Quaternion.Angle(copied.rotation, own.rotation), 1f, "The gripper copy coincides with the robot's gripper (orientation).");
            yield return null;
            Assert.IsFalse(copy.activeSelf, "With the robot's own gripper at the grasp, the copy is not drawn over it.");

            // Only this robot moved, and undo puts it back.
            foreach (RobotInstance other in others)
                CollectionAssert.AreEqual(before[other.Id], other.Model.GetJointStatePositions(), $"Reaching a grasp with '{robot.Id}' moved '{other.Id}'.");
            Assert.IsTrue(Context.Undo.Undo(), "Reaching a grasp can be undone.");
            yield return null;
            float[] back = robot.Model.GetJointStatePositions();
            for (int i = 0; i < start.Length; i++) Assert.AreEqual(start[i], back[i], 1e-3f, "Undo puts the robot back.");

            // The grasps go with the selection.
            Context.Selection.ClearSelection();
            Assert.IsNull(Grasps.Current);
            DeleteWithVerb(box);
            yield return AssertNotInPlanningScene(robot, id);
            AssertNoExceptions();
        }

        /// <summary>
        /// A motion planned from a pose to a grasp, as the user does it: Set Start where the robot
        /// is, Grasps on a box, Reach Grasp, then Set Goal and Plan on the end effector. When
        /// MoveIt does not plan to a grasp, the next reachable one is tried, as the user would;
        /// the grasps are still there for that.
        /// </summary>
        protected static IEnumerator AssertPlanFromAPoseToAGrasp(RobotInstance robot, int attempts = 5)
        {
            Assert.IsNotNull(Grasps, "The grasp plugin is registered.");
            GraspSession grasps = Grasps.SessionFor(robot);
            bool silent = false;
            yield return LiveRos.Until(() => grasps.GeneratorPresent, 8f, t => silent = t);
            if (silent) Assert.Ignore($"The ROS side of '{robot.Id}' runs no grasp generator.");
            yield return LiveRos.Until(() => grasps.GeneratorReady, 10f, $"the grasp generator of '{robot.Id}' to be ready");

            MoveItRobotSession session = MoveIt.SessionFor(robot);
            Assert.IsNotNull(session, $"MoveIt serves '{robot.Id}'.");
            yield return MoveRosRobotTo(robot, robot.Profile.initialPose);
            session.StopPreview();
            yield return SyncFromRos(robot);
            Context.Robots.SetActive(robot);
            ISelectable endEffector = EndEffectorOf(robot);
            Assert.IsFalse(Press(endEffector, "set-start").IsRefused);
            Dictionary<string, float> start = UnityJoints(robot);

            GameObject box = AddShape(PrimitiveType.Cube, robot.PlanningFrame, new Vector3(0.45f, -0.12f, 0.35f), Quaternion.identity,
                                      new Vector3(0.04f, 0.12f, 0.04f));
            string id = IdOf(box);
            yield return AssertInPlanningScene(robot, box, id);
            ISelectable selectable = box.GetComponent<ISelectable>();

            int refusalsBefore = Refusals.Count;
            Grasps.NumberOfGrasps = 12;
            Assert.IsFalse(Press(selectable, GraspPlugin.GraspsVerb).IsRefused);
            yield return LiveRos.Until(() => Grasps.Current != null || Refusals.Count > refusalsBefore, 90f, $"the grasps of '{id}'");
            Assert.IsNotNull(Grasps.Current, "No grasps came: " + string.Join("; ", Refusals.Skip(refusalsBefore).Select(r => r.Reason)));
            GraspSet set = Grasps.Current;
            Assert.Greater(set.ReachableCount, 0, "No grasp is reachable.");

            var failures = new List<string>();
            PlanResult plan = null;
            GraspCandidate planned = null;
            for (int index = 0; index < set.Count && failures.Count < attempts && plan == null; index++)
            {
                if (!set.Grasps[index].Reachable) continue;
                // Back to the object for this grasp: its grasps are still on show.
                Context.Selection.Select(selectable);
                Assert.AreSame(set, Grasps.Current, "The grasps stay while the robot is worked with.");
                Assert.IsTrue(Grasps.Choose(index));
                Assert.IsFalse(Press(selectable, GraspPlugin.ReachVerb).IsRefused);
                yield return null;
                Assert.IsFalse(Press(endEffector, "set-goal").IsRefused);
                Assert.IsTrue(session.HasStart && session.HasGoal, "Start and goal are captured.");

                var outcome = new PlanOutcome();
                yield return PressPlan(robot, outcome);
                if (outcome.Result != null)
                {
                    plan = outcome.Result;
                    planned = set.Grasps[index];
                }
                else failures.Add($"grasp {index + 1} (score {set.Grasps[index].Score:0.00}): {outcome.Failure}");
            }
            Debug.Log($"[grasp-plan] robot '{robot.Id}': {set.Count} grasps, {set.ReachableCount} reachable; " +
                      (plan != null ? $"planned to one after {failures.Count} that did not plan" : "none planned") +
                      (failures.Count > 0 ? ". Not planned: " + string.Join(" | ", failures) : ""));
            Assert.IsNotNull(plan, $"MoveIt planned to none of the first {failures.Count} reachable grasps: " + string.Join(" | ", failures));

            // The plan starts where the start was set and ends in the joint pose of the grasp.
            Assert.IsTrue(plan.HasTrajectory);
            Assert.IsFalse(plan.HasLimitViolations, JointLimitViolation.Describe(plan.LimitViolations));
            string[] names = plan.Trajectory.joint_names;
            string[] rosNames = robot.Names.ToRos(names);
            double[] first = plan.Trajectory.points[0].positions, last = plan.Trajectory.points[^1].positions;
            for (int i = 0; i < names.Length; i++)
            {
                Assert.AreEqual(start[rosNames[i]], first[i], 0.02, $"Trajectory start, {names[i]}");
                int joint = System.Array.IndexOf(planned.Joints, names[i]);
                if (joint >= 0)
                    Assert.AreEqual(planned.Positions[joint], last[i], session.Client.Settings.goalTolerance + 2e-3, $"Trajectory end, {names[i]}");
            }

            session.StopPreview();
            Context.Selection.ClearSelection();
            Assert.IsNull(Grasps.Current, "Clearing the selection puts the grasps away.");
            DeleteWithVerb(box);
            yield return AssertNotInPlanningScene(robot, id);
            AssertNoExceptions();
        }
    }
}
