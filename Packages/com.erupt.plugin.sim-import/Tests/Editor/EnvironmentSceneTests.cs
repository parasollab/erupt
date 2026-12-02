using System.IO;
using System.Linq;
using Erupt.Environment;
using Erupt.Robot;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Erupt.Plugins.SimImport.Editor.Tests
{
    /// <summary>
    /// The scene step: a copy of a template with the environment at the world origin, an ERUPT
    /// robot at each chosen arm of the simulator's robots, and the rig beside the first one. The
    /// template and the robots are built here, so no robot package and no sample is named.
    /// </summary>
    public class EnvironmentSceneTests
    {
        private const string Template = Fixtures.OutputRoot + "/Template.unity";
        private static readonly Vector3 OriginPosition = new Vector3(4f, 0f, -3f);
        private static readonly Quaternion OriginRotation = Quaternion.Euler(0f, 35f, 0f);

        private Scene opened;

        [SetUp]
        public void SetUp()
        {
            Fixtures.DeleteOutput();
            Directory.CreateDirectory(Fixtures.OutputRoot);
            AssetDatabase.Refresh();
        }

        [TearDown]
        public void TearDown()
        {
            // Leave nothing of the output folder open before it is deleted.
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Fixtures.DeleteOutput();
        }

        // A scene with what the importer looks for in a template: a world origin that an
        // EnvironmentRegistry names, a rig, the tier 3 anchor, and the placeholders it replaces.
        private static void MakeTemplate()
        {
            // Single, not additive: the test runner's own scene is untitled, and Unity adds no new
            // scene next to one of those.
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject New(string name, Vector3 position)
            {
                var go = new GameObject(name);
                SceneManager.MoveGameObjectToScene(go, scene);
                go.transform.position = position;
                return go;
            }
            GameObject origin = New("origin", OriginPosition);
            origin.transform.rotation = OriginRotation;
            New("ERUPT", Vector3.zero).AddComponent<EnvironmentRegistry>().SetWorldOrigin(origin);
            New("XR Rig", new Vector3(0f, 0f, -1.1f));
            New("Tier3Anchor", new Vector3(0.6f, 1.2f, -0.2f));
            New("Table", Vector3.zero);
            New("Floor", Vector3.zero);
            New("Directional Light", Vector3.up);
            EditorSceneManager.SaveScene(scene, Template);
        }

        // A robot the way Robot Setup wires it: RobotInstance on the root, a base link in the
        // URDF importer's frame, a PlanningFrame child that is that link's frame in ERUPT's
        // world convention, and a profile that names the base link.
        private static string MakeRobot(string name, string baseLink, bool withProfile)
        {
            var root = new GameObject(name);
            var link = new GameObject(baseLink).transform;
            link.SetParent(root.transform, false);
            link.localPosition = new Vector3(0.02f, 0.05f, 0f);
            link.localRotation = Quaternion.Euler(0f, 15f, 0f);
            var frame = new GameObject("PlanningFrame").transform;
            frame.SetParent(root.transform, false);
            frame.SetPositionAndRotation(link.position, link.rotation * Quaternion.Euler(0f, -90f, 0f));

            var instance = root.AddComponent<RobotInstance>();
            var serialized = new SerializedObject(instance);
            serialized.FindProperty("planningFrame").objectReferenceValue = frame;
            if (withProfile)
            {
                var profile = ScriptableObject.CreateInstance<RobotProfile>();
                profile.baseLink = baseLink;
                AssetDatabase.CreateAsset(profile, $"{Fixtures.OutputRoot}/{name}.asset");
                serialized.FindProperty("profile").objectReferenceValue = profile;
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();

            string path = $"{Fixtures.OutputRoot}/{name}.prefab";
            PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            return path;
        }

        private EnvironmentImportSettings CellSettings(params RobotChoice[] robots)
        {
            EnvironmentImportSettings settings = Fixtures.Settings(Fixtures.Cell);
            settings.makeScene = true;
            settings.templateScenePath = Template;
            settings.scenePath = Fixtures.OutputRoot + "/Cell.unity";
            settings.robots = robots;
            return settings;
        }

        private GameObject[] Open(string scenePath)
        {
            opened = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            return opened.GetRootGameObjects();
        }

        private static void AssertVector(Vector3 expected, Vector3 actual, string what) =>
            Assert.Less(Vector3.Distance(expected, actual), 2e-4f, $"{what}: expected {expected:F4}, was {actual:F4}");

        private static void AssertRotation(Quaternion expected, Quaternion actual, string what) =>
            Assert.Less(Quaternion.Angle(expected, actual), 0.05f, $"{what}: expected {expected.eulerAngles}, was {actual.eulerAngles}");

        [Test]
        public void MakesASceneWithTheEnvironmentAtTheWorldOrigin_AndThreeRobotsAtTheSimulatorsBases()
        {
            MakeTemplate();
            string arm = MakeRobot("TestArm", "base", withProfile: true);
            string other = MakeRobot("OtherArm", "base_link", withProfile: true);

            EnvironmentImportResult result = EnvironmentImporter.Run(CellSettings(
                new RobotChoice { robot = "left", prefabPath = arm },
                new RobotChoice { robot = "right", prefabPath = other },
                new RobotChoice { robot = "wall", prefabPath = arm }));

            Assert.IsTrue(result.Succeeded, result.Report.ToMarkdown());
            Assert.IsFalse(result.Report.HasProblems, result.Report.ToMarkdown());
            Assert.AreEqual(Fixtures.OutputRoot + "/Cell.unity", result.ScenePath);
            GameObject[] roots = Open(result.ScenePath);

            // The template's placeholders are gone; what it brought is still there.
            Assert.IsFalse(roots.Any(r => r.name == "Table" || r.name == "Floor"));
            Assert.IsTrue(roots.Any(r => r.name == "ERUPT"));
            Assert.IsTrue(roots.Any(r => r.name == "Directional Light"));

            // The environment is an instance of the prefab, with the simulator's world on the origin.
            GameObject environment = roots.Single(r => r.name == "three_robot_cell");
            Assert.AreEqual(result.PrefabPath, PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(environment));
            AssertVector(OriginPosition, environment.transform.position, "environment");
            AssertRotation(OriginRotation, environment.transform.rotation, "environment");

            // Three robots, each with an id that is its ROS namespace, each with its planning
            // frame exactly on the simulator's base link.
            EnvironmentBundle bundle = result.Bundle;
            var origin = roots.Single(r => r.name == "origin").transform;
            string[] simRobots = { "left", "right", "wall" };
            for (int i = 0; i < 3; i++)
            {
                string id = $"robot{i + 1}";
                var robot = roots.Single(r => r.name == id).GetComponent<RobotInstance>();
                Assert.AreEqual(id, robot.Id);
                Assert.AreEqual(id, robot.Namespace);
                BundleRobot sim = bundle.Robot(simRobots[i]);
                BundleLink simBase = sim.Link(sim.arms[0].baseLink);
                AssertVector(origin.TransformPoint(SimConversion.Position(simBase.position)), robot.PlanningFrame.position, id);
                AssertRotation(origin.rotation * SimConversion.Rotation(simBase.rotation), robot.PlanningFrame.rotation, id);
            }

            // The wall-mounted robot hangs in the air: a column stands under it. The two on the
            // table stand on something and get none.
            Assert.IsTrue(roots.Any(r => r.name == "robot3 pedestal"));
            Assert.IsFalse(roots.Any(r => r.name == "robot1 pedestal" || r.name == "robot2 pedestal"));

            // The user stands on the floor, a step from the first robot, facing it.
            Transform rig = roots.Single(r => r.name == "XR Rig").transform;
            Transform first = roots.Single(r => r.name == "robot1").transform;
            Vector3 toRobot = Vector3.ProjectOnPlane(first.position - rig.position, Vector3.up);
            Assert.AreEqual(EnvironmentSceneBuilder.StandOff, toRobot.magnitude, 1e-3f);
            Assert.AreEqual(0f, rig.position.y, 1e-4f);
            Assert.Less(Vector3.Angle(rig.forward, toRobot), 0.1f);
            // The tier 3 anchor kept its place relative to the rig.
            Transform anchor = roots.Single(r => r.name == "Tier3Anchor").transform;
            AssertVector(new Vector3(0.6f, 1.2f, 0.9f), rig.InverseTransformPoint(anchor.position), "tier 3 anchor, seen from the rig");

            string report = File.ReadAllText(result.ReportPath);
            StringAssert.Contains("| `left` | `left` | `TestArm` (`base`) | `robot1` |", report);
            StringAssert.Contains("| `right` | `right` | `OtherArm` (`base_link`) | `robot2` |", report);
        }

        [Test]
        public void OneRobot_KeepsNoIdAndNoNamespace_AndAYawOffsetTurnsIt()
        {
            MakeTemplate();
            string arm = MakeRobot("TestArm", "base", withProfile: false);

            EnvironmentImportResult result = EnvironmentImporter.Run(CellSettings(
                new RobotChoice { robot = "right", prefabPath = arm, robotLink = "base", yawOffsetDegrees = 90f }));
            Assert.IsFalse(result.Report.HasProblems, result.Report.ToMarkdown());
            GameObject[] roots = Open(result.ScenePath);

            var robot = roots.Single(r => r.GetComponent<RobotInstance>() != null).GetComponent<RobotInstance>();
            Assert.AreEqual("TestArm", robot.name);
            Assert.AreEqual("", robot.Namespace);

            BundleRobot sim = result.Bundle.Robot("right");
            BundleLink simBase = sim.Link(sim.arms[0].baseLink);
            var origin = roots.Single(r => r.name == "origin").transform;
            // +90 degrees about the simulator's vertical is -90 about Unity's.
            AssertRotation(origin.rotation * SimConversion.Rotation(simBase.rotation) * Quaternion.Euler(0f, -90f, 0f), robot.PlanningFrame.rotation, "yaw offset");
        }

        [Test]
        public void WithoutARobotChoice_TheSceneHasNoRobot_AndTheReportSaysSo()
        {
            MakeTemplate();
            EnvironmentImportResult result = EnvironmentImporter.Run(CellSettings());
            Assert.IsTrue(result.Succeeded);
            GameObject[] roots = Open(result.ScenePath);
            Assert.IsFalse(roots.Any(r => r.GetComponent<RobotInstance>() != null));
            Assert.IsTrue(result.Report.Texts(ImportLevel.Warning).Any(w => w.Contains("No ERUPT robot was chosen")));
            // The rig stays where the template had it.
            AssertVector(new Vector3(0f, 0f, -1.1f), roots.Single(r => r.name == "XR Rig").transform.position, "rig");
        }

        [Test]
        public void AnExistingScene_IsLeftAsItIs()
        {
            MakeTemplate();
            string arm = MakeRobot("TestArm", "base", withProfile: true);
            EnvironmentImportSettings settings = CellSettings(new RobotChoice { robot = "left", prefabPath = arm });
            EnvironmentImporter.Run(settings);
            string before = File.ReadAllText(settings.scenePath);

            settings.robots = new[] { new RobotChoice { robot = "wall", prefabPath = arm } };
            EnvironmentImportResult second = EnvironmentImporter.Run(settings);

            Assert.AreEqual(settings.scenePath, second.ScenePath);
            Assert.AreEqual(before, File.ReadAllText(settings.scenePath));
            Assert.IsTrue(second.Report.Texts(ImportLevel.Found).Any(f => f.Contains("was left as it is")));
        }

        [Test]
        public void WrongChoices_AreProblems_NotExceptions()
        {
            MakeTemplate();
            string arm = MakeRobot("TestArm", "base", withProfile: true);
            AssetDatabase.CopyAsset(Fixtures.OutputRoot + "/TestArm.asset", Fixtures.OutputRoot + "/NotARobot.asset");

            EnvironmentImportResult result = EnvironmentImporter.Run(CellSettings(
                new RobotChoice { robot = "nobody", prefabPath = arm },
                new RobotChoice { robot = "left", prefabPath = Fixtures.OutputRoot + "/Missing.prefab" },
                new RobotChoice { robot = "left", arm = "third_arm", prefabPath = arm }));

            Assert.IsTrue(result.Succeeded, "The environment itself was written.");
            var problems = result.Report.Texts(ImportLevel.Problem);
            Assert.IsTrue(problems.Any(p => p.Contains("nobody")));
            Assert.IsTrue(problems.Any(p => p.Contains("Missing.prefab")));
            Assert.IsTrue(problems.Any(p => p.Contains("third_arm")));
        }

        [Test]
        public void AMissingTemplate_IsAProblem_AndTheEnvironmentIsStillWritten()
        {
            EnvironmentImportSettings settings = CellSettings();
            settings.templateScenePath = Fixtures.OutputRoot + "/NoSuchTemplate.unity";
            EnvironmentImportResult result = EnvironmentImporter.Run(settings);
            Assert.IsTrue(result.Succeeded);
            Assert.IsEmpty(result.ScenePath);
            Assert.IsTrue(result.Report.Texts(ImportLevel.Problem).Any(p => p.Contains("NoSuchTemplate")));
        }

        [Test]
        public void ATemplateThatRefersToAssetsTheProjectLacks_IsRefused()
        {
            MakeTemplate();
            File.AppendAllText(Template, "\n# {fileID: 11500000, guid: 0123456789abcdef0123456789abcdef, type: 3}\n");
            Assert.AreEqual(1, EnvironmentSceneBuilder.MissingReferences(Template).Count);
            EnvironmentImportResult result = EnvironmentImporter.Run(CellSettings());
            Assert.IsEmpty(result.ScenePath);
            Assert.IsTrue(result.Report.Texts(ImportLevel.Problem).Any(p => p.Contains("Project Setup")));
        }
    }
}
