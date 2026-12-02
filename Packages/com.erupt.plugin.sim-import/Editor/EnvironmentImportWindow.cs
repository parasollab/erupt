using System.Collections.Generic;
using System.IO;
using System.Linq;
using Erupt.Robot;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Erupt.Plugins.SimImport.Editor
{
    /// <summary>
    /// ERUPT > Environments > Import Simulation Environment…: pick a USD file, a MuJoCo model or
    /// a bundle folder, look at what is in it, say what each body is and which ERUPT robot
    /// stands in for each simulator arm, and import. See <see cref="EnvironmentImporter"/>.
    /// </summary>
    public class EnvironmentImportWindow : EditorWindow
    {
        private static readonly string[] RoleLabels = { "as converted", "fixed", "loose", "ground", "leave out" };
        private static readonly string[] RoleValues = { "", "static", "movable", "ground", "skip" };
        private static readonly string[] PublishLabels = { "default", "yes", "no" };

        [SerializeField] private EnvironmentImportSettings settings = new EnvironmentImportSettings();
        [SerializeField] private string source = "";
        [SerializeField] private string converterArguments = "";
        [SerializeField] private bool openSceneAfterwards = true;
        [SerializeField] private bool showBodies = true;

        private EnvironmentBundle bundle;
        private string sourceMessage = "";
        private MessageType sourceMessageType = MessageType.None;
        private EnvironmentImportReport report;
        private string reportHeading;
        private EnvironmentImportResult lastResult;
        private Vector2 scroll;
        private List<string> robotPrefabs;

        [MenuItem("ERUPT/Environments/Import Simulation Environment…", priority = 0)]
        public static void Open()
        {
            var window = GetWindow<EnvironmentImportWindow>(true, "ERUPT Simulation Import");
            window.minSize = new Vector2(620f, 640f);
        }

        private void OnEnable()
        {
            // The bundle itself is not serialised; read it again after a domain reload.
            if (bundle == null && EnvironmentBundle.IsBundle(settings.bundlePath))
                bundle = EnvironmentBundle.Load(settings.bundlePath, out _);
        }

        private void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            DrawSource();
            if (bundle != null)
            {
                EditorGUILayout.Space();
                DrawEnvironment();
                EditorGUILayout.Space();
                DrawRobots();
                EditorGUILayout.Space();
                DrawImport();
            }
            DrawReport();
            EditorGUILayout.EndScrollView();
        }

        // ---------------------------------------------------------------------------------

        private void DrawSource()
        {
            EditorGUILayout.LabelField("Simulator environment", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                source = EditorGUILayout.TextField(new GUIContent("Source",
                    "A USD file (.usd, .usda, .usdc, .usdz), a MuJoCo model (.xml, .mjb), or a bundle folder written by the converter " +
                    "(for example by the Isaac Lab export script on another machine)."), source);
                if (GUILayout.Button("File…", GUILayout.Width(52f)))
                {
                    string picked = EditorUtility.OpenFilePanelWithFilters("Simulator environment", StartFolder(),
                        new[] { "USD and MuJoCo", "usd,usda,usdc,usdz,xml,mjcf,mjb", "All files", "*" });
                    if (!string.IsNullOrEmpty(picked)) source = picked;
                    GUI.FocusControl(null);
                }
                if (GUILayout.Button("Folder…", GUILayout.Width(62f)))
                {
                    string picked = EditorUtility.OpenFolderPanel("Environment bundle", StartFolder(), "");
                    if (!string.IsNullOrEmpty(picked)) source = picked;
                    GUI.FocusControl(null);
                }
            }

            bool isFile = File.Exists(source);
            if (isFile)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    string python = EditorGUILayout.TextField(new GUIContent("Python",
                        "The interpreter that runs the converter: the full path of a Python 3.10 or newer with numpy, scipy and usd-core (USD) or mujoco (MuJoCo). " +
                        "Remembered on this machine."), PythonConverter.Python);
                    if (python != PythonConverter.Python) PythonConverter.Python = python;
                    if (GUILayout.Button("Check", GUILayout.Width(52f)))
                    {
                        bool fine = PythonConverter.Check(PythonConverter.Python, source, out sourceMessage);
                        sourceMessageType = fine ? MessageType.Info : MessageType.Warning;
                    }
                }
                converterArguments = EditorGUILayout.TextField(new GUIContent("Converter options",
                    "Passed to the converter as they are, for example: --robot /World/Arm --skip /World/Lights --body /World/Kitchen. " +
                    "See the package documentation for the list."), converterArguments);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                GUI.enabled = isFile || Directory.Exists(source);
                if (GUILayout.Button(isFile ? "Convert and Read" : "Read", GUILayout.Height(24f))) ReadSource(isFile);
                GUI.enabled = true;
            }
            if (!string.IsNullOrEmpty(sourceMessage)) EditorGUILayout.HelpBox(sourceMessage, sourceMessageType);
        }

        private string StartFolder() =>
            string.IsNullOrEmpty(source) ? "" : Directory.Exists(source) ? source : Path.GetDirectoryName(source) ?? "";

        private void ReadSource(bool convert)
        {
            bundle = null;
            report = null;
            string folder = source;
            if (convert)
            {
                EditorUtility.DisplayProgressBar("ERUPT Simulation Import", "Converting " + Path.GetFileName(source) + "…", 0.3f);
                try { folder = PythonConverter.Convert(source, PythonConverter.Python, converterArguments, out sourceMessage); }
                finally { EditorUtility.ClearProgressBar(); }
                if (folder == null)
                {
                    sourceMessageType = MessageType.Error;
                    PythonConverter.Check(PythonConverter.Python, source, out string hint);
                    sourceMessage = (sourceMessage.Trim() + "\n" + hint).Trim();
                    return;
                }
            }

            bundle = EnvironmentBundle.Load(folder, out string error);
            if (bundle == null)
            {
                sourceMessage = error;
                sourceMessageType = MessageType.Error;
                return;
            }
            sourceMessageType = MessageType.Info;
            sourceMessage = (convert ? sourceMessage.Trim() + "\n" : "") +
                            $"{bundle.bodies.Length} bodies, {bundle.robots.Length} robot(s), {bundle.materials.Length} material(s), from {bundle.source.kind} {bundle.source.file}.";

            // An environment imported before brings its choices back.
            string output = string.IsNullOrWhiteSpace(settings.outputFolder) ? "Assets/Environments" : settings.outputFolder;
            var fresh = new EnvironmentImportSettings { outputFolder = output };
            EnvironmentImportSettings saved = EnvironmentImporter.LoadSavedSettings(output, fresh.ResolvedName(bundle));
            settings = saved ?? fresh;
            settings.bundlePath = folder;
            settings.outputFolder = output;
            if (string.IsNullOrWhiteSpace(settings.name)) settings.name = bundle.name;
        }

        private void DrawEnvironment()
        {
            EditorGUILayout.LabelField("Environment", EditorStyles.boldLabel);
            settings.name = EditorGUILayout.TextField(new GUIContent("Name", "Name of the environment's folder, prefab and scene."), settings.name);
            using (new EditorGUILayout.HorizontalScope())
            {
                settings.outputFolder = EditorGUILayout.TextField(new GUIContent("Output folder", "The environment gets a folder of its own under this one."), settings.outputFolder);
                if (GUILayout.Button("…", GUILayout.Width(28f)))
                {
                    string picked = EditorUtility.OpenFolderPanel("Output folder", "Assets", "");
                    if (!string.IsNullOrEmpty(picked)) settings.outputFolder = Relative(picked);
                    GUI.FocusControl(null);
                }
            }
            settings.publishGround = EditorGUILayout.Toggle(new GUIContent("Ground in planning scene",
                "Send the ground to MoveIt as well. Off by default: a robot that stands on a published floor starts in collision with it."), settings.publishGround);
            settings.keepRobotBases = EditorGUILayout.Toggle(new GUIContent("Keep robot bases",
                "Show what a simulator robot has besides its arms (a mobile base, a stand) as scenery."), settings.keepRobotBases);

            showBodies = EditorGUILayout.Foldout(showBodies, $"Bodies ({bundle.bodies.Length})", true);
            if (!showBodies) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Body", EditorStyles.miniBoldLabel, GUILayout.MinWidth(180f));
                GUILayout.Label("Converted as", EditorStyles.miniBoldLabel, GUILayout.Width(90f));
                GUILayout.Label("Import as", EditorStyles.miniBoldLabel, GUILayout.Width(110f));
                GUILayout.Label("Planning scene", EditorStyles.miniBoldLabel, GUILayout.Width(90f));
            }
            var choices = settings.bodies.ToList();
            bool changed = false;
            foreach (BundleBody body in bundle.bodies)
            {
                BodyChoice choice = choices.FirstOrDefault(c => c.id == body.id);
                int role = Mathf.Max(0, System.Array.IndexOf(RoleValues, choice != null ? choice.role : ""));
                int publish = choice != null ? (int)choice.publish : 0;
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(new GUIContent(body.id, body.sourcePath), GUILayout.MinWidth(180f));
                    GUILayout.Label(string.IsNullOrEmpty(body.robot) ? Label(body.role) : "robot base", GUILayout.Width(90f));
                    int newRole = EditorGUILayout.Popup(role, RoleLabels, GUILayout.Width(110f));
                    int newPublish = EditorGUILayout.Popup(publish, PublishLabels, GUILayout.Width(90f));
                    if (newRole == role && newPublish == publish) continue;
                    if (choice == null) choices.Add(choice = new BodyChoice { id = body.id });
                    choice.role = RoleValues[newRole];
                    choice.publish = (PublishChoice)newPublish;
                    changed = true;
                }
            }
            if (changed)
                settings.bodies = choices.Where(c => !string.IsNullOrEmpty(c.role) || c.publish != PublishChoice.Default).ToArray();
        }

        private static string Label(string role) => role == "static" ? "fixed" : role == "movable" ? "loose" : role;

        private void DrawRobots()
        {
            EditorGUILayout.LabelField("Scene and robots", EditorStyles.boldLabel);
            settings.makeScene = EditorGUILayout.Toggle(new GUIContent("Make a scene",
                "Copy a template scene and put the environment and the robots in it. Without it only the environment prefab is made."), settings.makeScene);
            if (!settings.makeScene) return;

            var template = string.IsNullOrEmpty(settings.templateScenePath) ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(settings.templateScenePath);
            var pickedTemplate = (SceneAsset)EditorGUILayout.ObjectField(new GUIContent("Template scene",
                "The scene that is copied: it brings the rig, the ERUPT root and the plugins. Empty = the Starter Scene sample of the ERUPT core package."),
                template, typeof(SceneAsset), false);
            if (pickedTemplate != template) settings.templateScenePath = pickedTemplate != null ? AssetDatabase.GetAssetPath(pickedTemplate) : "";
            settings.scenePath = EditorGUILayout.TextField(new GUIContent("Scene", "Where the scene is written. Empty = Assets/Scenes/<Name>.unity. An existing scene is left as it is."), settings.scenePath);
            settings.addPedestals = EditorGUILayout.Toggle(new GUIContent("Column under raised robots",
                "Put a plain column under a robot whose base hangs in the air: the simulator's own mounting is part of its robot and is not imported."), settings.addPedestals);
            openSceneAfterwards = EditorGUILayout.Toggle("Open the scene afterwards", openSceneAfterwards);

            if (bundle.robots.Length == 0)
            {
                EditorGUILayout.HelpBox("The environment has no robot. Drag robot prefabs into the scene afterwards.", MessageType.Info);
                return;
            }
            EditorGUILayout.LabelField("An ERUPT robot for each arm of the simulator's robots (empty = none):", EditorStyles.wordWrappedLabel);
            var choices = settings.robots.ToList();
            foreach (BundleRobot robot in bundle.robots)
            {
                if (robot.arms.Length == 0)
                {
                    EditorGUILayout.LabelField($"{robot.name}: no arm found");
                    continue;
                }
                foreach (BundleArm arm in robot.arms)
                {
                    RobotChoice choice = choices.FirstOrDefault(c => c.robot == robot.name && c.arm == arm.name);
                    GameObject current = choice != null && !string.IsNullOrEmpty(choice.prefabPath) ? AssetDatabase.LoadAssetAtPath<GameObject>(choice.prefabPath) : null;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        string label = robot.arms.Length > 1 ? $"{robot.name} {arm.name}" : robot.name;
                        var picked = (GameObject)EditorGUILayout.ObjectField(
                            new GUIContent(label, $"{arm.joints.Length} joints from {arm.baseLink} to {arm.tipLink}. The ERUPT robot's base link is put at {arm.baseLink}."),
                            current, typeof(GameObject), false);
                        if (GUILayout.Button("Robots ▾", GUILayout.Width(74f))) ShowRobotMenu(robot.name, arm.name);
                        float yaw = EditorGUILayout.FloatField(new GUIContent("", "Turn about the vertical in degrees, for a robot whose base frame is turned against the simulator model's."),
                            choice != null ? choice.yawOffsetDegrees : 0f, GUILayout.Width(44f));
                        GUILayout.Label("°", GUILayout.Width(12f));
                        if (picked != current || (choice != null && !Mathf.Approximately(yaw, choice.yawOffsetDegrees)) || (choice == null && yaw != 0f))
                        {
                            if (choice == null) choices.Add(choice = new RobotChoice { robot = robot.name, arm = arm.name });
                            choice.prefabPath = picked != null ? AssetDatabase.GetAssetPath(picked) : "";
                            choice.yawOffsetDegrees = yaw;
                            settings.robots = choices.ToArray();
                        }
                    }
                }
            }
        }

        // The robots in the project: prefabs with a RobotInstance, found through their profiles.
        private void ShowRobotMenu(string robot, string arm)
        {
            if (robotPrefabs == null)
            {
                robotPrefabs = new List<string>();
                foreach (string guid in AssetDatabase.FindAssets("t:RobotProfile"))
                {
                    string prefab = Path.ChangeExtension(AssetDatabase.GUIDToAssetPath(guid), ".prefab");
                    var candidate = AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
                    if (candidate != null && candidate.GetComponent<RobotInstance>() != null) robotPrefabs.Add(prefab);
                }
                robotPrefabs.Sort();
            }
            var menu = new GenericMenu();
            if (robotPrefabs.Count == 0) menu.AddDisabledItem(new GUIContent("No robot in the project (ERUPT > Robots > Robot Setup…)"));
            foreach (string prefab in robotPrefabs)
            {
                string path = prefab;
                menu.AddItem(new GUIContent(Path.GetFileNameWithoutExtension(path)), false, () =>
                {
                    var choices = settings.robots.ToList();
                    RobotChoice choice = choices.FirstOrDefault(c => c.robot == robot && c.arm == arm);
                    if (choice == null) choices.Add(choice = new RobotChoice { robot = robot, arm = arm });
                    choice.prefabPath = path;
                    settings.robots = choices.ToArray();
                    Repaint();
                });
            }
            menu.ShowAsContext();
        }

        private void DrawImport()
        {
            GUI.enabled = !string.IsNullOrWhiteSpace(settings.outputFolder);
            if (GUILayout.Button(new GUIContent("Import", "Write the environment's meshes, materials, prefab and report, and the scene if asked for."), GUILayout.Height(28f)))
            {
                lastResult = EnvironmentImporter.Run(settings);
                report = lastResult.Report;
                reportHeading = lastResult.Succeeded ? "Written: " + lastResult.PrefabPath : "Nothing was written";
                if (lastResult.Succeeded)
                    EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<GameObject>(lastResult.PrefabPath));
                if (lastResult.Succeeded && openSceneAfterwards && !string.IsNullOrEmpty(lastResult.ScenePath) &&
                    EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                    EditorSceneManager.OpenScene(lastResult.ScenePath, OpenSceneMode.Single);
            }
            GUI.enabled = true;
        }

        private void DrawReport()
        {
            if (report == null) return;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(reportHeading, EditorStyles.boldLabel);
            EditorGUILayout.LabelField(report.Summary);
            if (lastResult != null && !string.IsNullOrEmpty(lastResult.ReportPath) && GUILayout.Button("Show the report", GUILayout.Width(130f)))
                EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<Object>(lastResult.ReportPath));
            foreach (string text in report.Texts(ImportLevel.Problem)) EditorGUILayout.HelpBox(text, MessageType.Error);
            foreach (string text in report.Texts(ImportLevel.Warning)) EditorGUILayout.HelpBox(text, MessageType.Warning);
            foreach (string text in report.Texts(ImportLevel.Found)) EditorGUILayout.LabelField("• " + text, EditorStyles.wordWrappedLabel);
        }

        // Paths inside the project are kept relative to it, so settings travel with the project.
        private static string Relative(string path)
        {
            string project = Path.GetFullPath(".").Replace('\\', '/').TrimEnd('/') + "/";
            path = path.Replace('\\', '/');
            return path.StartsWith(project) ? path.Substring(project.Length) : path;
        }
    }
}
