#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.RobotSwitch;
using Erupt.Robot;
using Erupt.Ros;
using Erupt.Ros.Tests;
using Erupt.Ui;
using RosMessageTypes.EruptInterfaces;

namespace Erupt.App.Modules.Tests
{
    /// <summary>
    /// A switch as a scene has it: the ERUPT root, the planning, pick-and-place and
    /// demonstration plugins, a shipped robot, and the robot-switch plugin listing the shipped
    /// robots. The robot's manager reports another robot as ready; the robot in the scene is
    /// then that robot, the other plugins took the change, and the Robot tab offers the way back.
    /// </summary>
    public class RobotSwitchSceneTests
    {
        private const string RootPrefab = "Packages/com.erupt.core/Prefabs/EruptCore.prefab";
        private static readonly string[] Plugins =
        {
            "Packages/com.erupt.plugin.moveit/Prefabs/MoveItPlugin.prefab",
            "Packages/com.erupt.plugin.mtc/Prefabs/MtcPlugin.prefab",
            "Packages/com.erupt.plugin.demonstration/Prefabs/DemonstrationCollectionPlugin.prefab"
        };

        private readonly List<GameObject> spawned = new();
        private readonly List<string> exceptions = new();

        private void OnLog(string message, string stack, LogType type)
        {
            if (type == LogType.Exception) exceptions.Add(message + "\n" + stack);
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            foreach (RobotInstance robot in RobotRegistry.Default.All.ToArray())
                if (robot != null) Object.DestroyImmediate(robot.gameObject);
            foreach (GameObject go in spawned) if (go != null) Object.DestroyImmediate(go);
            spawned.Clear();
            foreach (RobotOwned owned in Object.FindObjectsByType<RobotOwned>(FindObjectsSortMode.None))
                if (owned != null) Object.DestroyImmediate(owned.gameObject);
            RosBus.Reset();
            RobotRegistry.Default.SetBus(null);
            UserSettings.Store = null;
            LogAssert.ignoreFailingMessages = false;
        }

        [UnityTest]
        public IEnumerator TheManagerReportsAnotherRobot_AndTheSceneHasIt()
        {
            // The shipped robots, by what their ROS side calls them.
            List<RobotInstance> prefabs = AssetDatabase.FindAssets("t:RobotProfile", new[] { "Packages" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Select(path => AssetDatabase.LoadAssetAtPath<RobotInstance>(path.Substring(0, path.Length - ".asset".Length) + ".prefab"))
                .Where(prefab => prefab != null && prefab.Profile != null && !string.IsNullOrEmpty(prefab.Profile.rosRobotName))
                .OrderBy(prefab => prefab.Profile.rosRobotName, System.StringComparer.Ordinal).ToList();
            Assume.That(prefabs.Count >= 2, "Fewer than two robots are in this project.");
            var rootPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(RootPrefab);
            Assume.That(rootPrefab != null && Plugins.All(path => AssetDatabase.LoadAssetAtPath<GameObject>(path) != null),
                "The ERUPT root or a plugin prefab is not in this project.");
            RobotInstance first = prefabs[0], second = prefabs[1];

            var bus = new FakeRosBus();
            RosBus.Override(bus);
            UserSettings.Store = new MemoryUserSettingsStore();
            // A root without a camera, a rig or a ROS side says so in the log; exceptions are still counted.
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += OnLog;

            var holder = new GameObject("holder");
            holder.SetActive(false);
            RobotInstance robot = Object.Instantiate(first, new Vector3(0.5f, 0f, 1f), Quaternion.Euler(0f, 90f, 0f), holder.transform);
            robot.Configure("robot", "", first.Profile);
            robot.transform.SetParent(null, true);
            Object.DestroyImmediate(holder);

            foreach (string path in Plugins) spawned.Add(Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path)));
            var pluginGo = new GameObject("RobotSwitchPlugin");
            pluginGo.SetActive(false);
            var plugin = pluginGo.AddComponent<RobotSwitchPlugin>();
            plugin.Robots.AddRange(prefabs);
            pluginGo.SetActive(true);
            spawned.Add(pluginGo);
            GameObject root = Object.Instantiate(rootPrefab);
            spawned.Add(root);
            for (int i = 0; i < 3; i++) yield return null;

            var rig = root.GetComponent<TierUiRig>();
            PanelTab tab = rig.TierThree.Tabs.FirstOrDefault(t => t.Id == RobotSwitchPlugin.TabId);
            Assert.IsNotNull(tab, "The Robot tab is on the strip.");
            Assert.AreEqual(0, tab.Content.GetComponentsInChildren<UnityEngine.UI.Selectable>(true).Length, "Nothing to press before a manager is heard from.");

            string[] names = prefabs.Select(prefab => prefab.Profile.rosRobotName).ToArray();
            bus.Inbound("/robot_manager/status", new RobotManagerStatusMsg(first.Profile.rosRobotName, "ready", names));
            yield return null;
            Assert.AreSame(robot, RobotRegistry.Default.Active, "The scene already has the robot the manager runs.");
            Assert.AreEqual(2, tab.Content.GetComponentsInChildren<UnityEngine.UI.Selectable>(true).Length, "Which robot, and Switch.");

            bus.Inbound("/robot_manager/status", new RobotManagerStatusMsg(second.Profile.rosRobotName, "ready", names));
            yield return new WaitForFixedUpdate();
            for (int i = 0; i < 3; i++) yield return null;

            Assert.AreEqual(1, RobotRegistry.Default.All.Count);
            RobotInstance replaced = RobotRegistry.Default.Active;
            Assert.IsTrue(robot == null, "The old robot is gone.");
            Assert.AreSame(second.Profile, replaced.Profile);
            Assert.AreEqual("robot", replaced.Id);
            Assert.That(Vector3.Distance(new Vector3(0.5f, 0f, 1f), replaced.transform.position), Is.LessThan(1e-3f));
            Assert.IsNotNull(replaced.Model, "The new robot can be driven.");
            Assert.IsNotEmpty(replaced.Model.GetJointStateNames());
            Assert.IsEmpty(replaced.Validate(), "The new robot is a complete robot.");
            Assert.IsEmpty(Object.FindObjectsByType<RobotOwned>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(owned => owned.Owner == null).Select(owned => owned.name), "Nothing of the old robot is left in the scene.");
            Assert.AreEqual(2, tab.Content.GetComponentsInChildren<UnityEngine.UI.Selectable>(true).Length, "The way back is offered.");
            Assert.IsEmpty(exceptions, "No plugin threw while the robot was replaced.");
        }
    }
}
#endif
