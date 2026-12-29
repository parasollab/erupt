using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Erupt.Robot;

namespace Erupt.Plugins.RobotSwitch.Editor
{
    /// <summary>
    /// Lets a scene's robots be switched: puts the robot-switch plugin into the scene if it is
    /// not there and fills its list with every robot prefab of the project (a prefab with a
    /// <see cref="RobotInstance"/> beside its <see cref="RobotProfile"/>).
    /// <c>ERUPT &gt; Robots &gt; Add Robot Switching to Scene</c> does it for the open scene;
    /// <see cref="RunFromCommandLine"/> for a scene named on the command line:
    /// <code>
    /// Unity -batchmode -projectPath . -executeMethod Erupt.Plugins.RobotSwitch.Editor.RobotSwitchSceneSetup.RunFromCommandLine \
    ///       -scene Assets/Scenes/KitchenFR3.unity -quit
    /// </code>
    /// Running it again after a robot was added to the project brings the list up to date.
    /// </summary>
    public static class RobotSwitchSceneSetup
    {
        [MenuItem("ERUPT/Robots/Add Robot Switching to Scene", priority = 20)]
        private static void AddToOpenScene()
        {
            Scene scene = SceneManager.GetActiveScene();
            int count = Setup(scene);
            EditorUtility.DisplayDialog("Add Robot Switching to Scene",
                $"The robots of '{scene.name}' can now be switched between {count} robot(s). Save the scene to keep it.", "OK");
        }

        /// <summary>The batch entry point: <c>-scene path</c>. Saves the scene.</summary>
        public static void RunFromCommandLine()
        {
            string[] args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-scene");
            if (at < 0 || at + 1 >= args.Length) throw new ArgumentException("-scene <path of the scene> is missing.");
            Scene scene = EditorSceneManager.OpenScene(args[at + 1], OpenSceneMode.Single);
            int count = Setup(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new InvalidOperationException($"'{scene.path}' could not be saved.");
            Debug.Log($"[robot-switch] '{scene.path}': {count} robot(s) can be switched to.");
        }

        /// <summary>Add the plugin to a loaded scene and list the project's robots on it. Returns how many.</summary>
        public static int Setup(Scene scene)
        {
            RobotSwitchPlugin plugin = scene.GetRootGameObjects()
                .Select(root => root.GetComponentInChildren<RobotSwitchPlugin>(true)).FirstOrDefault(found => found != null);
            if (plugin == null)
            {
                var go = new GameObject("RobotSwitchPlugin");
                SceneManager.MoveGameObjectToScene(go, scene);
                Undo.RegisterCreatedObjectUndo(go, "Add Robot Switching");
                plugin = go.AddComponent<RobotSwitchPlugin>();
            }

            Undo.RecordObject(plugin, "List Robots");
            plugin.Robots.Clear();
            plugin.Robots.AddRange(ProjectRobots());
            EditorUtility.SetDirty(plugin);
            EditorSceneManager.MarkSceneDirty(scene);
            return plugin.Robots.Count;
        }

        // A robot's prefab lies beside its profile (Robot Setup writes them so): one per ROS robot name.
        private static List<RobotInstance> ProjectRobots()
        {
            var byName = new SortedDictionary<string, RobotInstance>(StringComparer.Ordinal);
            foreach (string profileGuid in AssetDatabase.FindAssets("t:RobotProfile"))
            {
                string profilePath = AssetDatabase.GUIDToAssetPath(profileGuid);
                var profile = AssetDatabase.LoadAssetAtPath<RobotProfile>(profilePath);
                if (profile == null || string.IsNullOrEmpty(profile.rosRobotName) || byName.ContainsKey(profile.rosRobotName)) continue;
                foreach (string prefabGuid in AssetDatabase.FindAssets("t:Prefab", new[] { Path.GetDirectoryName(profilePath).Replace('\\', '/') }))
                {
                    var robot = AssetDatabase.LoadAssetAtPath<RobotInstance>(AssetDatabase.GUIDToAssetPath(prefabGuid));
                    if (robot == null || robot.Profile != profile) continue;
                    byName[profile.rosRobotName] = robot;
                    break;
                }
            }
            return byName.Values.ToList();
        }
    }
}
