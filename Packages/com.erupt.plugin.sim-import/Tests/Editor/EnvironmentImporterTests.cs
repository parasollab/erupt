using System.IO;
using System.Linq;
using Erupt.Environment;
using Erupt.Plugins.MoveIt;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace Erupt.Plugins.SimImport.Editor.Tests
{
    /// <summary>
    /// What an import writes: the assets, the structure of the environment prefab, and that
    /// importing again changes the assets in place.
    /// </summary>
    public class EnvironmentImporterTests
    {
        private string scratch;

        [SetUp]
        public void SetUp()
        {
            Fixtures.DeleteOutput();
            scratch = FileUtil.GetUniqueTempPathInProject();
            Directory.CreateDirectory(scratch);
        }

        [TearDown]
        public void TearDown()
        {
            Fixtures.DeleteOutput();
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }

        private static GameObject Prefab(EnvironmentImportResult result) => AssetDatabase.LoadAssetAtPath<GameObject>(result.PrefabPath);

        private static Transform Body(EnvironmentImportResult result, string name)
        {
            Transform body = Prefab(result).transform.Find(name);
            Assert.IsNotNull(body, $"The prefab has no object '{name}'.");
            return body;
        }

        // What the mesh asset stores, and a player build obeys. In the editor every mesh stays
        // readable in memory, so the mesh's own property says nothing here.
        private static bool StoredReadable(Mesh mesh) => new SerializedObject(mesh).FindProperty("m_IsReadable").boolValue;

        private static void AssertVector(Vector3 expected, Vector3 actual, string what = "") =>
            Assert.Less(Vector3.Distance(expected, actual), 1e-4f, $"{what} expected {expected:F4}, was {actual:F4}");

        // ---------- what is written ----------

        [Test]
        public void WritesThePrefabItsAssetsAndAReport()
        {
            EnvironmentImportResult result = EnvironmentImporter.Run(Fixtures.Settings(Fixtures.Cell));

            Assert.IsTrue(result.Succeeded, result.Report.ToMarkdown());
            Assert.IsFalse(result.Report.HasProblems);
            Assert.AreEqual($"{Fixtures.OutputRoot}/three_robot_cell/three_robot_cell.prefab", result.PrefabPath);
            Assert.IsNotNull(Prefab(result));
            Assert.IsTrue(File.Exists(result.ReportPath));
            Assert.IsTrue(File.Exists(result.SettingsPath));
            Assert.AreEqual(7, Prefab(result).transform.childCount);
            Assert.AreEqual(Vector3.one, Prefab(result).transform.localScale);

            string report = File.ReadAllText(result.ReportPath);
            StringAssert.Contains("| `table` | static | `table` |", report);
            StringAssert.Contains("| `floor` | ground | not sent |", report);
            StringAssert.Contains("cabinet: its joints are fixed", report);
            // No scene was asked for, so no robot is placed, and the report says where they are.
            StringAssert.Contains("No scene was asked for", report);
            Assert.IsEmpty(result.ScenePath);
        }

        [Test]
        public void AMissingBundle_WritesNothing_AndSaysWhy()
        {
            EnvironmentImportResult result = EnvironmentImporter.Run(Fixtures.Settings(Path.Combine(scratch, "nothing")));
            Assert.IsFalse(result.Succeeded);
            Assert.IsTrue(result.Report.HasProblems);
            StringAssert.Contains("not an environment bundle", result.Report.Texts(ImportLevel.Problem)[0]);
            Assert.IsFalse(AssetDatabase.IsValidFolder(Fixtures.OutputRoot));
        }

        [Test]
        public void AnOutputFolderOutsideAssets_IsRefused()
        {
            EnvironmentImportSettings settings = Fixtures.Settings(Fixtures.Cell);
            settings.outputFolder = "Packages/com.erupt.core";
            EnvironmentImportResult result = EnvironmentImporter.Run(settings);
            Assert.IsFalse(result.Succeeded);
            StringAssert.Contains("Assets", result.Report.Texts(ImportLevel.Problem)[0]);
        }

        // ---------- fixed bodies ----------

        [Test]
        public void AFixedBodyOfPrimitives_IsOneCompoundCollisionObject()
        {
            EnvironmentImportResult result = EnvironmentImporter.Run(Fixtures.Settings(Fixtures.Cell));
            Transform table = Body(result, "table");

            AssertVector(new Vector3(1f, 0f, 0.5f), table.localPosition, "table");   // simulator (1, 0.5, 0)
            var publisher = table.GetComponent<CollisionObjectPublisher>();
            Assert.IsNotNull(publisher);
            Assert.AreEqual("table", publisher.objectId);
            Assert.IsFalse(publisher.isMesh);
            Assert.IsFalse(publisher.autoDetectMeshType);
            Assert.IsNull(publisher.collisionMesh);
            // The publisher tells primitives from meshes by mesh name: its own object must not
            // carry the drawn mesh.
            Assert.IsNull(table.GetComponent<MeshFilter>());
            Assert.IsNull(table.GetComponent<Rigidbody>(), "A fixed body is not grabbable.");

            Transform shapes = table.Find("table Collision");
            Assert.AreSame(shapes, publisher.compoundRoots.Single());
            Assert.AreEqual(5, shapes.childCount);
            Transform top = shapes.GetChild(0);
            Assert.AreEqual("Cube", top.GetComponent<MeshFilter>().sharedMesh.name);
            Assert.IsNull(top.GetComponent<MeshRenderer>(), "Collision shapes are not drawn.");
            Assert.IsNotNull(top.GetComponent<BoxCollider>());
            Assert.AreEqual("SnapSurface", top.tag);
            AssertVector(new Vector3(1.2f, 0.04f, 0.8f), top.localScale, "top scale");
            AssertVector(new Vector3(0f, 0.72f, 0f), top.localPosition, "top position");
            Transform leg = shapes.GetChild(1);
            Assert.AreEqual("Cylinder", leg.GetComponent<MeshFilter>().sharedMesh.name);
            AssertVector(new Vector3(0.06f, 0.35f, 0.06f), leg.localScale, "leg scale");
            Assert.IsTrue(leg.GetComponent<MeshCollider>().convex);

            Transform drawn = table.Find("table Visual");
            Assert.IsNotNull(drawn.GetComponent<MeshRenderer>());
            Assert.IsFalse(StoredReadable(drawn.GetComponent<MeshFilter>().sharedMesh), "A mesh that is only drawn is not kept readable.");
            Assert.AreEqual("wood", drawn.GetComponent<MeshRenderer>().sharedMaterial.name);
        }

        [Test]
        public void AFixedBodyWithMeshColliders_PublishesTheCollisionMesh_NotTheDrawnOne()
        {
            EnvironmentImportResult result = EnvironmentImporter.Run(Fixtures.Settings(Fixtures.Room));
            Assert.IsTrue(result.Succeeded, result.Report.ToMarkdown());
            Transform counter = Body(result, "Counter");

            var publisher = counter.GetComponent<CollisionObjectPublisher>();
            Assert.IsTrue(publisher.isMesh);
            Assert.IsNotNull(publisher.collisionMesh);
            Assert.IsTrue(StoredReadable(publisher.collisionMesh), "The planning scene needs the vertices.");
            Assert.AreEqual(16, publisher.collisionMesh.vertexCount);
            Assert.IsNull(counter.GetComponent<MeshFilter>());
            Assert.AreSame(publisher.collisionMesh, counter.GetComponent<MeshCollider>().sharedMesh);
            Assert.IsFalse(counter.GetComponent<MeshCollider>().convex);
            Assert.AreEqual("SnapSurface", counter.tag);

            var renderer = counter.Find("Counter Visual").GetComponent<MeshRenderer>();
            CollectionAssert.AreEquivalent(new[] { "Textured", "Wood" }, renderer.sharedMaterials.Select(m => m.name));
        }

        [Test]
        public void TheGround_IsDrawnAndSolid_ButNotPublishedUnlessAskedFor()
        {
            EnvironmentImportResult result = EnvironmentImporter.Run(Fixtures.Settings(Fixtures.Cell));
            Transform floor = Body(result, "floor");
            Assert.IsNull(floor.GetComponentInChildren<CollisionObjectPublisher>(true));
            Assert.IsNotNull(floor.GetComponentInChildren<BoxCollider>(true));
            Assert.AreEqual("SnapSurface", floor.Find("floor Collision").GetChild(0).tag);

            EnvironmentImportSettings settings = Fixtures.Settings(Fixtures.Cell);
            settings.publishGround = true;
            result = EnvironmentImporter.Run(settings);
            Assert.AreEqual("floor", Body(result, "floor").GetComponent<CollisionObjectPublisher>().objectId);
        }

        [Test]
        public void AFixedBodyWithAMeshAndPrimitives_GoesOutAsTwoObjects()
        {
            string mixed = Fixtures.EditedCopy(Fixtures.Room, scratch, bundle =>
            {
                BundleBody counter = bundle.bodies.First(b => b.id == "Counter");
                counter.primitives = new[] { new BundlePrimitive { shape = "box", size = new[] { 0.2f, 0.2f, 0.2f }, position = new[] { 0f, 0f, 0.6f } } };
            });
            EnvironmentImportResult result = EnvironmentImporter.Run(Fixtures.Settings(mixed));
            Transform counter = Body(result, "Counter");
            Assert.IsTrue(counter.GetComponent<CollisionObjectPublisher>().isMesh);
            var shapes = counter.Find("Counter Collision").GetComponent<CollisionObjectPublisher>();
            Assert.AreEqual("Counter_shapes", shapes.objectId);
            Assert.IsFalse(shapes.isMesh);
            Assert.AreSame(shapes.transform, shapes.compoundRoots.Single());
            StringAssert.Contains("`Counter`, `Counter_shapes`", File.ReadAllText(result.ReportPath));
        }

        // ---------- loose bodies ----------

        [Test]
        public void ALooseBody_IsGrabbable_DrawsItself_AndIsPublishedAsAMesh()
        {
            EnvironmentImportResult result = EnvironmentImporter.Run(Fixtures.Settings(Fixtures.Cell));

            foreach (string id in new[] { "crate", "ball", "bracket" })
            {
                Transform body = Body(result, id);
                Assert.AreEqual("Selectable", body.tag, id);
                Assert.IsNotNull(body.GetComponent<MeshRenderer>(), $"{id}: the selection highlight looks for a renderer on the object.");
                Assert.IsTrue(body.GetComponent<Rigidbody>().isKinematic, id);
                Assert.IsTrue(body.GetComponent<MeshCollider>().convex, id);
                Assert.IsNotNull(body.GetComponent<XRGrabInteractable>(), id);
                Assert.IsNotNull(body.GetComponent<SelectableGrabController>(), id);

                var publisher = body.GetComponent<CollisionObjectPublisher>();
                Assert.AreEqual(id, publisher.objectId);
                Assert.IsTrue(publisher.isMesh, $"{id}: a mesh name must never decide what is published.");
                Assert.IsTrue(StoredReadable(publisher.collisionMesh), id);
                Assert.IsFalse(StoredReadable(body.GetComponent<MeshFilter>().sharedMesh), id);
            }

            // A body the simulator collides with as a mesh keeps that mesh; a primitive one is
            // sent as its hull.
            Assert.AreEqual("bracket.collision", Body(result, "bracket").GetComponent<CollisionObjectPublisher>().collisionMesh.name);
            Assert.AreEqual("crate.hull", Body(result, "crate").GetComponent<CollisionObjectPublisher>().collisionMesh.name);
            Assert.AreEqual(8, Body(result, "crate").GetComponent<CollisionObjectPublisher>().collisionMesh.vertexCount);
            AssertVector(new Vector3(1f, 0.79f, 0.5f), Body(result, "crate").localPosition, "crate");
        }

        // ---------- materials ----------

        [Test]
        public void Materials_CarryColourTextureTransparencyAndTheMask()
        {
            EnvironmentImportResult result = EnvironmentImporter.Run(Fixtures.Settings(Fixtures.Room));
            string folder = result.Folder + "/Materials";

            var wood = AssetDatabase.LoadAssetAtPath<Material>(folder + "/Wood.mat");
            Color expected = new Color(0.5f, 0.3f, 0.1f, 1f);
            if (PlayerSettings.colorSpace == ColorSpace.Linear) expected = expected.gamma;
            Color colour = wood.GetColor("_BaseColor");
            Assert.Less(Mathf.Abs(colour.r - expected.r) + Mathf.Abs(colour.g - expected.g) + Mathf.Abs(colour.b - expected.b), 1e-3f);
            Assert.AreEqual(0.3f, wood.GetFloat("_Smoothness"), 1e-4f);   // roughness 0.7
            Assert.AreEqual(0f, wood.GetFloat("_Surface"));

            var glass = AssetDatabase.LoadAssetAtPath<Material>(folder + "/Glass.mat");
            Assert.AreEqual(1f, glass.GetFloat("_Surface"));
            Assert.AreEqual(0.3f, glass.GetColor("_BaseColor").a, 1e-3f);
            Assert.AreEqual((int)UnityEngine.Rendering.RenderQueue.Transparent, glass.renderQueue);

            var textured = AssetDatabase.LoadAssetAtPath<Material>(folder + "/Textured.mat");
            Assert.AreEqual("checker", textured.GetTexture("_BaseMap").name);
            Assert.IsNull(textured.GetTexture("_MetallicGlossMap"));

            // Occlusion, roughness, metallic in one simulator texture: repacked into the mask
            // the Lit shader reads, imported as data, not as colour.
            var pbr = AssetDatabase.LoadAssetAtPath<Material>(folder + "/Pbr.mat");
            Texture mask = pbr.GetTexture("_MetallicGlossMap");
            Assert.AreEqual("checker_Mask", mask.name);
            Assert.AreSame(mask, pbr.GetTexture("_OcclusionMap"));
            Assert.IsTrue(pbr.IsKeywordEnabled("_METALLICSPECGLOSSMAP"));
            var importer = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(mask));
            Assert.IsFalse(importer.sRGBTexture);
            Assert.IsTrue(((TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(textured.GetTexture("_BaseMap")))).sRGBTexture);
        }

        // ---------- the user's choices ----------

        [Test]
        public void Choices_ChangeRoles_LeaveBodiesOut_AndKeepThemFromThePlanningScene()
        {
            EnvironmentImportSettings settings = Fixtures.Settings(Fixtures.Cell);
            settings.bodies = new[]
            {
                new BodyChoice { id = "post", role = "skip" },
                new BodyChoice { id = "crate", role = "static" },
                new BodyChoice { id = "cabinet", publish = PublishChoice.No },
                new BodyChoice { id = "ball", publish = PublishChoice.No },
                new BodyChoice { id = "no_such_body", role = "skip" },
            };
            EnvironmentImportResult result = EnvironmentImporter.Run(settings);

            Assert.IsNull(Prefab(result).transform.Find("post"));
            Assert.IsNull(Body(result, "crate").GetComponent<Rigidbody>(), "A body made fixed is not grabbable.");
            Assert.AreEqual("crate", Body(result, "crate").GetComponent<CollisionObjectPublisher>().objectId);
            Assert.IsNull(Body(result, "cabinet").GetComponentInChildren<CollisionObjectPublisher>(true));
            Assert.IsNotNull(Body(result, "cabinet").GetComponentInChildren<Collider>(true), "It is still solid in Unity.");
            Assert.IsNull(Body(result, "ball").GetComponent<CollisionObjectPublisher>());
            Assert.IsNotNull(Body(result, "ball").GetComponent<XRGrabInteractable>(), "It can still be grabbed.");
            Assert.IsTrue(result.Report.Texts(ImportLevel.Warning).Any(w => w.Contains("no_such_body")));

            // The choices are kept with the environment for the next import.
            EnvironmentImportSettings saved = EnvironmentImporter.LoadSavedSettings(Fixtures.OutputRoot, "three_robot_cell");
            Assert.AreEqual("skip", saved.ChoiceFor("post").role);
            Assert.AreEqual(PublishChoice.No, saved.ChoiceFor("ball").publish);
            Assert.IsNull(EnvironmentImporter.LoadSavedSettings(Fixtures.OutputRoot, "another"));
        }

        [Test]
        public void TheName_NamesTheFolderAndThePrefab()
        {
            EnvironmentImportSettings settings = Fixtures.Settings(Fixtures.Cell);
            settings.name = "Work cell: A/B";
            EnvironmentImportResult result = EnvironmentImporter.Run(settings);
            Assert.AreEqual($"{Fixtures.OutputRoot}/Work cell_ A_B/Work cell_ A_B.prefab", result.PrefabPath);
            Assert.IsNotNull(Prefab(result));
        }

        // ---------- importing again ----------

        private static (string guid, long file) Identity(Object asset)
        {
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long file));
            return (guid, file);
        }

        [Test]
        public void ImportingAgain_KeepsGuidsAndFileIds_AndRemovesWhatIsGone()
        {
            EnvironmentImportResult first = EnvironmentImporter.Run(Fixtures.Settings(Fixtures.Cell));
            var prefab = Identity(Prefab(first));
            var table = Identity(Body(first, "table").gameObject);
            var crate = Identity(Body(first, "crate").GetComponent<CollisionObjectPublisher>());
            var mesh = Identity(AssetDatabase.LoadAssetAtPath<Mesh>(first.Folder + "/Meshes/bracket.collision.asset"));
            var material = Identity(AssetDatabase.LoadAssetAtPath<Material>(first.Folder + "/Materials/wood.mat"));
            string postMesh = first.Folder + "/Meshes/post.visual.asset";
            Assert.IsTrue(File.Exists(postMesh));

            // The same environment, converted again with one body gone and one moved.
            string changed = Fixtures.EditedCopy(Fixtures.Cell, scratch, bundle =>
            {
                bundle.bodies = bundle.bodies.Where(b => b.id != "post").ToArray();
                bundle.bodies.First(b => b.id == "crate").position = new[] { 2f, 0f, 1f };
            });
            EnvironmentImportResult second = EnvironmentImporter.Run(Fixtures.Settings(changed));

            Assert.IsTrue(second.Succeeded);
            Assert.AreEqual(prefab, Identity(Prefab(second)));
            Assert.AreEqual(table, Identity(Body(second, "table").gameObject));
            Assert.AreEqual(crate, Identity(Body(second, "crate").GetComponent<CollisionObjectPublisher>()));
            Assert.AreEqual(mesh, Identity(AssetDatabase.LoadAssetAtPath<Mesh>(second.Folder + "/Meshes/bracket.collision.asset")));
            Assert.AreEqual(material, Identity(AssetDatabase.LoadAssetAtPath<Material>(second.Folder + "/Materials/wood.mat")));
            AssertVector(new Vector3(2f, 1f, 0f), Body(second, "crate").localPosition, "the moved crate");
            Assert.IsNull(Prefab(second).transform.Find("post"));
            Assert.IsFalse(File.Exists(postMesh), "The mesh of a body that is gone is removed.");
            Assert.IsTrue(second.Report.Texts(ImportLevel.Found).Any(f => f.Contains("Updated in place")));
        }

        // ---------- command line ----------

        [Test]
        public void SettingsFromArguments_ReadsEveryFlag()
        {
            string[] args =
            {
                "-bundle", "some/bundle", "-name", "Kitchen", "-out", "Assets/Places", "-scene", "-template", "Assets/T.unity",
                "-publishGround", "-noRobotBases", "-noPedestals", "-skip", "a, b", "-static", "c", "-noPublish", "c,d",
                "-robot", "panda=Assets/R/Panda.prefab", "-robot", "twin:arm2=Assets/R/UR5e.prefab@180",
            };
            EnvironmentImportSettings s = EnvironmentImporter.SettingsFromArguments(args, new EnvironmentImportSettings());
            Assert.AreEqual("some/bundle", s.bundlePath);
            Assert.AreEqual("Kitchen", s.name);
            Assert.AreEqual("Assets/Places", s.outputFolder);
            Assert.IsTrue(s.makeScene);
            Assert.IsEmpty(s.scenePath, "A flag that follows -scene is not its path.");
            Assert.AreEqual("Assets/T.unity", s.templateScenePath);
            Assert.IsTrue(s.publishGround);
            Assert.IsFalse(s.keepRobotBases);
            Assert.IsFalse(s.addPedestals);
            Assert.AreEqual("skip", s.ChoiceFor("a").role);
            Assert.AreEqual("skip", s.ChoiceFor("b").role);
            Assert.AreEqual("static", s.ChoiceFor("c").role);
            Assert.AreEqual(PublishChoice.No, s.ChoiceFor("c").publish);
            Assert.AreEqual(PublishChoice.No, s.ChoiceFor("d").publish);
            Assert.AreEqual(2, s.robots.Length);
            Assert.AreEqual("panda", s.robots[0].robot);
            Assert.AreEqual("", s.robots[0].arm);
            Assert.AreEqual("Assets/R/Panda.prefab", s.robots[0].prefabPath);
            Assert.AreEqual("arm2", s.robots[1].arm);
            Assert.AreEqual(180f, s.robots[1].yawOffsetDegrees);

            s = EnvironmentImporter.SettingsFromArguments(new[] { "-scene", "Assets/Scenes/K.unity" }, new EnvironmentImportSettings());
            Assert.AreEqual("Assets/Scenes/K.unity", s.scenePath);
            Assert.Throws<System.ArgumentException>(() =>
                EnvironmentImporter.SettingsFromArguments(new[] { "-robot", "panda" }, new EnvironmentImportSettings()));
        }
    }
}
