using NUnit.Framework;
using UnityEngine;
using Erupt.Interaction;
using Erupt.Ros;
using Erupt.Ros.Tests;

namespace Erupt.Robot.Tests
{
    /// <summary>
    /// <see cref="JointPoseCommand"/>: the robot in the scene put in a joint pose as one step
    /// of the undo history, under a name of the caller's, with what the limits did to it.
    /// </summary>
    public class JointPoseCommandTests
    {
        private RobotRegistry robots;
        private RobotInstance robot;
        private FakeRobotModel model;

        [SetUp]
        public void SetUp()
        {
            model = new FakeRobotModel("j1", "j2").WithGripper("finger");
            robots = FakeRobots.Single(new FakeRosBus(), model);
            robot = robots.All[0];
            model.ApplyJointState(new[] { "j1", "j2", "finger" }, new[] { 0.1, 0.2, 0.0 });
            model.Applied.Clear();
        }

        [TearDown]
        public void TearDown() => FakeRobots.DestroyAll(robots);

        [Test]
        public void ItPosesTheNamedJoints_LeavesTheOthers_AndUndoPutsEveryJointBack()
        {
            var undo = new UndoStack();
            var command = new JointPoseCommand(robot, new[] { "j2", "finger" }, new[] { -0.5, 0.04 }, "Reach grasp of cube");

            undo.Do(command);

            CollectionAssert.AreEqual(new[] { 0.1f, -0.5f, 0.04f }, model.GetJointStatePositions());
            Assert.AreEqual(1, model.ControlTakenCount, "A mirror of the ROS robot's joint states has to let go.");
            Assert.AreEqual("Reach grasp of cube", undo.NextUndoLabel);
            Assert.IsTrue(command.Report.IsClean);

            undo.Undo();
            CollectionAssert.AreEqual(new[] { 0.1f, 0.2f, 0f }, model.GetJointStatePositions());
            undo.Redo();
            CollectionAssert.AreEqual(new[] { 0.1f, -0.5f, 0.04f }, model.GetJointStatePositions());
        }

        [Test]
        public void TheReport_SaysWhichJointTheLimitsHeldBack_AndWhichNamesTheRobotDoesNotHave()
        {
            model.WithLimits(new JointLimit("j1", JointKind.Revolute, -1f, 1f));
            var command = new JointPoseCommand(robot, new[] { "j1", "elbow" }, new[] { 2.0, 0.3 }, "Pose");

            command.Execute();

            Assert.AreEqual(1f, model.GetJointStatePositions()[0], 1e-6f);
            Assert.IsTrue(command.Report.WasClamped("j1"));
            CollectionAssert.AreEqual(new[] { "elbow" }, command.Report.Unknown);
        }

        [Test]
        public void ResetPose_IsAJointPoseCommandUnderItsOwnName()
        {
            JointPoseCommand command = new ResetPoseCommand(robot, new[] { "j1" }, new[] { 0.0 });
            Assert.AreEqual("Reset pose of robot", command.Label);
            command.Execute();
            Assert.AreEqual(0f, model.GetJointStatePositions()[0]);
        }

        [Test]
        public void OnePositionForEveryJoint()
        {
            Assert.Throws<System.ArgumentException>(() => new JointPoseCommand(robot, new[] { "j1", "j2" }, new[] { 0.0 }, "Pose"));
            Assert.Throws<System.ArgumentNullException>(() => new JointPoseCommand(null, new[] { "j1" }, new[] { 0.0 }, "Pose"));
        }

        [Test]
        public void LinkRotations_ConvertBothWays()
        {
            Quaternion link = Quaternion.Euler(20f, -35f, 110f);
            Quaternion world = RosUnityConversion.LinkToWorldConvention(link);
            Assert.Less(Quaternion.Angle(link, RosUnityConversion.WorldConventionToLink(world)), 1e-3f);
            // The two layouts are a quarter turn about the vertical apart.
            Assert.AreEqual(90f, Quaternion.Angle(link, world), 1e-3f);
            Assert.Less(Vector3.Angle(link * Vector3.up, world * Vector3.up), 1e-3f);
        }
    }
}
