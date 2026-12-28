using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.Tests;
using Erupt.Robot;
using Erupt.Robot.Tests;
using Erupt.Ros.Tests;
using RosMessageTypes.Moveit;
using RosMessageTypes.Trajectory;

namespace Erupt.Plugins.MoveIt.Tests
{
    /// <summary>
    /// A planning request goes out in the layout the host's ROS 2 distribution decodes:
    /// <c>moveit_msgs/MotionPlanRequest</c> ends with <c>smoothness_level</c> on Lyrical and
    /// not on Jazzy. Three robots on one bus, and the host the bus reports changes under them.
    /// </summary>
    public class MoveItWireTests
    {
        private FakeRosBus bus;
        private RobotRegistry robots;
        private readonly List<RobotProfile> profiles = new();
        private GameObject pluginGo, sceneHost;
        private MoveItPlugin plugin;
        private readonly Dictionary<string, GetMotionPlanRequest> sent = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            bus = new FakeRosBus();
            profiles.Clear();
            sent.Clear();
            robots = FakeRobots.Three(bus, profile: id =>
            {
                var profile = ScriptableObject.CreateInstance<RobotProfile>();
                profile.armGroup = id + "_arm";
                profile.trajectoryCommandTopic = "arm_controller/joint_trajectory";
                profiles.Add(profile);
                return profile;
            });
            foreach (RobotInstance robot in robots.All) robot.gameObject.AddComponent<JointTrajectoryPlayer>();

            sceneHost = new GameObject("planning scene");
            sceneHost.AddComponent<CollisionObjectsListenerSimple>();
            sceneHost.AddComponent<AttachedCollisionObjectListener>();
            yield return null;

            foreach (string id in FakeRobots.ThreeIds)
            {
                string ns = id;
                bus.SetServiceHandler($"/{ns}/plan_kinematic_path", request =>
                {
                    sent[ns] = (GetMotionPlanRequest)request;
                    return Answer(ns);
                });
            }

            pluginGo = new GameObject("moveit");
            plugin = pluginGo.AddComponent<MoveItPlugin>();
            ((IEruptPlugin)plugin).OnRegister(new EruptContext
            {
                Ros = bus, Robots = robots, Ui = new FakeUiHost(), Undo = new UndoStack()
            });
            yield return null;
        }

        [TearDown]
        public void TearDown()
        {
            if (plugin != null && plugin.IsRegistered) ((IEruptPlugin)plugin).OnUnregister(plugin.Context);
            UnityEngine.Object.DestroyImmediate(pluginGo);
            UnityEngine.Object.DestroyImmediate(sceneHost);
            FakeRobots.DestroyAll(robots);
            foreach (RobotProfile profile in profiles) UnityEngine.Object.DestroyImmediate(profile);
        }

        private static GetMotionPlanResponse Answer(string ns) => new GetMotionPlanResponse
        {
            motion_plan_response = new MotionPlanResponseMsg
            {
                group_name = ns + "_arm",
                error_code = new MoveItErrorCodesMsg { val = MoveItErrorCodesMsg.SUCCESS },
                trajectory = new RobotTrajectoryMsg
                {
                    joint_trajectory = new JointTrajectoryMsg
                    {
                        joint_names = new[] { ns + "_joint1", ns + "_joint2" },
                        points = new[]
                        {
                            new JointTrajectoryPointMsg { positions = new[] { 0.0, 0.0 } },
                            new JointTrajectoryPointMsg { positions = new[] { 0.1, 0.2 } }
                        }
                    }
                }
            }
        };

        private void PlanWithEveryRobot()
        {
            sent.Clear();
            foreach (RobotInstance robot in robots.All)
            {
                plugin.SetStartFromRobot(robot);
                plugin.SetGoalFromRobot(robot);
                plugin.RequestPlan(robot, new PlanPreferences(), _ => { });
            }
            CollectionAssert.AreEquivalent(FakeRobots.ThreeIds, sent.Keys, "every robot's request reached its own service");
        }

        private static byte[] Bytes(Message message)
        {
            // Without the connector's trailing pad, so that the message's own last bytes are last.
            var serializer = new MessageSerializer { AddTrailingPad4 = false };
            serializer.SerializeMessage(message);
            return serializer.GetBytes();
        }

        // ---- which hosts have the field ---------------------------------------------------------

        [TestCase("", false, TestName = "AHostThatDoesNotSay_IsOneFromBeforeTheField")]
        [TestCase(null, false, TestName = "NoHostName_IsOneFromBeforeTheField")]
        [TestCase("humble", false)]
        [TestCase("jazzy", false)]
        [TestCase("kilted", false)]
        [TestCase("lyrical", true)]
        [TestCase("rolling", true)]
        [TestCase(" Lyrical ", true, TestName = "TheHostName_IsReadWithoutCaseOrSpaces")]
        [TestCase("JAZZY", false, TestName = "TheHostName_IsReadWithoutCase")]
        [TestCase("a_later_release", true, TestName = "ANameNotKnownHere_IsALaterRelease")]
        public void SmoothnessLevel_IsSentToTheHostsThatHaveIt(string host, bool expected)
        {
            Assert.AreEqual(expected, MoveItWire.HasSmoothnessLevel(host));
        }

