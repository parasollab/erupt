using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Erupt.Plugins.Correction.Editor
{
    /// <summary>
    /// Gives a scene its rollouts: makes a <see cref="RolloutLibrary"/> of the rollout files
    /// of a folder, puts the correction plugin into the scene if it is not there, and assigns
    /// the library to it. <c>ERUPT &gt; Rollouts &gt; Add Rollouts to Scene…</c> does it for the
    /// open scene; <see cref="RunFromCommandLine"/> for a scene named on the command line:
    /// <code>
    /// Unity -batchmode -projectPath . -executeMethod Erupt.Plugins.Correction.Editor.RolloutSceneSetup.RunFromCommandLine \
    ///       -scene Assets/Scenes/Kitchen.unity -rollouts Assets/Rollouts/Kitchen -quit
    /// </code>
    /// Running it again after files were added or removed brings the library up to date.
    /// </summary>
    public static class RolloutSceneSetup
    {
        public const string PluginPrefabPath = "Packages/com.erupt.plugin.correction/Prefabs/CorrectionPlugin.prefab";
        public const string LibraryFileName = "Rollouts.asset";

        [MenuItem("ERUPT/Rollouts/Add Rollouts to Scene…", priority = 0)]
        private static void AddToOpenScene()
        {
            string picked = EditorUtility.OpenFolderPanel("Folder of rollout files", "Assets", "");
            if (string.IsNullOrEmpty(picked)) return;

            string folder = ProjectRelative(picked);
            if (folder == null)
            {
                EditorUtility.DisplayDialog("Add Rollouts to Scene",
                    "The folder has to be inside this project's Assets folder, so that the rollouts are built into the app.", "OK");
                return;
            }

            try
            {
                Scene scene = SceneManager.GetActiveScene();
                int count = Setup(scene, folder);
                EditorUtility.DisplayDialog("Add Rollouts to Scene",
                    $"'{scene.name}' now offers {count} rollout(s) from {folder}. Save the scene to keep it.", "OK");
            }
            catch (InvalidOperationException e)
            {
                EditorUtility.DisplayDialog("Add Rollouts to Scene", e.Message, "OK");
            }
        }

        /// <summary>The batch entry point: <c>-scene path -rollouts folder</c>. Saves the scene.</summary>
        public static void RunFromCommandLine()
        {
            string[] args = Environment.GetCommandLineArgs();
            string scenePath = Argument(args, "-scene") ?? throw new ArgumentException("-scene <path of the scene> is missing.");
            string folder = Argument(args, "-rollouts") ?? throw new ArgumentException("-rollouts <folder of rollout files> is missing.");

            Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            int count = Setup(scene, folder.TrimEnd('/'));
            if (!EditorSceneManager.SaveScene(scene))
                throw new InvalidOperationException($"The scene {scenePath} could not be saved.");
            Debug.Log($"[correction] {scenePath} offers {count} rollout(s) from {folder}.");
        }

        /// <summary>
        /// Make or update the library of a folder of rollout files and give it to the scene's
        /// correction plugin, adding the plugin when the scene has none. Returns the number of
        /// rollouts; throws when the folder holds none or a file is not a rollout.
        /// </summary>
        public static int Setup(Scene scene, string folder)
        {
            RolloutLibrary library = BuildLibrary(folder);

            CorrectionPlugin plugin = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<CorrectionPlugin>(true))
                .FirstOrDefault();
            if (plugin == null)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PluginPrefabPath);
                if (prefab == null) throw new InvalidOperationException($"The plugin prefab is missing: {PluginPrefabPath}.");
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                plugin = instance.GetComponent<CorrectionPlugin>();
            }

            var serialized = new SerializedObject(plugin);
            serialized.FindProperty("library").objectReferenceValue = library;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorSceneManager.MarkSceneDirty(scene);
            return library.Count;
        }

        /// <summary>The library of a folder's rollout files (<c>Rollouts.asset</c> in that folder), made or brought up to date.</summary>
        public static RolloutLibrary BuildLibrary(string folder)
        {
            if (!AssetDatabase.IsValidFolder(folder))
                throw new InvalidOperationException($"{folder} is not a folder of this project.");

            AssetDatabase.Refresh();
            var files = new List<TextAsset>();
            foreach (string guid in AssetDatabase.FindAssets("t:TextAsset", new[] { folder }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                var file = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                if (!Rollout.TryParse(file.text, out _, out string problem))
                    throw new InvalidOperationException($"{path} is not a rollout file. {problem}");
                files.Add(file);
            }
            if (files.Count == 0) throw new InvalidOperationException($"{folder} holds no rollout files (.json).");
            files.Sort((a, b) => NaturalCompare(a.name, b.name));

            string libraryPath = $"{folder}/{LibraryFileName}";
            var library = AssetDatabase.LoadAssetAtPath<RolloutLibrary>(libraryPath);
            if (library == null)
            {
                library = ScriptableObject.CreateInstance<RolloutLibrary>();
                AssetDatabase.CreateAsset(library, libraryPath);
            }
            library.Set(files);
            EditorUtility.SetDirty(library);
            AssetDatabase.SaveAssets();
            return library;
        }

        // "2-…" before "10-…": numbers inside a name sort as numbers.
        private static int NaturalCompare(string a, string b)
        {
            string[] partsA = Regex.Split(a, "(\\d+)"), partsB = Regex.Split(b, "(\\d+)");
            for (int i = 0; i < Math.Min(partsA.Length, partsB.Length); i++)
            {
                int order = long.TryParse(partsA[i], out long numberA) && long.TryParse(partsB[i], out long numberB)
                    ? numberA.CompareTo(numberB)
                    : string.CompareOrdinal(partsA[i], partsB[i]);
                if (order != 0) return order;
            }
            return partsA.Length.CompareTo(partsB.Length);
        }

        private static string ProjectRelative(string absolute)
        {
            string project = Path.GetDirectoryName(Application.dataPath)?.Replace('\\', '/');
            absolute = absolute.Replace('\\', '/');
            if (project == null || !absolute.StartsWith(project + "/Assets", StringComparison.Ordinal)) return null;
            return absolute.Substring(project.Length + 1);
        }

        private static string Argument(string[] args, string name)
        {
            int at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }
    }
}
