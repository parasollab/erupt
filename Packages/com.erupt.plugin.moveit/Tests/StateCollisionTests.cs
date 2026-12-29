using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Erupt.Environment;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.Tests;
using Erupt.Robot;
using Erupt.Robot.Tests;
using Erupt.Ros.Tests;
using RosMessageTypes.Moveit;

namespace Erupt.Plugins.MoveIt.Tests
{
    /// <summary>
    /// Links in collision, shown on the robot: each robot's own MoveIt is asked about the robot
    /// as it is posed in Unity (<c>check_state_validity</c> in that robot's namespace), and the
    /// links its answer names are tinted on that robot and no other. Three robots, one of them
    /// with other link and joint names on the ROS side.
    /// </summary>
    public class StateCollisionTests
    {
        private FakeRosBus bus;
        private RobotRegistry robots;
        private RobotInstance left, right, third;
        private readonly List<RobotProfile> profiles = new();
        private GameObject pluginGo, sceneHost, environmentGo, carried;
        private EnvironmentRegistry environment;
        private MoveItPlugin plugin;
        // What each robot's MoveIt was asked, and what it answers.
        private readonly Dictionary<string, List<GetStateValidityRequest>> asked = new();
        private readonly Dictionary<string, GetStateValidityResponse> answers = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            bus = new FakeRosBus();
            profiles.Clear();
            robots = FakeRobots.Three(bus, profile: id =>
            {
                // The third robot's ROS side names everything with another prefix.
                RobotProfile profile = id == "third"
                    ? FakeRobots.ProfileWithPrefixes("third_", "ros3_")
                    : ScriptableObject.CreateInstance<RobotProfile>();
                profile.armGroup = id + "_arm";
                profiles.Add(profile);
                return profile;
            });
            left = robots.All[0];
            right = robots.All[1];
            third = robots.All[2];
            foreach (RobotInstance robot in robots.All)
            {
                // base > link1 > link2 > hand (drawn) > tcp (nothing to draw)
                Transform link1 = Link(robot.transform, robot.Id + "_link1", true);
                Transform link2 = Link(link1, robot.Id + "_link2", true);
                Transform hand = Link(link2, robot.Id + "_hand", true);
                Link(hand, robot.Id + "_tcp", false);
                ((FakeRobotModel)robot.Model).Root = robot.transform;
            }

            environmentGo = new GameObject("environment");
            environment = environmentGo.AddComponent<EnvironmentRegistry>();
            sceneHost = new GameObject("planning scene");
            sceneHost.AddComponent<CollisionObjectsListenerSimple>().requestInitialPlanningScene = false;
            yield return null;

            asked.Clear();
            answers.Clear();
            foreach (string id in FakeRobots.ThreeIds)
            {
                string ns = id;
                asked[ns] = new List<GetStateValidityRequest>();
                answers[ns] = Clear();
                bus.SetServiceHandler($"/{ns}/check_state_validity", request =>
                {
                    asked[ns].Add((GetStateValidityRequest)request);
                    return answers[ns];
                });
            }

            pluginGo = new GameObject("moveit");
            plugin = pluginGo.AddComponent<MoveItPlugin>();
            plugin.enabled = false;   // the tests tick the monitors themselves
            ((IEruptPlugin)plugin).OnRegister(new EruptContext
            {
                Ros = bus, Robots = robots, Ui = new FakeUiHost(), Undo = new UndoStack(), Environment = environment
            });
            foreach (MoveItRobotSession session in plugin.Sessions)
            {
                session.Collisions.Indicator.ReleaseSeconds = 0f;
                session.Collisions.MovingSeconds = 0f;
                session.Collisions.IdleSeconds = 0f;
            }
            foreach (RobotInstance robot in robots.All) ReportJoints(robot);
        }

        // The robot's ROS side says which robot it is: nothing is asked of it before.
        private void ReportJoints(RobotInstance robot, string[] rosNames = null)
        {
            rosNames ??= robot.Names.ToRos(robot.Model.GetJointStateNames());
            bus.Inbound($"/{robot.Namespace}/joint_states", new RosMessageTypes.Sensor.JointStateMsg
            {
                name = rosNames,
                position = rosNames.Select(_ => 0.0).ToArray(), velocity = new double[0], effort = new double[0]
            });
        }

