using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Erupt.Environment;
using Erupt.Robot;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Erupt.Plugins.SimImport.Editor
{
    /// <summary>
    /// Makes an ERUPT scene around an imported environment: a copy of a template scene (the
    /// Starter Scene unless another is named) with the environment at the scene's world origin,
    /// an ERUPT robot where each chosen arm of the simulator's robots stood, and the rig beside
    /// the first robot.
    /// </summary>
    /// <remarks>
    /// The template is copied, not rebuilt: it holds the rig, the ERUPT root, the plugins and
    /// their wiring, which this tool has no business knowing. A robot keeps the planning frame of
    /// its prefab, so its ROS side believes it stands at the origin of its own world and needs no
    /// pose; the planning scene reaches each robot relative to that frame.
    /// </remarks>
    internal static class EnvironmentSceneBuilder
    {
        public const string CoreSampleName = "Starter Scene";
        public const string CorePackage = "com.erupt.core";
        public const string RigName = "XR Rig";
        public const string Tier3AnchorName = "Tier3Anchor";
        public const string PedestalSuffix = " pedestal";
        /// <summary>Where the user stands relative to a robot, in the robot root's frame: the Starter Scene's own distance.</summary>
        public const float StandOff = 1.1f;
        private const float PedestalRadius = 0.09f;

        /// <summary>The Starter Scene sample in the project, imported first if it is not; null when it cannot be had.</summary>
        public static string FindDefaultTemplate(EnvironmentImportReport report)
        {
            string found = StarterSceneInProject();
            if (found != null) return found;

            UnityEditor.PackageManager.UI.Sample sample = UnityEditor.PackageManager.UI.Sample.FindByPackage(CorePackage, "")
                .FirstOrDefault(candidate => candidate.displayName == CoreSampleName);
            if (!string.IsNullOrEmpty(sample.displayName) &&
                sample.Import(UnityEditor.PackageManager.UI.Sample.ImportOptions.HideImportWindow))
            {
                AssetDatabase.Refresh();
                found = StarterSceneInProject();
                if (found != null) report.Found($"Imported the {CoreSampleName} sample of {CorePackage} as the template.");
            }
            return found;
        }

        private static string StarterSceneInProject() =>
            AssetDatabase.FindAssets("StarterScene t:Scene", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => Path.GetFileName(path) == "StarterScene.unity")
                .OrderBy(path => path.Length)
                .FirstOrDefault();

        /// <summary>GUIDs a scene file refers to that the project does not hold.</summary>
        public static List<string> MissingReferences(string scenePath)
        {
            var missing = new List<string>();
            var seen = new HashSet<string>();
            foreach (Match match in Regex.Matches(File.ReadAllText(scenePath), @"guid: ([0-9a-f]{32})"))
            {
                string guid = match.Groups[1].Value;
                if (!seen.Add(guid) || guid.StartsWith("0000000000000000")) continue;   // built-in resources
                if (string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(guid))) missing.Add(guid);
            }
            return missing;
        }

        /// <summary>
        /// Writes the scene. Returns its path, or null when it was not written; the report says why.
        /// </summary>
        public static string Build(EnvironmentBundle bundle, EnvironmentImportSettings settings, string name, GameObject environmentPrefab,
            List<BuiltBody> bodies, EnvironmentImportReport report)
        {
            string scenePath = string.IsNullOrWhiteSpace(settings.scenePath) ? $"Assets/Scenes/{name}.unity" : settings.scenePath.Trim();
            if (!scenePath.EndsWith(".unity")) scenePath += ".unity";
            if (File.Exists(scenePath))
            {
                report.Found($"The scene `{scenePath}` exists and was left as it is. The environment in it follows the prefab; " +
                             "delete the scene to have it made again.");
                return scenePath;
            }

            string template = string.IsNullOrWhiteSpace(settings.templateScenePath) ? FindDefaultTemplate(report) : settings.templateScenePath.Trim();
            if (string.IsNullOrEmpty(template) || !File.Exists(template))
            {
                report.Problem(string.IsNullOrWhiteSpace(settings.templateScenePath)
                    ? $"No template scene: the {CoreSampleName} sample of {CorePackage} is not in the project and could not be imported. " +
                      "Run ERUPT > Project Setup, or name a scene to copy."
                    : $"No template scene at '{template}'.");
                return null;
            }
            List<string> missing = MissingReferences(template);
            if (missing.Count > 0)
            {
                report.Problem($"The template scene `{template}` refers to {missing.Count} asset{(missing.Count == 1 ? "" : "s")} that the project " +
                               "does not hold (the rig is built from XR Interaction Toolkit samples). Run ERUPT > Project Setup and press Fix, then import again.");
                return null;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(scenePath));
            if (!AssetDatabase.CopyAsset(template, scenePath))
            {
                report.Problem($"Could not copy `{template}` to `{scenePath}`.");
                return null;
            }

            Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            try
            {
                Fill(scene, bundle, settings, name, environmentPrefab, bodies, report);
                EditorSceneManager.SaveScene(scene);
            }
            finally
            {
                // The only open scene cannot be closed; whoever opened it alone wants it open.
                if (SceneManager.sceneCount > 1) EditorSceneManager.CloseScene(scene, true);
            }
            report.Found($"Made the scene `{scenePath}` from `{template}`.");
            return scenePath;
        }

        private static void Fill(Scene scene, EnvironmentBundle bundle, EnvironmentImportSettings settings, string name, GameObject environmentPrefab,
            List<BuiltBody> bodies, EnvironmentImportReport report)
        {
            GameObject[] roots = scene.GetRootGameObjects();

            foreach (string placeholder in settings.removeFromTemplate ?? new string[0])
                foreach (GameObject root in roots.Where(r => r != null && r.name == placeholder).ToArray())
                    Object.DestroyImmediate(root);
            roots = scene.GetRootGameObjects();

            // The simulator's world is the scene's world origin.
            Transform origin = null;
            EnvironmentRegistry registry = roots.Select(r => r.GetComponentInChildren<EnvironmentRegistry>(true)).FirstOrDefault(r => r != null);
            if (registry != null && registry.WorldOriginObject != null) origin = registry.WorldOriginObject.transform;
            if (origin == null) origin = roots.FirstOrDefault(r => r.name == "origin")?.transform;
            if (origin == null) report.Warn("The template has no world origin (an EnvironmentRegistry's worldOrigin, or an object called 'origin'): Unity's origin is used.");

            var environment = (GameObject)PrefabUtility.InstantiatePrefab(environmentPrefab, scene);
            if (origin != null) environment.transform.SetPositionAndRotation(origin.position, origin.rotation);

            // Robots.
            var placed = new List<(RobotChoice choice, GameObject robot, Vector3 basePosition)>();
            RobotChoice[] chosen = (settings.robots ?? new RobotChoice[0]).Where(c => c != null && !string.IsNullOrWhiteSpace(c.prefabPath)).ToArray();
            var table = new StringBuilder();
            var takenIds = new HashSet<string>();
            int number = 0;
            foreach (RobotChoice choice in chosen)
            {
                number++;
                GameObject robot = PlaceRobot(scene, bundle, choice, origin, chosen.Length > 1 ? UniqueId(choice, number, takenIds) : choice.id,
                    report, out Vector3 basePosition, out string row);
                if (robot == null) continue;
                placed.Add((choice, robot, basePosition));
                table.Append(row);
            }
            report.Sections.Add(RobotSection(bundle, settings, table.ToString(), chosen.Length));

            Vector3 up = origin != null ? origin.up : Vector3.up;
            float floor = origin != null ? Vector3.Dot(origin.position, up) : 0f;
            // The checks below ask the physics engine, which has to be told about objects that
            // were placed this frame.
            Physics.SyncTransforms();
            var byName = bodies.ToDictionary(body => body.Name);

            foreach ((RobotChoice choice, GameObject robot, Vector3 basePosition) in placed)
            {
                // A body around the foot of the robot: MoveIt would see the arm start inside it.
                // Standing on something is fine; the probe hangs just above the base.
                var reported = new HashSet<string>();
                foreach (Collider hit in Physics.OverlapSphere(basePosition + up * 0.07f, 0.05f, ~0, QueryTriggerInteraction.Ignore))
                {
                    BuiltBody body = BodyOf(hit, environment.transform, byName);
                    if (body == null || body.PublishedIds.Count == 0 || !reported.Add(body.Name)) continue;
                    report.Warn($"`{body.Name}` reaches into the base of the robot `{robot.name}`. If MoveIt reports the start state in collision, " +
                                "leave that body out of the planning scene (planning scene: no) and import again.");
                }
                if (settings.addPedestals) AddPedestal(scene, robot, basePosition, up, floor, environment.transform, byName, report);
            }

            if (placed.Count > 0) PlaceRig(roots, placed[0].robot.transform, up, floor, environment.transform, byName, report);
            else if (bundle.robots.Length > 0)
                report.Warn("No ERUPT robot was chosen for the simulator's robots: the scene has none. Choose one per arm and import again, or drag robot prefabs in.");
        }

        // The body of the environment a collider belongs to; null for anything else in the scene.
        private static BuiltBody BodyOf(Collider collider, Transform environment, Dictionary<string, BuiltBody> byName)
        {
            Transform t = collider.transform;
            if (!t.IsChildOf(environment) || t == environment) return null;
            while (t.parent != environment) t = t.parent;
            return byName.TryGetValue(t.name, out BuiltBody body) ? body : null;
        }

        private static string UniqueId(RobotChoice choice, int number, HashSet<string> taken)
        {
            string wanted = string.IsNullOrWhiteSpace(choice.id) ? $"robot{number}" : choice.id.Trim();
            string unique = wanted;
            for (int n = 2; !taken.Add(unique); n++) unique = $"{wanted}{n}";
            return unique;
        }

        private static GameObject PlaceRobot(Scene scene, EnvironmentBundle bundle, RobotChoice choice, Transform origin, string id,
            EnvironmentImportReport report, out Vector3 basePosition, out string row)
        {
            basePosition = Vector3.zero;
            row = "";
            BundleRobot simRobot = bundle.Robot(choice.robot);
            if (simRobot == null)
            {
                report.Problem($"The environment has no robot called '{choice.robot}'.");
                return null;
            }
            BundleArm arm = string.IsNullOrEmpty(choice.arm) ? simRobot.arms.FirstOrDefault() : simRobot.Arm(choice.arm);
            string simLinkName = !string.IsNullOrEmpty(choice.simLink) ? choice.simLink : arm != null ? arm.baseLink : "";
            BundleLink simLink = simRobot.Link(simLinkName);
            if (simLink == null)
            {
                report.Problem($"The robot '{choice.robot}' has no {(string.IsNullOrEmpty(choice.simLink) ? "arm" : "link")} '{(string.IsNullOrEmpty(choice.simLink) ? choice.arm : choice.simLink)}' to stand an ERUPT robot at.");
                return null;
            }

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(choice.prefabPath);
            if (prefab == null)
            {
                report.Problem($"No robot prefab at '{choice.prefabPath}'.");
                return null;
            }
            var instanceOnPrefab = prefab.GetComponent<RobotInstance>();
            if (instanceOnPrefab == null)
            {
                report.Problem($"'{choice.prefabPath}' is not an ERUPT robot: its root has no RobotInstance. Make one with ERUPT > Robots > Robot Setup….");
                return null;
            }
            string linkName = !string.IsNullOrEmpty(choice.robotLink) ? choice.robotLink
                : instanceOnPrefab.Profile != null ? instanceOnPrefab.Profile.baseLink : "";
            Transform prefabLink = RobotPlacement.FindLink(prefab.transform, linkName);
            if (prefabLink == null)
            {
                if (!string.IsNullOrEmpty(linkName))
                    report.Warn($"The robot '{prefab.name}' has no link called '{linkName}': its root is placed at the simulator's link.");
                prefabLink = prefab.transform;
            }

            RobotPlacement.LinkPose(origin, simLink.position, simLink.rotation, choice.yawOffsetDegrees, out Vector3 linkPosition, out Quaternion linkRotation);
            RobotPlacement.RootPose(prefab.transform, prefabLink, linkPosition, linkRotation, out Vector3 rootPosition, out Quaternion rootRotation);

            var robot = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            robot.transform.SetPositionAndRotation(rootPosition, rootRotation);
            if (!string.IsNullOrEmpty(id))
            {
                // Several robots: each needs an id, which is also its ROS namespace.
                robot.name = id;
                var serialized = new SerializedObject(robot.GetComponent<RobotInstance>());
                serialized.FindProperty("id").stringValue = id;
                serialized.FindProperty("rosNamespace").stringValue = id;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            basePosition = linkPosition;

            string joints = arm == null ? "" : string.Join(", ", arm.joints
                .Select(jointName => simRobot.joints.FirstOrDefault(j => j.name == jointName))
                .Where(j => j != null && j.hasPosition)
                .Select(j => $"{j.name} = {j.position.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}"));
            row = $"| `{simRobot.name}`{(arm != null && simRobot.arms.Length > 1 ? " " + arm.name : "")} | `{simLink.name}` | `{prefab.name}` (`{prefabLink.name}`) | " +
                  $"{(string.IsNullOrEmpty(id) ? "none" : "`" + id + "`")} | {(joints.Length > 0 ? joints : "not given")} |\n";
            return robot;
        }

        private static string RobotSection(EnvironmentBundle bundle, EnvironmentImportSettings settings, string rows, int chosen)
        {
            var text = new StringBuilder("## Robots\n\n");
            if (bundle.robots.Length == 0) return text.Append("The environment has no robot.\n").ToString();
            text.Append("In the simulator:\n\n");
            foreach (BundleRobot robot in bundle.robots)
            {
                text.Append($"- `{robot.name}` (`{robot.sourcePath}`), {robot.links.Length} links:");
                if (robot.arms.Length == 0) text.Append(" no arm found.");
                foreach (BundleArm arm in robot.arms)
                    text.Append($" {arm.name} from `{arm.baseLink}` to `{arm.tipLink}` ({arm.joints.Length} joints);");
                text.Append("\n");
            }
            if (rows.Length > 0)
            {
                text.Append("\nPlaced in the scene:\n\n| Simulator robot | At its link | ERUPT robot (link) | Id and ROS namespace | Joint values in the simulator |\n|---|---|---|---|---|\n");
                text.Append(rows);
                text.Append("\nEach robot keeps its prefab's planning frame, so its ROS side needs no pose. The joint values are what the simulator held; " +
                            "in ERUPT a robot takes its pose from the ROS side's joint states.");
                if (chosen > 1) text.Append(" Start one ROS stack per robot in the namespace of its id (`ARMS=\"<id>=<robot> …\"` in the ERUPT ROS workspace).");
                text.Append("\n");
            }
            return text.ToString();
        }

        // A plain column from the floor to a robot base that nothing stands under.
        private static void AddPedestal(Scene scene, GameObject robot, Vector3 basePosition, Vector3 up, float floor, Transform environment,
            Dictionary<string, BuiltBody> byName, EnvironmentImportReport report)
        {
            float height = Vector3.Dot(basePosition, up) - floor;
            if (height < 0.05f) return;
            foreach (RaycastHit hit in Physics.RaycastAll(basePosition + up * 0.05f, -up, 0.15f, ~0, QueryTriggerInteraction.Ignore))
            {
                BuiltBody body = BodyOf(hit.collider, environment, byName);
                if (body != null && body.Role != "ground") return;   // it stands on something
            }

            GameObject pedestal = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pedestal.name = robot.name + PedestalSuffix;
            SceneManager.MoveGameObjectToScene(pedestal, scene);
            pedestal.transform.SetPositionAndRotation(basePosition - up * (height / 2f), Quaternion.FromToRotation(Vector3.up, up));
            pedestal.transform.localScale = new Vector3(PedestalRadius * 2f, height / 2f, PedestalRadius * 2f);
            report.Found($"The base of `{robot.name}` is {height:0.##} m above the floor with nothing under it: a plain column (`{pedestal.name}`) was put there. " +
                         "It is scenery, not part of the planning scene.");
        }

        // The rig keeps the Starter Scene's place relative to a robot: StandOff behind the robot
        // root, facing it, on the floor. If something stands there, the other sides are tried.
        private static void PlaceRig(GameObject[] roots, Transform robot, Vector3 up, float floor, Transform environment,
            Dictionary<string, BuiltBody> byName, EnvironmentImportReport report)
        {
            GameObject rig = roots.FirstOrDefault(r => r != null && r.name == RigName);
            if (rig == null) rig = roots.FirstOrDefault(r => r != null && r.GetComponentInChildren<Unity.XR.CoreUtils.XROrigin>(true) != null);
            if (rig == null)
            {
                report.Warn($"The template has no rig (a root object called '{RigName}', or one with an XR Origin): place the user by hand.");
                return;
            }

            Vector3 forward = Vector3.ProjectOnPlane(robot.forward, up);
            if (forward.sqrMagnitude < 1e-4f) forward = Vector3.ProjectOnPlane(robot.up, up);
            if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;
            forward.Normalize();
            Vector3 right = Vector3.Cross(up, forward);
            Vector3 centre = robot.position - up * (Vector3.Dot(robot.position, up) - floor);

            Vector3 chosen = centre - forward * StandOff;
            bool free = false;
            foreach (Vector3 side in new[] { -forward, -right, right, forward })
            {
                Vector3 candidate = centre + side * StandOff;
                if (!Occupied(candidate, up, environment, byName))
                {
                    chosen = candidate;
                    free = true;
                    break;
                }
            }
            if (!free) report.Warn("Every side of the first robot is taken up by the environment: the user starts inside something. Move the rig by hand.");

            Quaternion facing = Quaternion.LookRotation(Vector3.ProjectOnPlane(centre - chosen, up).normalized, up);
            Vector3 oldPosition = rig.transform.position;
            Quaternion oldRotation = rig.transform.rotation;
            rig.transform.SetPositionAndRotation(chosen, facing);

            // What the template placed relative to the rig goes with it.
            GameObject anchor = roots.FirstOrDefault(r => r != null && r.name == Tier3AnchorName);
            if (anchor != null)
            {
                Quaternion delta = facing * Quaternion.Inverse(oldRotation);
                anchor.transform.SetPositionAndRotation(chosen + delta * (anchor.transform.position - oldPosition), delta * anchor.transform.rotation);
            }
        }

        // Whether a standing person at this spot would be inside something of the environment
        // (the ground they stand on aside).
        private static bool Occupied(Vector3 spot, Vector3 up, Transform environment, Dictionary<string, BuiltBody> byName)
        {
            foreach (Collider hit in Physics.OverlapCapsule(spot + up * 0.4f, spot + up * 1.5f, 0.3f, ~0, QueryTriggerInteraction.Ignore))
            {
                BuiltBody body = BodyOf(hit, environment, byName);
                if (body != null && body.Role != "ground") return true;
            }
            return false;
        }
    }
}
