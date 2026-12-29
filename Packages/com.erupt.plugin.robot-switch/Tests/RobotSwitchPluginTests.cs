using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Unity.Robotics.ROSTCPConnector;
using Erupt.Environment;
using Erupt.Plugins;
using Erupt.Plugins.Tests;
using Erupt.Robot;
using Erupt.Robot.Tests;
using Erupt.Ros.Tests;
using RosMessageTypes.EruptInterfaces;

namespace Erupt.Plugins.RobotSwitch.Tests
{
    /// <summary>
    /// One plugin, three robots (left, right, third), each an "alpha" with a robot manager in
    /// its namespace on a fake bus: who is asked, when the robot in the scene is replaced, and
    /// what the replacement keeps.
    /// </summary>
    public class RobotSwitchPluginTests
    {
        private FakeRosBus bus;
        private RobotRegistry robots;
        private GameObject pluginGo, catalogue;
        private RobotSwitchPlugin plugin;
        private FakeUiHost ui;
        private float now;
        private readonly List<Object> made = new();

        [SetUp]
        public void SetUp()
        {
            bus = new FakeRosBus();
            now = 100f;
            RobotProfile alpha = Profile("alpha");
            robots = FakeRobots.Three(bus, profile: _ => alpha);
            Register(robots);
        }

        private void Register(RobotRegistry registry)
        {
            // Stand-ins for robot prefabs: under an inactive parent they are not robots of the scene.
            catalogue = new GameObject("catalogue");
            catalogue.SetActive(false);
            pluginGo = new GameObject("robot-switch");
            plugin = pluginGo.AddComponent<RobotSwitchPlugin>();
            plugin.Clock = () => now;
            foreach (string name in new[] { "alpha", "beta", "gamma" })
            {
                var go = new GameObject(name + " prefab");
                go.transform.SetParent(catalogue.transform);
                var template = go.AddComponent<RobotInstance>();
                template.Configure("", "", name == "alpha" ? robots.All[0].Profile : Profile(name));
                plugin.Robots.Add(template);
            }
            ui = new FakeUiHost();
            ((IEruptPlugin)plugin).OnRegister(new EruptContext { Ros = bus, Ui = ui, Robots = registry });
        }

        [TearDown]
        public void TearDown()
        {
            if (plugin != null && plugin.IsRegistered) ((IEruptPlugin)plugin).OnUnregister(plugin.Context);
            Object.DestroyImmediate(pluginGo);
            Object.DestroyImmediate(catalogue);
            FakeRobots.DestroyAll(robots);
            foreach (Object o in made) if (o != null) Object.DestroyImmediate(o);
            made.Clear();
        }

        private RobotProfile Profile(string rosRobotName)
        {
            var profile = ScriptableObject.CreateInstance<RobotProfile>();
            profile.rosRobotName = rosRobotName;
            made.Add(profile);
            return profile;
        }

        private void Status(string rosNamespace, string state, string active) =>
            bus.Inbound($"{rosNamespace}/robot_manager/status",
                new RobotManagerStatusMsg(active, state, new[] { "alpha", "beta", "delta" }));

        private FakeRosBus.FakeActionClient<SwitchRobotGoal, SwitchRobotResult, SwitchRobotFeedback> Client(string rosNamespace) =>
            bus.ActionClient<SwitchRobotGoal, SwitchRobotResult, SwitchRobotFeedback>($"{rosNamespace}/switch_robot");

        [Test]
        public void Switch_AsksTheRobotsOwnManager_AndTheSceneFollowsItsStatus()
        {
            RobotInstance left = robots.All[0], right = robots.All[1], third = robots.All[2];
            right.transform.SetPositionAndRotation(new Vector3(1f, 0f, 2f), Quaternion.Euler(0f, 90f, 0f));
            robots.SetActive(right);
            foreach (string id in FakeRobots.ThreeIds) Status("/" + id, "ready", "alpha");

            // Offered: what the manager and the plugin both know, without the robot it is ("delta" has no prefab, "gamma" no ROS side).
            CollectionAssert.AreEqual(new[] { "beta" }, plugin.Offered(right));
            plugin.Switch(right, "beta");
            Assert.AreEqual("beta", Client("/right").LastGoal.robot);
            Assert.IsNull(Client("/left").LastGoal);

            // Nothing changes while the manager is at it, whatever it names.
            Status("/right", "switching", "beta");
            plugin.Tick();
            Assert.AreSame(right, robots.All[1]);

            Status("/right", "ready", "beta");
            plugin.Tick();
            Assert.AreEqual(3, robots.All.Count);
            Assert.IsTrue(robots.TryGet("right", out RobotInstance replaced));
            Assert.AreNotSame(right, replaced);
            Assert.AreEqual("beta", replaced.Profile.rosRobotName);
            Assert.AreEqual("right", replaced.Namespace);
            Assert.That(Vector3.Distance(new Vector3(1f, 0f, 2f), replaced.transform.position), Is.LessThan(1e-4f));
            Assert.AreSame(replaced, robots.Active);
            Assert.IsFalse(right.gameObject.activeSelf);
            // The other robots are the ones they were, and the new one listens to the same manager.
            Assert.IsTrue(robots.TryGet("left", out RobotInstance stillLeft) && ReferenceEquals(stillLeft, left));
            Assert.IsTrue(robots.TryGet("third", out RobotInstance stillThird) && ReferenceEquals(stillThird, third));
            CollectionAssert.AreEqual(new[] { "alpha" }, plugin.Offered(replaced), "It knows what the manager last said.");
            Status("/right", "ready", "alpha");
            plugin.Tick();
            Assert.AreEqual("alpha", robots.All[2].Profile.rosRobotName, "The new robot hears the same manager.");
        }