        [Test]
        public void ARosSideThatIsAnotherRobot_IsNotAsked()
        {
            StateCollisionMonitor monitor = plugin.SessionFor(left).Collisions;
            monitor.Tick();
            Assert.AreEqual(1, asked["left"].Count);

            // Another robot's stack came up in this robot's namespace: its move_group would end itself on our joints.
            ReportJoints(left, new[] { "shoulder_pan_joint", "elbow_joint" });
            for (int frame = 0; frame < 5; frame++) monitor.Tick();
            Assert.AreEqual(1, asked["left"].Count);
            Assert.IsFalse(plugin.SessionFor(left).Client.RosRobotIsOurs);

            ReportJoints(left);
            monitor.Tick();
            Assert.AreEqual(2, asked["left"].Count);
        }

        [TearDown]
        public void TearDown()
        {
            if (plugin != null && plugin.IsRegistered) ((IEruptPlugin)plugin).OnUnregister(plugin.Context);
            Object.DestroyImmediate(pluginGo);
            Object.DestroyImmediate(sceneHost);
            Object.DestroyImmediate(environmentGo);
            if (carried != null) Object.DestroyImmediate(carried);
            FakeRobots.DestroyAll(robots);
            foreach (RobotProfile profile in profiles) Object.DestroyImmediate(profile);
        }

        [Test]
        public void EachRobotsOwnMoveIt_IsAskedAboutThatRobot_AsItIsPosed()
        {
            ((FakeRobotModel)left.Model).Positions = new[] { 0.4f, -0.2f, 0.01f };
            ((FakeRobotModel)third.Model).Positions = new[] { 1.1f, 0.3f, 0.02f };

            TickAll();

            foreach (string ns in FakeRobots.ThreeIds)
                Assert.AreEqual(1, asked[ns].Count, $"'{ns}' is asked in its own namespace, once.");
            CollectionAssert.Contains(bus.RegisteredServices, "/left/check_state_validity");

            GetStateValidityRequest request = asked["left"][0];
            CollectionAssert.AreEqual(new[] { "left_joint1", "left_joint2", "left_finger" }, request.robot_state.joint_state.name);
            Assert.AreEqual(0.4, request.robot_state.joint_state.position[0], 1e-6);
            Assert.AreEqual(-0.2, request.robot_state.joint_state.position[1], 1e-6);
            Assert.AreEqual(0.01, request.robot_state.joint_state.position[2], 1e-6, "The gripper is part of the state: it collides too.");
            Assert.IsTrue(request.robot_state.is_diff, "Laid over MoveIt's state, so that what the robot carries there is kept.");
            Assert.AreEqual("", request.group_name, "The whole robot, not the arm's planning group.");

            CollectionAssert.AreEqual(new[] { "ros3_joint1", "ros3_joint2", "ros3_finger" }, asked["third"][0].robot_state.joint_state.name,
                "Joint names cross the wire through the robot's name rule.");
            Assert.AreEqual(1.1, asked["third"][0].robot_state.joint_state.position[0], 1e-6);
        }

        [Test]
        public void TheLinkMoveItNames_IsTinted_OnThatRobotOnly()
        {
            answers["right"] = Colliding(("right_link2", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));

            TickAll();

            StateCollisionMonitor monitor = plugin.SessionFor(right).Collisions;
            Transform link2 = Find(right, "right_link2");
            Assert.IsTrue(monitor.IsKnown);
            CollectionAssert.AreEqual(new[] { link2 }, monitor.Colliding);
            Assert.IsTrue(monitor.Indicator.IsIndicating(link2));
            Assert.IsTrue(VisualOf(link2).HasPropertyBlock());
            Assert.IsFalse(VisualOf(Find(right, "right_link1")).HasPropertyBlock(), "Only the link that collides.");

            foreach (RobotInstance other in new[] { left, third })
            {
                Assert.IsTrue(plugin.SessionFor(other).Collisions.IsKnown, "Asked, and clear.");
                Assert.AreEqual(0, plugin.SessionFor(other).Collisions.Indicator.ActiveCount, $"'{other.Id}' is not in collision.");
                Assert.IsFalse(VisualOf(Find(other, other.Id + "_link2")).HasPropertyBlock());
            }
        }

