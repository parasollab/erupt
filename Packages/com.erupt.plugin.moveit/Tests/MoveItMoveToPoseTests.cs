using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.Tests;
using Erupt.Robot;
using Erupt.Robot.Tests;
using Erupt.Ros.Tests;
using RosMessageTypes.Moveit;
using RosMessageTypes.Sensor;
using RosMessageTypes.Trajectory;

namespace Erupt.Plugins.MoveIt.Tests
{
    /// <summary>
    /// <see cref="MoveItPlugin.MoveToPose"/> with three robots on the fake bus: one robot is
    /// sent to a named pose of its profile, from where its ROS robot is, in its own namespace,
    /// and the others are left alone. What keeps it from getting there is said.
    /// </summary>
    public class MoveItMoveToPoseTests
    {
        private const string CommandTopic = "arm_controller/joint_trajectory";
        private const double Ready1 = 0.5, Ready2 = -0.4;

        private FakeRosBus bus;
        private RobotRegistry robots;
        private RobotInstance left, right, third;
        private readonly List<RobotProfile> profiles = new();
        private GameObject pluginGo, sceneHost, routerGo, selectionGo;
        private MoveItPlugin plugin;
        private InteractionRouter router;
        private readonly List<InteractionRefusal> refusals = new();
        private readonly Dictionary<string, List<MotionPlanRequestMsg>> requests = new();
        private int? planError;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            bus = new FakeRosBus();
            profiles.Clear();
            requests.Clear();
            planError = null;
            robots = FakeRobots.Three(bus, null, id =>
            {
                var profile = ScriptableObject.CreateInstance<RobotProfile>();
                profile.armGroup = id + "_arm";
                profile.trajectoryCommandTopic = CommandTopic;
                profile.poses = new[]
                {
                    new NamedPose
                    {
                        name = "ready",
                        joints = new[]
                        {
                            new JointValue { joint = id + "_joint1", value = (float)Ready1 },
                            new JointValue { joint = id + "_joint2", value = (float)Ready2 }
                        }
                    }
                };
                profile.initialPose = "ready";
                profiles.Add(profile);
                return profile;
            });
            left = robots.All[0];
            right = robots.All[1];
            third = robots.All[2];

            sceneHost = new GameObject("planning scene");
            sceneHost.AddComponent<CollisionObjectsListenerSimple>().requestInitialPlanningScene = false;
            yield return null;

            LogAssert.Expect(LogType.Error, new Regex("no interaction sources found"));
            routerGo = new GameObject("router");
            router = routerGo.AddComponent<InteractionRouter>();
            router.RefusalCoalesceSeconds = 0f;
            refusals.Clear();
            router.Refused += refusals.Add;
            selectionGo = new GameObject("selection");

            foreach (string id in FakeRobots.ThreeIds)
            {
                string ns = id;
                requests[ns] = new List<MotionPlanRequestMsg>();
                // MoveIt's answer: straight from the start state to the goal constraints.
                bus.SetServiceHandler($"/{ns}/plan_kinematic_path", message =>
                {
                    MotionPlanRequestMsg request = ((GetMotionPlanRequest)message).motion_plan_request;
                    requests[ns].Add(request);
                    if (planError.HasValue)
                        return new GetMotionPlanResponse(new MotionPlanResponseMsg { error_code = new MoveItErrorCodesMsg { val = planError.Value } });
                    JointConstraintMsg[] goal = request.goal_constraints[0].joint_constraints;
                    JointStateMsg start = request.start_state.joint_state;
                    string[] joints = goal.Select(c => c.joint_name).ToArray();
                    return new GetMotionPlanResponse(new MotionPlanResponseMsg
                    {
                        error_code = new MoveItErrorCodesMsg { val = MoveItErrorCodesMsg.SUCCESS },
                        trajectory = new RobotTrajectoryMsg
                        {
                            joint_trajectory = new JointTrajectoryMsg
                            {
                                joint_names = joints,
                                points = new[]
                                {
                                    new JointTrajectoryPointMsg { positions = joints.Select(j => start.position[System.Array.IndexOf(start.name, j)]).ToArray() },
                                    new JointTrajectoryPointMsg { positions = goal.Select(c => c.position).ToArray() }
                                }
                            }
                        }
                    });
                });
            }

            pluginGo = new GameObject("moveit");
            plugin = pluginGo.AddComponent<MoveItPlugin>();
            // The tests say where each robot is; nothing is adopted behind their back.
            plugin.AdoptRobotStateOnConnect = false;
            ((IEruptPlugin)plugin).OnRegister(new EruptContext
            {
                Ros = bus, Robots = robots, Ui = new FakeUiHost(), Undo = new UndoStack(), Router = router,
                Selection = selectionGo.AddComponent<SelectionService>()
            });
            foreach (RobotInstance robot in robots.All) plugin.SessionFor(robot).Client.ExecutionSettleSeconds = 0f;
            yield return null;
        }

