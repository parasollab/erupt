using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Erupt.Ros.Tests;

namespace Erupt.Robot.Tests
{
    /// <summary>
    /// <see cref="RobotGhosts.SpawnGripperGhost"/>: a copy of the robot's gripper alone, open,
    /// with no joints left in it, and where the end-effector link is in it.
    /// </summary>
    public class GripperGhostTests
    {
        private RobotRegistry robots;
        private readonly List<Object> made = new();

        [SetUp]
        public void SetUp() => robots = FakeRobots.Registry(new FakeRosBus());

        [TearDown]
        public void TearDown()
        {
            FakeRobots.DestroyAll(robots);
            foreach (Object o in made)
                if (o != null) Object.DestroyImmediate(o);
            made.Clear();
            foreach (GameObject left in Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (left != null && left.name.StartsWith("GripperGhost")) Object.DestroyImmediate(left);
        }

        private static GameObject Link(string name, Transform parent, Vector3 local, ArticulationJointType joint)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = local;
            var body = go.AddComponent<ArticulationBody>();
            body.useGravity = false;
            if (parent == null) body.immovable = true;
            else body.jointType = joint;
            GameObject visual = GameObject.CreatePrimitive(PrimitiveType.Cube);
            visual.name = name + " visual";
            visual.transform.SetParent(go.transform, false);
            visual.transform.localScale = 0.02f * Vector3.one;
            return go;
        }

        // base -> wrist (turns) -> flange -> hand -> two fingers that slide; the end effector is the flange.
        private RobotInstance Arm(bool withGripper = true)
        {
            GameObject source = Link("base", null, Vector3.zero, ArticulationJointType.FixedJoint);
            made.Add(source);
            GameObject wrist = Link("wrist", source.transform, new Vector3(0f, 0.3f, 0f), ArticulationJointType.RevoluteJoint);
            GameObject flange = Link("flange", wrist.transform, new Vector3(0f, 0.1f, 0f), ArticulationJointType.FixedJoint);
            GameObject hand = Link("hand", flange.transform, new Vector3(0f, 0.05f, 0f), ArticulationJointType.FixedJoint);
            Link("finger_left", hand.transform, new Vector3(0f, 0.06f, 0f), ArticulationJointType.PrismaticJoint);
            Link("finger_right", hand.transform, new Vector3(0f, 0.06f, 0f), ArticulationJointType.PrismaticJoint);
            source.SetActive(false);

            var profile = ScriptableObject.CreateInstance<RobotProfile>();
            made.Add(profile);
            profile.ghostPrefab = source;
            profile.endEffectorLink = "flange";
            var joints = new List<JointSpec>
            {
                new() { name = "turn", childLink = "wrist", kind = JointKind.Revolute, role = JointRole.Arm, urdfLower = -3f, urdfUpper = 3f }
            };
            if (withGripper)
            {
                joints.Add(new JointSpec { name = "slide_left", childLink = "finger_left", kind = JointKind.Prismatic, role = JointRole.Gripper, urdfUpper = 0.04f });
                joints.Add(new JointSpec
                {
                    name = "slide_right", childLink = "finger_right", kind = JointKind.Prismatic, role = JointRole.Gripper, urdfUpper = 0.04f,
                    mimic = new MimicSpec { leader = "slide_left", multiplier = 1f }
                });
                profile.gripper = new GripperSpec { kind = GripperKind.Prismatic, driverJoint = "slide_left", open = 0.04f, closed = 0f, openWidthMetres = 0.08f };
            }
            profile.joints = joints.ToArray();

            RobotInstance robot = FakeRobots.Add(robots, "arm", "", new FakeRobotModel("turn").WithGripper("slide_left", "slide_right"), profile);
            robot.transform.position = new Vector3(1f, 0f, 2f);
            robot.gameObject.AddComponent<RobotGhosts>();
            return robot;
        }