        [Test]
        public void ARobotAgainstItself_ShowsBothLinks()
        {
            answers["left"] = Colliding(("left_hand", ContactInformationMsg.ROBOT_LINK, "left_link1", ContactInformationMsg.ROBOT_LINK));

            TickAll();

            StateCollisionMonitor monitor = plugin.SessionFor(left).Collisions;
            CollectionAssert.AreEquivalent(new[] { Find(left, "left_hand"), Find(left, "left_link1") }, monitor.Colliding);
            Assert.AreEqual(2, monitor.Indicator.ActiveCount);
        }

        [Test]
        public void LinkNames_GoThroughTheRobotsNameRule()
        {
            answers["third"] = Colliding(("shelf", ContactInformationMsg.WORLD_OBJECT, "ros3_link1", ContactInformationMsg.ROBOT_LINK));

            TickAll();

            Assert.IsTrue(plugin.SessionFor(third).Collisions.Indicator.IsIndicating(Find(third, "third_link1")));
        }

        [Test]
        public void ALinkTheUnityRobotDoesNotHave_IsShownOnTheLinkItIsNamedAfter()
        {
            // MoveIt's robot may carry extra collision links ("fr3_link5_sc" fixed to "fr3_link5").
            answers["left"] = Colliding(("left_link2_sc", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));
            answers["third"] = Colliding(("ros3_link2_sc", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));

            TickAll();

            Assert.IsTrue(VisualOf(Find(left, "left_link2")).HasPropertyBlock());
            Assert.IsTrue(VisualOf(Find(third, "third_link2")).HasPropertyBlock(), "Also through the name rule.");
        }

        [Test]
        public void ALinkWithNothingToDraw_IsShownOnTheLinkAboveIt()
        {
            answers["left"] = Colliding(("left_tcp", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));

            TickAll();

            Assert.IsTrue(VisualOf(Find(left, "left_hand")).HasPropertyBlock());
        }