        [Test]
        public void ASwitchMadeElsewhere_ReplacesTheRobot_AndWhatItHeldStays()
        {
            RobotInstance third = robots.All[2];
            var held = new GameObject("held").AddComponent<EnvironmentObject>();
            held.transform.SetParent(third.transform);
            made.Add(held.gameObject);

            Status("/third", "ready", "beta");
            plugin.Tick();

            Assert.IsTrue(robots.TryGet("third", out RobotInstance replaced));
            Assert.AreEqual("beta", replaced.Profile.rosRobotName);
            Assert.IsNull(held.transform.parent);
        }

        [Test]
        public void ARobotTheSceneHasNoPrefabFor_IsLeftAlone()
        {
            RobotInstance left = robots.All[0];
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("runs 'delta'"));
            Status("/left", "ready", "delta");
            plugin.Tick();
            plugin.Tick();
            Assert.AreSame(left, robots.All[0]);
        }

        [Test]
        public void Switch_Refuses_WithTheReason()
        {
            RobotInstance left = robots.All[0];
            LogAssert.ignoreFailingMessages = true;   // without a router a refusal is a warning in the log

            plugin.Switch(left, "beta");
            StringAssert.Contains("No robot manager", plugin.LastRefusal);

            Status("/left", "ready", "alpha");
            plugin.Switch(left, "delta");
            StringAssert.Contains("'delta' is not a robot", plugin.LastRefusal);

            left.AddBaseGuard(() => "The robot is executing a plan.");
            plugin.Switch(left, "beta");
            Assert.AreEqual("The robot is executing a plan.", plugin.LastRefusal);
            Assert.IsNull(Client("/left").LastGoal);

            // The manager stopped publishing: it is gone.
            now += 60f;
            Assert.IsEmpty(plugin.Offered(left));
        }

        [UnityTest]
        public IEnumerator AFailedSwitch_SaysWhatTheManagerSaid_AndCanBeAskedAgain()
        {
            RobotInstance left = robots.All[0];
            LogAssert.ignoreFailingMessages = true;
            Status("/left", "ready", "alpha");
            plugin.Switch(left, "beta");
            plugin.Switch(left, "beta");
            StringAssert.Contains("already", plugin.LastRefusal);

            Client("/left").Feedback(new SwitchRobotFeedback("save_scene"));
            StringAssert.Contains("save scene", plugin.StatusSummary);
            Client("/left").Accept().Complete(RosActionGoalStatus.Aborted,
                new SwitchRobotResult(false, "move_group of 'beta' did not come up. 'alpha' is running again.", "alpha"));
            for (int i = 0; i < 3; i++) yield return null;

            StringAssert.Contains("did not come up", plugin.LastRefusal);
            Assert.AreEqual("Robot: alpha", plugin.StatusSummary);
            plugin.Tick();
            Assert.AreSame(left, robots.All[0]);
        }

        [Test]
        public void OneRobotInTheRootNamespace_UsesTheAbsoluteNames()
        {
            TearDown();
            bus = new FakeRosBus();
            robots = FakeRobots.Single(bus, new FakeRobotModel("j1"), profile: Profile("alpha"));
            Register(robots);

            CollectionAssert.Contains(bus.Subscriptions, "/robot_manager/status");
            Assert.IsNotNull(Client(""));
            CollectionAssert.Contains(ui.Tabs, RobotSwitchPlugin.TabId);
            Assert.AreEqual("Robot", ui.TabsById[RobotSwitchPlugin.TabId].Label);
        }
    }
}