        [Test]
        public void TheCopy_IsTheGripperAlone_WithNoJoints_AndBelongsToTheRobot()
        {
            RobotInstance robot = Arm();
            Assert.IsTrue(robot.Ghosts.CanShowGripperGhost);

            GameObject ghost = robot.Ghosts.SpawnGripperGhost(new Color(0f, 1f, 1f, 0.4f), out Pose endEffectorInGripper);

            Assert.IsNotNull(ghost);
            made.Add(ghost);
            Assert.AreEqual("GripperGhost", ghost.name);
            string[] links = ghost.GetComponentsInChildren<Transform>(true).Select(t => t.name).ToArray();
            CollectionAssert.Contains(links, "hand");
            CollectionAssert.Contains(links, "finger_left");
            CollectionAssert.Contains(links, "finger_right");
            CollectionAssert.DoesNotContain(links, "wrist");
            CollectionAssert.DoesNotContain(links, "flange");
            Assert.AreEqual(0, ghost.GetComponentsInChildren<ArticulationBody>(true).Length, "Nothing to simulate.");
            Assert.AreEqual(0, ghost.GetComponentsInChildren<Collider>(true).Count(c => c.enabled), "Nothing to bump into.");
            Assert.IsNotNull(ghost.GetComponent<TranslucentOverride>());
            Assert.AreSame(robot, robots.OwnerOf(ghost));
            Assert.AreEqual(3, ghost.GetComponentsInChildren<Renderer>(true).Length);

            // The flange is 5 cm behind the hand.
            Assert.Less(Vector3.Distance(new Vector3(0f, -0.05f, 0f), endEffectorInGripper.position), 1e-4f);
            Assert.Less(Quaternion.Angle(Quaternion.identity, endEffectorInGripper.rotation), 0.01f);

            GameObject source = GameObject.Find("GripperGhostSource");
            Assert.IsTrue(source == null || !source.activeInHierarchy, "The whole copy the gripper was cut from is gone.");
        }

        [Test]
        public void TheCopysFingers_AreOpen()
        {
            RobotInstance robot = Arm();
            GameObject ghost = robot.Ghosts.SpawnGripperGhost(Color.cyan, out _);
            made.Add(ghost);

            Transform hand = ghost.transform.Find("hand");
            Transform left = hand.Find("finger_left"), right = hand.Find("finger_right");
            // Both fingers slid 4 cm from where the closed gripper has them (6 cm up the hand).
            var closed = new Vector3(0f, 0.06f, 0f);
            Assert.AreEqual(0.04f, Vector3.Distance(closed, hand.InverseTransformPoint(left.position)), 1e-3f);
            Assert.AreEqual(0.04f, Vector3.Distance(closed, hand.InverseTransformPoint(right.position)), 1e-3f);
        }

        [Test]
        public void GripperGhostPose_PutsTheCopyWhereTheEndEffectorLinkIsAskedToBe()
        {
            var endEffectorInGripper = new Pose(new Vector3(0f, -0.05f, 0.01f), Quaternion.Euler(0f, 45f, 0f));
            var link = new Pose(new Vector3(0.4f, 0.3f, 0.1f), Quaternion.Euler(10f, 20f, 30f));

            Pose gripper = RobotGhosts.GripperGhostPose(link, endEffectorInGripper);

            // The end-effector link, carried by the copy, lands on the pose that was asked for.
            Assert.Less(Vector3.Distance(link.position, gripper.position + gripper.rotation * endEffectorInGripper.position), 1e-5f);
            Assert.Less(Quaternion.Angle(link.rotation, gripper.rotation * endEffectorInGripper.rotation), 1e-3f);
        }

        [Test]
        public void ARobotWithoutAGripper_HasNoGripperCopy()
        {
            RobotInstance robot = Arm(withGripper: false);
            Assert.IsFalse(robot.Ghosts.CanShowGripperGhost);
            Assert.IsNull(robot.Ghosts.SpawnGripperGhost(Color.cyan, out _));
        }
    }
}