        [Test]
        public void ALinkNoRobotHas_IsReported_AndShowsNothing()
        {
            answers["left"] = Colliding(("camera_mount", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("camera_mount"));

            TickAll();

            StateCollisionMonitor monitor = plugin.SessionFor(left).Collisions;
            Assert.IsTrue(monitor.IsKnown);
            Assert.AreEqual(0, monitor.Indicator.ActiveCount);
        }

        [Test]
        public void WhatTheRobotCarries_IsTinted_WhenItIsWhatCollides()
        {
            carried = GameObject.CreatePrimitive(PrimitiveType.Cube);
            carried.name = "billet";
            environment.Adopt(carried, "billet", EnvironmentOwner.Unity, PrimitiveType.Cube, isMesh: false);
            carried.transform.SetParent(Find(left, "left_hand"), true);
            answers["left"] = Colliding(("billet", ContactInformationMsg.ROBOT_ATTACHED, "table", ContactInformationMsg.WORLD_OBJECT));

            TickAll();

            StateCollisionMonitor monitor = plugin.SessionFor(left).Collisions;
            CollectionAssert.AreEqual(new[] { carried.transform }, monitor.Colliding);
            Assert.IsTrue(carried.GetComponent<Renderer>().HasPropertyBlock());
            Assert.IsFalse(VisualOf(Find(left, "left_hand")).HasPropertyBlock(), "The hand itself touches nothing.");
        }

        [Test]
        public void WhenTheRobotIsClearAgain_TheTintGoes()
        {
            int changes = 0;
            StateCollisionMonitor monitor = plugin.SessionFor(left).Collisions;
            monitor.Changed += () => changes++;
            answers["left"] = Colliding(("left_link2", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));
            TickAll();
            Assert.AreEqual(1, monitor.Indicator.ActiveCount);
            Assert.AreEqual(1, changes);

            // The user drags the arm out of the table.
            ((FakeRobotModel)left.Model).Positions[0] = 0.5f;
            answers["left"] = Clear();
            TickAll();

            Assert.AreEqual(0, monitor.Colliding.Count);
            Assert.AreEqual(0, monitor.Indicator.ActiveCount);
            Assert.IsFalse(VisualOf(Find(left, "left_link2")).HasPropertyBlock());
            Assert.AreEqual(2, changes);
        }

        [Test]
        public void AnAnswerThatSaysNothing_ClaimsNothing()
        {
            StateCollisionMonitor monitor = plugin.SessionFor(left).Collisions;
            answers["left"] = Colliding(("left_link2", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));
            TickAll();
            Assert.AreEqual(1, monitor.Indicator.ActiveCount);

            // What a request the endpoint could not deliver comes back as: an empty message.
            answers["left"] = new GetStateValidityResponse();
            TickAll();

            Assert.IsFalse(monitor.IsKnown);
            Assert.AreEqual(0, monitor.Indicator.ActiveCount, "Not known is not shown as a collision.");
        }

        [Test]
        public void AStandingRobot_IsAskedAboutRarely_AndAMovingOneAtOnce()
        {
            StateCollisionMonitor monitor = plugin.SessionFor(left).Collisions;
            monitor.IdleSeconds = 1000f;
            monitor.Tick();
            Assert.AreEqual(1, monitor.RequestsSent, "At once, the first time.");

            for (int frame = 0; frame < 20; frame++) monitor.Tick();
            Assert.AreEqual(1, monitor.RequestsSent, "The robot has not moved.");

            ((FakeRobotModel)left.Model).Positions[1] += 0.05f;
            monitor.Tick();
            Assert.AreEqual(2, monitor.RequestsSent, "It moved: MoveIt is asked about the new pose.");

            monitor.MovingSeconds = 1000f;
            ((FakeRobotModel)left.Model).Positions[1] += 0.05f;
            monitor.Tick();
            Assert.AreEqual(2, monitor.RequestsSent, "Not more often than the moving rate.");
        }

        [Test]
        public void AnAnswerThatDoesNotCome_IsGivenUp_AndAskedForAgainLater()
        {
            StateCollisionMonitor monitor = plugin.SessionFor(left).Collisions;
            answers["left"] = Colliding(("left_link2", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));
            monitor.Tick();
            Assert.AreEqual(1, monitor.Indicator.ActiveCount);

            // move_group goes away: requests are no longer answered.
            bus.RemoveServiceHandler("/left/check_state_validity");
            monitor.AnswerTimeoutSeconds = 1000f;
            monitor.Tick();
            Assert.AreEqual(2, monitor.RequestsSent);
            for (int frame = 0; frame < 10; frame++) monitor.Tick();
            Assert.AreEqual(2, monitor.RequestsSent, "One request at a time.");
            Assert.AreEqual(1, monitor.Indicator.ActiveCount, "The last answer stands while the next is on its way.");

            monitor.AnswerTimeoutSeconds = 0f;
            monitor.RetrySeconds = 1000f;
            monitor.Tick();
            Assert.IsFalse(monitor.IsKnown);
            Assert.AreEqual(0, monitor.Indicator.ActiveCount, "No answer: nothing is known, nothing is shown.");
            for (int frame = 0; frame < 10; frame++) monitor.Tick();
            Assert.AreEqual(2, monitor.RequestsSent, "Not asked again straight away.");

            // What comes up may be another robot: it is asked again once it has reported this robot's joints.
            monitor.RetrySeconds = 0f;
            monitor.Forget();
            monitor.Tick();
            Assert.AreEqual(2, monitor.RequestsSent);
            ReportJoints(left);
            monitor.Tick();
            Assert.AreEqual(3, monitor.RequestsSent);
        }

        [Test]
        public void WithRosAway_NothingIsAsked_AndNothingIsClaimed()
        {
            StateCollisionMonitor monitor = plugin.SessionFor(left).Collisions;
            answers["left"] = Colliding(("left_link2", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));
            monitor.Tick();
            Assert.AreEqual(1, monitor.Indicator.ActiveCount);

            bus.HasConnectionError = true;
            monitor.Tick();
            monitor.Tick();

            Assert.AreEqual(1, monitor.RequestsSent);
            Assert.IsFalse(monitor.IsKnown);
            Assert.AreEqual(0, monitor.Indicator.ActiveCount);

            bus.HasConnectionError = false;
            monitor.Tick();
            Assert.AreEqual(2, monitor.RequestsSent, "Back: asked at once.");
            Assert.AreEqual(1, monitor.Indicator.ActiveCount);
        }

        [Test]
        public void SwitchedOff_NothingIsAsked_AndNothingIsShown()
        {
            answers["left"] = Colliding(("left_link2", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));
            TickAll();
            Assert.AreEqual(1, plugin.SessionFor(left).Collisions.Indicator.ActiveCount);

            plugin.ShowCollisions = false;
            TickAll();
            TickAll();

            foreach (string ns in FakeRobots.ThreeIds) Assert.AreEqual(1, asked[ns].Count);
            Assert.AreEqual(0, plugin.SessionFor(left).Collisions.Indicator.ActiveCount);

            plugin.ShowCollisions = true;
            TickAll();
            Assert.AreEqual(1, plugin.SessionFor(left).Collisions.Indicator.ActiveCount);
        }

        [Test]
        public void WhileAPlanIsBeingMade_MoveItIsNotAsked()
        {
            MoveItRobotSession session = plugin.SessionFor(left);
            answers["left"] = Colliding(("left_link2", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));
            session.Collisions.Tick();

            // No answer to the plan request: move_group is busy with it.
            session.Client.RequestPlan(session.Client.CaptureRobotState(), session.Client.CaptureRobotState(), new PlanPreferences(), _ => { });
            Assert.IsTrue(session.Client.IsPlanning);
            ((FakeRobotModel)left.Model).Positions[0] = 0.7f;
            for (int frame = 0; frame < 5; frame++) session.Collisions.Tick();

            Assert.AreEqual(1, session.Collisions.RequestsSent, "A request now would only wait behind the plan.");
            Assert.AreEqual(1, session.Collisions.Indicator.ActiveCount, "What was known stays on show meanwhile.");
        }

        [Test]
        public void Unregistering_TakesTheTintsAway()
        {
            answers["left"] = Colliding(("left_link2", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));
            TickAll();
            LinkCollisionIndicator indicator = plugin.SessionFor(left).Collisions.Indicator;
            Assert.AreEqual(1, indicator.ActiveCount);

            ((IEruptPlugin)plugin).OnUnregister(plugin.Context);

            Assert.AreEqual(0, indicator.ActiveCount, "Nobody is asking MoveIt any more.");
            Assert.IsFalse(VisualOf(Find(left, "left_link2")).HasPropertyBlock());
        }

        [UnityTest]
        public IEnumerator ThePlugin_KeepsTheDisplayUpToDate_ByItself()
        {
            answers["third"] = Colliding(("ros3_hand", ContactInformationMsg.ROBOT_LINK, "table", ContactInformationMsg.WORLD_OBJECT));
            LinkCollisionIndicator indicator = plugin.SessionFor(third).Collisions.Indicator;

            plugin.enabled = true;
            float deadline = Time.realtimeSinceStartup + 10f;
            while (indicator.ActiveCount == 0 && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(indicator.IsIndicating(Find(third, "third_hand")), "Nothing has to tick the monitor: the plugin does.");

            answers["third"] = Clear();
            ((FakeRobotModel)third.Model).Positions[0] = 0.3f;
            deadline = Time.realtimeSinceStartup + 10f;
            while (indicator.ActiveCount > 0 && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.AreEqual(0, indicator.ActiveCount);
        }

        // ---- helpers ------------------------------------------------------------------------

        private void TickAll()
        {
            foreach (MoveItRobotSession session in plugin.Sessions) session.Collisions.Tick();
        }

        private static GetStateValidityResponse Clear() => new GetStateValidityResponse { valid = true };

        private static GetStateValidityResponse Colliding(params (string body1, uint type1, string body2, uint type2)[] contacts) =>
            new GetStateValidityResponse
            {
                valid = false,
                contacts = contacts.Select(c => new ContactInformationMsg
                {
                    contact_body_1 = c.body1, body_type_1 = c.type1, contact_body_2 = c.body2, body_type_2 = c.type2
                }).ToArray()
            };

        private static Transform Find(RobotInstance robot, string link) =>
            robot.GetComponentsInChildren<Transform>(true).First(t => t.name == link);

        private static Renderer VisualOf(Transform link) => link.Find(link.name + " visual").GetComponent<Renderer>();

        private static Transform Link(Transform parent, string name, bool visible)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<ArticulationBody>().jointType = ArticulationJointType.RevoluteJoint;
            if (visible)
            {
                GameObject visual = GameObject.CreatePrimitive(PrimitiveType.Cube);
                visual.name = name + " visual";
                Object.DestroyImmediate(visual.GetComponent<Collider>());
                visual.transform.SetParent(go.transform, false);
            }
            return go.transform;
        }
    }
}