        [TearDown]
        public void TearDown()
        {
            if (plugin != null && plugin.IsRegistered) ((IEruptPlugin)plugin).OnUnregister(plugin.Context);
            Object.DestroyImmediate(pluginGo);
            Object.DestroyImmediate(sceneHost);
            Object.DestroyImmediate(routerGo);
            Object.DestroyImmediate(selectionGo);
            FakeRobots.DestroyAll(robots);
            foreach (RobotProfile profile in profiles) Object.DestroyImmediate(profile);
        }

        private static FakeRobotModel Model(RobotInstance robot) => (FakeRobotModel)robot.Model;

        private void Report(RobotInstance robot, double joint1, double joint2, double finger = 0.01) =>
            bus.Inbound($"/{robot.Id}/joint_states", new JointStateMsg
            {
                name = new[] { $"{robot.Id}_joint1", $"{robot.Id}_joint2", $"{robot.Id}_finger" },
                position = new[] { joint1, joint2, finger }
            });

        private string Command(RobotInstance robot) => $"/{robot.Id}/{CommandTopic}";

        [UnityTest]
        public IEnumerator ARobot_IsSentToItsPose_FromWhereItsRosRobotIs_AndNoOtherRobotMoves()
        {
            foreach (RobotInstance robot in robots.All) Report(robot, 0.1, 0.2);
            // The user has left the Unity robot somewhere else than its ROS robot.
            Model(right).BeginInteraction();
            Model(right).Positions[0] = 1.3f;
            Model(right).Positions[1] = 1.4f;
            Model(right).EndInteraction();

            var statuses = new List<ExecutionStatus>();
            plugin.MoveToPose(right, "ready", statuses.Add);

            Assert.IsTrue(plugin.IsMovingToPose(right));
            Assert.IsFalse(plugin.IsMovingToPose(left) || plugin.IsMovingToPose(third));
            Assert.AreEqual(1, requests["right"].Count, "One plan request, in the robot's own namespace.");
            Assert.AreEqual(0, requests["left"].Count + requests["third"].Count);
            MotionPlanRequestMsg request = requests["right"][0];
            Assert.AreEqual("right_arm", request.group_name);
            JointStateMsg start = request.start_state.joint_state;
            Assert.AreEqual(0.1, start.position[System.Array.IndexOf(start.name, "right_joint1")], 1e-9, "The plan starts where the ROS robot is.");
            Assert.AreEqual(0.2, start.position[System.Array.IndexOf(start.name, "right_joint2")], 1e-9);
            JointConstraintMsg[] goal = request.goal_constraints[0].joint_constraints;
            CollectionAssert.AreEqual(new[] { "right_joint1", "right_joint2" }, goal.Select(c => c.joint_name).ToArray(), "The pose's joints, and no finger.");
            Assert.AreEqual(Ready1, goal[0].position, 1e-6);
            Assert.AreEqual(Ready2, goal[1].position, 1e-6);

            Assert.AreEqual(1, bus.CountOn(Command(right)), "The plan was sent to the robot's controller at once.");
            Assert.AreEqual(0, bus.CountOn(Command(left)) + bus.CountOn(Command(third)));
            CollectionAssert.AreEqual(new[] { ExecutionPhase.Sending, ExecutionPhase.Executing }, statuses.Select(s => s.Phase).ToArray());
            Assert.IsTrue(plugin.SessionFor(right).Client.IsFollowingExecution);

            // The Unity robot follows the ROS robot there.
            Report(right, 0.3, -0.1);
            CollectionAssert.AreEqual(new[] { 0.3f, -0.1f }, Model(right).Positions.Take(2).ToArray());
            Report(right, Ready1, Ready2);
            yield return null;
            yield return null;

            Assert.AreEqual(ExecutionPhase.Succeeded, statuses[^1].Phase);
            Assert.IsFalse(plugin.IsMovingToPose(right));
            Assert.AreEqual((float)Ready1, Model(right).Positions[0], 1e-6f);
            Assert.AreEqual((float)Ready2, Model(right).Positions[1], 1e-6f);
            // It is not one of the user's plans: no handle, no start, no goal.
            Assert.IsEmpty(plugin.Results);
            Assert.IsNull(plugin.LastResultFor(right));
            Assert.IsFalse(plugin.SessionFor(right).HasStart || plugin.SessionFor(right).HasGoal);
            Assert.IsEmpty(Model(left).Applied, "Nobody else's robot was touched.");
            Assert.IsEmpty(Model(third).Applied);
            Assert.IsEmpty(refusals);
        }