        // ---- the bytes --------------------------------------------------------------------------

        private static MotionPlanRequestMsg Request() => new MotionPlanRequestMsg
        {
            group_name = "left_arm",
            planner_id = "RRTConnect",
            num_planning_attempts = 3,
            allowed_planning_time = 5.0,
            max_velocity_scaling_factor = 1.0,
            max_acceleration_scaling_factor = 1.0,
            cartesian_speed_limited_link = "tool",
            max_cartesian_speed = 0.75,
            smoothness_level = 0.25
        };

        [Test]
        public void ForALyricalHost_TheRequestEndsWithSmoothnessLevel()
        {
            MotionPlanRequestMsg request = Request();
            MotionPlanRequestMsg forHost = MoveItWire.ForHost(request, "lyrical");

            Assert.AreSame(request, forHost, "the binding is the Lyrical layout already");
            byte[] bytes = Bytes(new GetMotionPlanRequest(forHost));
            Assert.AreEqual(0.25, BitConverter.ToDouble(bytes, bytes.Length - 8), "smoothness_level is last");
            Assert.AreEqual(0.75, BitConverter.ToDouble(bytes, bytes.Length - 16), "after max_cartesian_speed");
        }

        [TestCase("jazzy")]
        [TestCase("")]
        public void ForAHostFromBeforeTheField_TheRequestEndsWithMaxCartesianSpeed(string host)
        {
            MotionPlanRequestMsg request = Request();
            MotionPlanRequestMsg forHost = MoveItWire.ForHost(request, host);

            Assert.IsInstanceOf<MotionPlanRequestJazzyMsg>(forHost);
            Assert.AreEqual("left_arm", forHost.group_name);
            Assert.AreEqual("RRTConnect", forHost.planner_id);
            Assert.AreEqual(3, forHost.num_planning_attempts);
            Assert.AreEqual("tool", forHost.cartesian_speed_limited_link);
            Assert.AreEqual(k_RosName, forHost.RosMessageName, "the same ROS message, in another layout");

            byte[] lyrical = Bytes(new GetMotionPlanRequest(request));
            byte[] older = Bytes(new GetMotionPlanRequest(forHost));
            Assert.AreEqual(lyrical.Length - 8, older.Length, "one float64 shorter");
            CollectionAssert.AreEqual(lyrical.Take(older.Length), older, "and the same up to there");
            Assert.AreEqual(0.75, BitConverter.ToDouble(older, older.Length - 8), "max_cartesian_speed is last");
        }

        private const string k_RosName = MotionPlanRequestMsg.k_RosMessageName;

        [Test]
        public void ARequestAlreadyInTheOlderForm_IsGivenBackTheFieldForALyricalHost()
        {
            MotionPlanRequestMsg older = MoveItWire.ForHost(Request(), "jazzy");

            Assert.AreSame(older, MoveItWire.ForHost(older, "jazzy"));
            MotionPlanRequestMsg again = MoveItWire.ForHost(older, "lyrical");
            Assert.IsNotInstanceOf<MotionPlanRequestJazzyMsg>(again);
            CollectionAssert.AreEqual(Bytes(Request()), Bytes(again));
        }

        // ---- through the plugin, three robots ---------------------------------------------------

        [TestCase("jazzy")]
        [TestCase("")]
        public void OnAHostFromBeforeTheField_EveryRobotPlansInTheOlderLayout(string host)
        {
            bus.HostRosDistro = host;

            PlanWithEveryRobot();

            foreach (string ns in FakeRobots.ThreeIds)
            {
                MotionPlanRequestMsg request = sent[ns].motion_plan_request;
                Assert.IsInstanceOf<MotionPlanRequestJazzyMsg>(request, ns);
                Assert.AreEqual(ns + "_arm", request.group_name);
            }
        }

        [Test]
        public void OnLyrical_EveryRobotPlansInTheNewLayout()
        {
            bus.HostRosDistro = "lyrical";

            PlanWithEveryRobot();

            foreach (string ns in FakeRobots.ThreeIds)
            {
                MotionPlanRequestMsg request = sent[ns].motion_plan_request;
                Assert.IsNotInstanceOf<MotionPlanRequestJazzyMsg>(request, ns);
                Assert.AreEqual(ns + "_arm", request.group_name);
                byte[] bytes = Bytes(sent[ns]);
                Assert.AreEqual(0.0, BitConverter.ToDouble(bytes, bytes.Length - 8), "the planner's default smoothness");
            }
        }

        [Test]
        public void WhenTheAppIsPointedAtAnotherHost_TheNextRequestFollowsIt()
        {
            bus.HostRosDistro = "jazzy";
            PlanWithEveryRobot();
            int older = Bytes(sent["third"]).Length;

            // The user enters another address in the Settings tab: a Lyrical machine answers.
            bus.HostRosDistro = "lyrical";
            PlanWithEveryRobot();

            foreach (string ns in FakeRobots.ThreeIds)
                Assert.IsNotInstanceOf<MotionPlanRequestJazzyMsg>(sent[ns].motion_plan_request, ns);
            Assert.AreEqual(older + 8, Bytes(sent["third"]).Length);
        }
    }
}
