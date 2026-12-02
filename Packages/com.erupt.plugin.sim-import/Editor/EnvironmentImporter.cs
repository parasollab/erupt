using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Erupt.Plugins.SimImport.Editor
{
    /// <summary>What an environment import produced.</summary>
    public sealed class EnvironmentImportResult
    {
        public EnvironmentImportReport Report = new EnvironmentImportReport();
        /// <summary>The environment was written. False when the import stopped before that; the report says why.</summary>
        public bool Succeeded;
        public EnvironmentBundle Bundle;
        public string Folder = "";
        public string PrefabPath = "";
        /// <summary>The scene, when one was asked for and could be made.</summary>
        public string ScenePath = "";
        public string ReportPath = "";
        public string SettingsPath = "";
    }

    /// <summary>
    /// Turns an environment bundle (the output of this package's Python converter for a USD
    /// file, a MuJoCo model or a running Isaac Lab scene) into ERUPT assets: an environment
    /// prefab whose fixed bodies are MoveIt collision objects and whose loose bodies are
    /// grabbable ones, its meshes and materials, a report, and optionally a scene with ERUPT
    /// robots where the simulator's robots stood. Importing again into the same folder updates
    /// the assets in place, so their GUIDs, and the scenes that use them, stay valid.
    /// </summary>
    /// <remarks>
    /// The window is <c>ERUPT &gt; Environments &gt; Import Simulation Environment…</c>. From the
    /// command line (editor closed):
    /// <code>
    /// Unity -batchmode -quit -projectPath . -executeMethod Erupt.Plugins.SimImport.Editor.EnvironmentImporter.RunFromCommandLine \
    ///   -bundle path/to/bundle [-name Kitchen] [-out Assets/Environments] [-scene [Assets/Scenes/Kitchen.unity]] \
    ///   [-robot simRobot[:arm]=Assets/…/Robot.prefab] ...
    /// </code>
    /// See <see cref="SettingsFromArguments"/>.
    /// </remarks>
    public static class EnvironmentImporter
    {
        /// <summary>
        /// Import (or update) the environment the settings describe. Never throws for a bundle
        /// it cannot handle: the result's report says what is wrong and whether anything was written.
        /// </summary>
        public static EnvironmentImportResult Run(EnvironmentImportSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var result = new EnvironmentImportResult();
            EnvironmentImportReport report = result.Report;

            EnvironmentBundle bundle = EnvironmentBundle.Load(settings.bundlePath, out string error);
            string name = settings.ResolvedName(bundle);
            report.Title = $"Environment import: {name}";
            if (bundle == null)
            {
                report.Problem(error);
                Debug.LogWarning($"[SimImport] {name}: nothing written. {error}");
                return result;
            }
            result.Bundle = bundle;

            string parent = NormaliseFolder(settings.outputFolder);
            if (parent == null)
            {
                report.Problem($"The output folder '{settings.outputFolder}' is not inside this project's Assets folder.");
                return result;
            }
            string[] missingTags = new[] { EnvironmentPrefabBuilder.SelectableTag, EnvironmentPrefabBuilder.SnapSurfaceTag }
                .Where(tag => !UnityEditorInternal.InternalEditorUtility.tags.Contains(tag)).ToArray();
            if (missingTags.Length > 0)
            {
                report.Problem($"The project has no tag '{string.Join("', '", missingTags)}'. Run ERUPT > Project Setup and press Fix, then import again.");
                return result;
            }

            string folder = $"{parent}/{name}";
            result.Folder = folder;
            result.PrefabPath = $"{folder}/{name}.prefab";
            result.ReportPath = $"{folder}/{name}.import.md";
            result.SettingsPath = $"{folder}/{name}.import.json";

            try
            {
                Directory.CreateDirectory(folder);
                RunInto(settings, bundle, name, result);
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                report.Problem(e.Message);
            }
            finally
            {
                File.WriteAllText(result.ReportPath, report.ToMarkdown());
                AssetDatabase.ImportAsset(result.ReportPath);
            }
            Debug.Log($"[SimImport] {report.Title}: {(result.Succeeded ? "written to " + folder : "nothing written")}. {report.Summary} Report: {result.ReportPath}");
            return result;
        }

        private static void RunInto(EnvironmentImportSettings settings, EnvironmentBundle bundle, string name, EnvironmentImportResult result)
        {
            EnvironmentImportReport report = result.Report;
            string folder = result.Folder;
            bool updating = File.Exists(result.PrefabPath);

            report.Found($"Source: {bundle.source.kind} `{bundle.source.file}` ({bundle.source.generator}); {bundle.bodies.Length} bodies, " +
                         $"{bundle.robots.Length} robot{(bundle.robots.Length == 1 ? "" : "s")}, {bundle.materials.Length} material{(bundle.materials.Length == 1 ? "" : "s")}.");
            foreach (string warning in bundle.warnings) report.Warn("Converter: " + warning);
            foreach (BodyChoice choice in settings.bodies)
                if (!bundle.bodies.Any(body => body.id == choice.id))
                    report.Warn($"The settings name a body '{choice.id}' that the environment does not have.");

            var assets = new EnvironmentAssetWriter(bundle, folder, settings, report);
            var built = new List<BuiltBody>();
            GameObject root = null;
            GameObject prefab;
            try
            {
                // Textures are imported one by one as the materials ask for them: a batch
                // (StartAssetEditing) would put the imports off and leave the materials without them.
                assets.WriteMaterials();
                root = EnvironmentPrefabBuilder.Build(bundle, settings, assets, report, name, built);
                assets.ApplyReadableFlags();
                AssetDatabase.SaveAssets();
                prefab = PrefabUtility.SaveAsPrefabAsset(root, result.PrefabPath, out bool saved);
                if (!saved)
                {
                    report.Problem($"Could not save the environment prefab '{result.PrefabPath}'.");
                    return;
                }
            }
            finally
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
            }

            int removed = assets.RemoveStale();
            if (removed > 0) report.Found($"Removed {removed} asset{(removed == 1 ? "" : "s")} of the earlier import that the environment no longer has.");

            File.WriteAllText(result.SettingsPath, EditorJsonUtility.ToJson(settings, true) + "\n");
            AssetDatabase.ImportAsset(result.SettingsPath);
            AssetDatabase.SaveAssets();
            result.Succeeded = true;
            report.Found(updating ? "Updated in place: the prefab, its meshes and its materials keep their GUIDs." : "Created the prefab, its meshes and its materials.");
            report.Written.Add(result.PrefabPath);
            report.Written.Add(result.SettingsPath);
            report.Written.Add(result.ReportPath);

            if (settings.makeScene)
            {
                string scene = EnvironmentSceneBuilder.Build(bundle, settings, name, prefab, built, report);
                if (scene != null)
                {
                    result.ScenePath = scene;
                    report.Written.Add(scene);
                }
            }
            else if (bundle.robots.Length > 0)
                report.Sections.Add("## Robots\n\nNo scene was asked for. The simulator's robots and where they stood are in the bundle; " +
                                    "import with **Make a scene** to have ERUPT robots placed there.\n");
        }

        // "Assets/x" without a trailing slash; null when the folder is elsewhere.
        private static string NormaliseFolder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return null;
            string path = folder.Replace('\\', '/').Trim().TrimEnd('/');
            string project = Path.GetFullPath(".").Replace('\\', '/').TrimEnd('/') + "/";
            if (Path.IsPathRooted(path))
            {
                string full = Path.GetFullPath(path).Replace('\\', '/');
                if (!full.StartsWith(project, StringComparison.OrdinalIgnoreCase)) return null;
                path = full.Substring(project.Length);
            }
            return path == "Assets" || path.StartsWith("Assets/", StringComparison.Ordinal) ? path : null;
        }

        /// <summary>The settings of an earlier import of this environment, if its folder holds them; null otherwise.</summary>
        public static EnvironmentImportSettings LoadSavedSettings(string outputFolder, string name)
        {
            string path = $"{(outputFolder ?? "").TrimEnd('/')}/{name}/{name}.import.json";
            if (!File.Exists(path)) return null;
            var settings = new EnvironmentImportSettings();
            try { EditorJsonUtility.FromJsonOverwrite(File.ReadAllText(path), settings); }
            catch (ArgumentException) { return null; }
            return settings;
        }

        // ---------------------------------------------------------------------------------
        // Command line

        /// <summary>The batch entry point; see the class remarks. Exits with an error when the environment could not be written.</summary>
        public static void RunFromCommandLine()
        {
            string[] args = System.Environment.GetCommandLineArgs();
            var settings = new EnvironmentImportSettings();
            string file = Argument(args, "-settings");
            if (file != null) EditorJsonUtility.FromJsonOverwrite(File.ReadAllText(file), settings);
            settings = SettingsFromArguments(args, settings);

            string input = Argument(args, "-input");
            if (input != null)
            {
                string converted = PythonConverter.Convert(input, Argument(args, "-python"), Argument(args, "-converterArguments"), out string log);
                if (converted == null) throw new InvalidOperationException("The converter failed:\n" + log);
                settings.bundlePath = converted;
            }

            EnvironmentImportResult result = Run(settings);
            foreach (string problem in result.Report.Texts(ImportLevel.Problem)) Debug.LogWarning($"[SimImport] {problem}");
            if (!result.Succeeded || (settings.makeScene && string.IsNullOrEmpty(result.ScenePath)))
                throw new InvalidOperationException("The environment import did not finish. See " +
                    (string.IsNullOrEmpty(result.ReportPath) ? "the log." : result.ReportPath));
        }

        /// <summary>
        /// Settings from command-line arguments, on top of <paramref name="settings"/>:
        /// <c>-bundle folder -name -out folder -scene [path] -template scene -publishGround
        /// -noRobotBases -noPedestals -skip a,b -static a,b -movable a,b -ground a,b -noPublish a,b
        /// -publish a,b -robot simRobot[:arm]=prefabPath[@yawDegrees]</c> (<c>-robot</c> may be
        /// given several times).
        /// </summary>
        public static EnvironmentImportSettings SettingsFromArguments(string[] args, EnvironmentImportSettings settings)
        {
            settings.bundlePath = Argument(args, "-bundle") ?? settings.bundlePath;
            settings.name = Argument(args, "-name") ?? settings.name;
            settings.outputFolder = Argument(args, "-out") ?? settings.outputFolder;
            settings.templateScenePath = Argument(args, "-template") ?? settings.templateScenePath;
            if (Array.IndexOf(args, "-publishGround") >= 0) settings.publishGround = true;
            if (Array.IndexOf(args, "-noRobotBases") >= 0) settings.keepRobotBases = false;
            if (Array.IndexOf(args, "-noPedestals") >= 0) settings.addPedestals = false;

            int scene = Array.IndexOf(args, "-scene");
            if (scene >= 0)
            {
                settings.makeScene = true;
                if (scene + 1 < args.Length && !args[scene + 1].StartsWith("-")) settings.scenePath = args[scene + 1];
            }

            var bodies = settings.bodies.ToList();
            BodyChoice Choice(string id)
            {
                BodyChoice choice = bodies.FirstOrDefault(c => c.id == id);
                if (choice == null) bodies.Add(choice = new BodyChoice { id = id });
                return choice;
            }
            foreach (string role in new[] { "skip", "static", "movable", "ground" })
                foreach (string id in Names(Argument(args, "-" + role))) Choice(id).role = role;
            foreach (string id in Names(Argument(args, "-noPublish"))) Choice(id).publish = PublishChoice.No;
            foreach (string id in Names(Argument(args, "-publish"))) Choice(id).publish = PublishChoice.Yes;
            settings.bodies = bodies.ToArray();

            var robots = settings.robots.ToList();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] != "-robot") continue;
                string[] sides = args[i + 1].Split(new[] { '=' }, 2);
                if (sides.Length != 2) throw new ArgumentException($"-robot: '{args[i + 1]}' is not simRobot[:arm]=prefabPath.");
                string[] sim = sides[0].Split(new[] { ':' }, 2);
                string[] target = sides[1].Split(new[] { '@' }, 2);
                var choice = new RobotChoice { robot = sim[0].Trim(), arm = sim.Length > 1 ? sim[1].Trim() : "", prefabPath = target[0].Trim() };
                if (target.Length > 1 && !float.TryParse(target[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out choice.yawOffsetDegrees))
                    throw new ArgumentException($"-robot: '{target[1]}' is not a number of degrees.");
                robots.RemoveAll(r => r.robot == choice.robot && r.arm == choice.arm);
                robots.Add(choice);
            }
            settings.robots = robots.ToArray();
            return settings;
        }

        private static string[] Names(string list) =>
            list == null ? Array.Empty<string>() : list.Split(',').Select(n => n.Trim()).Where(n => n.Length > 0).ToArray();

        private static string Argument(string[] args, string flag)
        {
            int i = Array.IndexOf(args, flag);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
