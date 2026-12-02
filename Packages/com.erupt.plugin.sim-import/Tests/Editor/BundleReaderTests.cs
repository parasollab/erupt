using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Erupt.Plugins.SimImport.Editor.Tests
{
    public class BundleReaderTests
    {
        private string scratch;

        [SetUp]
        public void SetUp()
        {
            scratch = FileUtil.GetUniqueTempPathInProject();
            Directory.CreateDirectory(scratch);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }

        [Test]
        public void ReadsWhatTheConverterWrote()
        {
            EnvironmentBundle cell = EnvironmentBundle.Load(Fixtures.Cell, out string error);
            Assert.IsNull(error);
            Assert.AreEqual("three_robot_cell", cell.name);
            Assert.AreEqual("mjcf", cell.source.kind);
            CollectionAssert.AreEquivalent(
                new[] { "floor", "post", "table", "crate", "ball", "bracket", "cabinet" }, cell.bodies.Select(b => b.id));
            CollectionAssert.AreEqual(new[] { "left", "right", "wall" }, cell.robots.Select(r => r.name));
            Assert.AreEqual("ground", cell.bodies.First(b => b.id == "floor").role);
            Assert.AreEqual(5, cell.bodies.First(b => b.id == "table").primitives.Length);
            BundleRobot left = cell.Robot("left");
            Assert.AreEqual("left", left.arms[0].baseLink);
            Assert.AreEqual(6, left.arms[0].joints.Length);
            Assert.IsNotNull(left.Link("left_link6"));
            Assert.IsTrue(left.joints.First(j => j.name == "left_joint1").hasPosition);

            EnvironmentBundle room = EnvironmentBundle.Load(Fixtures.Room, out error);
            Assert.IsNull(error);
            Assert.AreEqual("usd", room.source.kind);
            Assert.AreEqual("textures/checker.png", room.materials.First(m => m.name == "Textured").baseColorTexture);
            Assert.IsTrue(room.materials.First(m => m.name == "Glass").transparent);
        }

        [Test]
        public void AMesh_ComesOutInUnityAxes_FacingOutwards()
        {
            EnvironmentBundle cell = EnvironmentBundle.Load(Fixtures.Cell, out _);
            BundleBody table = cell.bodies.First(b => b.id == "table");
            Mesh mesh = cell.BuildMesh(table.visualMesh, "table");
            try
            {
                // 1.2 x 0.8 m in plan and 0.74 m high in the simulator (z up): 0.74 along Unity's y.
                Assert.Less(Vector3.Distance(new Vector3(1.2f, 0.74f, 0.8f), mesh.bounds.size), 1e-4f, mesh.bounds.size.ToString("F4"));
                Assert.AreEqual(cell.TriangleCount(table.visualMesh), mesh.triangles.Length / 3);

                // The stored normals and the ones Unity derives from the winding agree: swapping
                // two axes mirrors a mesh, and the reader turns the triangles to make up for it.
                Vector3[] stored = mesh.normals;
                mesh.RecalculateNormals();
                Vector3[] derived = mesh.normals;
                for (int i = 0; i < stored.Length; i++)
                    Assert.Greater(Vector3.Dot(stored[i], derived[i]), 0.3f, $"vertex {i}");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void AMeshWithTwoMaterials_HasTwoSubmeshes_AndTextureCoordinates()
        {
            EnvironmentBundle room = EnvironmentBundle.Load(Fixtures.Room, out _);
            BundleBody counter = room.bodies.First(b => b.id == "Counter");
            Mesh mesh = room.BuildMesh(counter.visualMesh, "counter");
            try
            {
                Assert.AreEqual(2, mesh.subMeshCount);
                Assert.AreEqual(mesh.vertexCount, mesh.uv.Length);
                Assert.AreEqual(12, mesh.triangles.Length / 3);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
            Assert.IsNull(room.BuildMesh(-1, "none"));
        }

        [Test]
        public void AFolderThatIsNotABundle_IsRefused_WithTheReason()
        {
            Assert.IsNull(EnvironmentBundle.Load(scratch, out string error));
            StringAssert.Contains("not an environment bundle", error);
            Assert.IsFalse(EnvironmentBundle.IsBundle(scratch));
            Assert.IsTrue(EnvironmentBundle.IsBundle(Fixtures.Cell));

            string other = Fixtures.EditedCopy(Fixtures.Cell, scratch, b => b.format = "something-else");
            Assert.IsNull(EnvironmentBundle.Load(other, out error));
            StringAssert.Contains("something-else", error);
        }

        [Test]
        public void ANewerBundleVersion_IsRefused()
        {
            string newer = Fixtures.EditedCopy(Fixtures.Cell, scratch, b => b.version = EnvironmentBundle.FormatVersion + 1);
            Assert.IsNull(EnvironmentBundle.Load(newer, out string error));
            StringAssert.Contains("version", error);
        }

        [Test]
        public void ABundleCopiedInPart_IsRefused()
        {
            string copy = Fixtures.EditedCopy(Fixtures.Cell, scratch, b => { });
            string binary = Path.Combine(copy, "meshes.bin");
            byte[] data = File.ReadAllBytes(binary);
            File.WriteAllBytes(binary, data.Take(data.Length / 2).ToArray());
            Assert.IsNull(EnvironmentBundle.Load(copy, out string error));
            StringAssert.Contains("not copied whole", error);

            File.Delete(binary);
            Assert.IsNull(EnvironmentBundle.Load(copy, out error));
            StringAssert.Contains("missing", error);
        }

        [Test]
        public void IndicesThatPointNowhere_AreRefused()
        {
            string bad = Fixtures.EditedCopy(Fixtures.Cell, scratch, b => b.bodies[0].visualMesh = 999);
            Assert.IsNull(EnvironmentBundle.Load(bad, out string error));
            StringAssert.Contains("999", error);
        }
    }
}