        [UnityTest]
        public IEnumerator ARobotThatIsThereAlready_IsSentNothing_AndIsShownThere()
        {
            Report(third, Ready1, Ready2);
            Model(third).BeginInteraction();
            Model(third).Positions[0] = 1.3f;
            Model(third).EndInteraction();

            var statuses = new List<ExecutionStatus>();
            plugin.MoveToPose(third, "ready", statuses.Add);
            yield return null;

            Assert.AreEqual(1, statuses.Count);
            Assert.AreEqual(ExecutionPhase.Succeeded, statuses[0].Phase);
            Assert.AreEqual(0, requests["third"].Count, "Nothing to plan.");
            Assert.AreEqual(0, bus.CountOn(Command(third)), "Nothing sent.");
            Assert.AreEqual((float)Ready1, Model(third).Positions[0], 1e-6f, "The Unity robot is shown where its ROS robot is.");
            Assert.IsFalse(plugin.IsMovingToPose(third));
            Assert.IsEmpty(refusals);
        }

        // The ROS robot has not said where it is yet (the connection has just come up): the
        // request waits for it instead of planning from where the Unity robot happens to be.
        [UnityTest]
        public IEnumerator ARobotThatHasNotReportedYet_IsWaitedFor()
        {
            var statuses = new List<ExecutionStatus>();
            plugin.MoveToPose(left, "ready", statuses.Add);
            yield return null;
            yield return null;
            Assert.IsEmpty(statuses);
            Assert.AreEqual(0, requests["left"].Count);
            Assert.IsTrue(plugin.IsMovingToPose(left));

            Report(left, -0.2, 0.6);
            yield return null;
            Assert.AreEqual(1, requests["left"].Count);
            JointStateMsg start = requests["left"][0].start_state.joint_state;
            Assert.AreEqual(-0.2, start.position[System.Array.IndexOf(start.name, "left_joint1")], 1e-9);
            Assert.AreEqual(1, bus.CountOn(Command(left)));
        }

        [UnityTest]
        public IEnumerator WhatKeepsARobotFromGettingThere_IsSaid()
        {
            foreach (RobotInstance robot in robots.All) Report(robot, 0.1, 0.2);
            var statuses = new List<ExecutionStatus>();

            // A pose the profile does not have.
            plugin.MoveToPose(left, "no-such-pose", statuses.Add);
            Assert.AreEqual(ExecutionPhase.Failed, statuses[^1].Phase);
            Assert.AreEqual(RefusalCode.PlanFailed, refusals[^1].Code);
            StringAssert.Contains("no-such-pose", refusals[^1].Reason);
            Assert.IsFalse(plugin.IsMovingToPose(left));

            // The planner finds no way.
            planError = MoveItErrorCodesMsg.PLANNING_FAILED;
            plugin.MoveToPose(left, "ready", statuses.Add);
            yield return null;
            Assert.AreEqual(ExecutionPhase.Failed, statuses[^1].Phase);
            Assert.AreEqual(RefusalCode.PlanFailed, refusals[^1].Code);
            Assert.AreEqual(0, bus.CountOn(Command(left)), "Nothing was sent to the robot.");
            Assert.IsFalse(plugin.IsMovingToPose(left), "The robot can be asked again.");
            planError = null;

            // ROS is away.
            bus.HasConnectionThread = false;
            plugin.MoveToPose(left, "ready", statuses.Add);
            Assert.AreEqual(ExecutionPhase.Unavailable, statuses[^1].Phase);
            Assert.AreEqual(RefusalCode.PlannerUnavailable, refusals[^1].Code);
            bus.HasConnectionThread = true;

            // No robot.
            plugin.MoveToPose(null, "ready", statuses.Add);
            Assert.AreEqual(ExecutionPhase.Unavailable, statuses[^1].Phase);
            Assert.AreEqual(4, statuses.Count(s => s.IsTerminal), "Each request ended with one verdict.");
        }

        [UnityTest]
        public IEnumerator ASecondRequest_WhileARobotIsOnItsWay_IsRefused_AndTheUserTakingTheRobotEndsTheWait()
        {
            foreach (RobotInstance robot in robots.All) Report(robot, 0.1, 0.2);
            var first = new List<ExecutionStatus>();
            var second = new List<ExecutionStatus>();
            plugin.MoveToPose(right, "ready", first.Add);
            plugin.MoveToPose(right, "ready", second.Add);
            Assert.AreEqual(ExecutionPhase.Refused, second.Single().Phase);
            Assert.AreEqual(1, bus.CountOn(Command(right)), "One trajectory, not two.");

            // Another robot is not held up by it.
            var other = new List<ExecutionStatus>();
            plugin.MoveToPose(left, "ready", other.Add);
            Assert.AreEqual(1, bus.CountOn(Command(left)));

            // The user grabs the robot on its way: the mirror lets go, and so does the request.
            Model(right).BeginInteraction();
            yield return null;
            yield return null;
            Assert.AreEqual(ExecutionPhase.Canceled, first[^1].Phase);
            Assert.IsFalse(plugin.IsMovingToPose(right));
            Assert.IsTrue(plugin.IsMovingToPose(left));
        }
    }
}
