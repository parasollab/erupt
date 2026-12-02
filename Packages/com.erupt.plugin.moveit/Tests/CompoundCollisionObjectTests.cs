using NUnit.Framework;
using UnityEngine;
using RosMessageTypes.Moveit;
using RosMessageTypes.Shape;

namespace Erupt.Plugins.MoveIt.Tests
{
    /// <summary>
    /// The geometry a <see cref="CollisionObjectPublisher"/> sends for the two kinds of object an
    /// imported environment is made of: several primitives under one id (a table: a top and
    /// legs), and a simplified collision mesh published in place of the mesh that is drawn.
    /// </summary>
    public class CompoundCollisionObjectTests
    {
        private GameObject root;

        [TearDown]
        public void TearDown()
        {
            if (root != null) Object.DestroyImmediate(root);
        }

        private static GameObject Primitive(PrimitiveType type, Transform parent, Vector3 localPosition, Vector3 localScale)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            go.transform.localScale = localScale;
            return go;
        }

        [Test]
        public void PrimitivesUnderCompoundRoots_GoOutAsOneObject_PosedRelativeToIt()
        {
            // A table that stands somewhere and is turned: nothing of that may leak into the
            // shapes, which are relative to the object.
            root = new GameObject("table");
            root.transform.SetPositionAndRotation(new Vector3(3f, 0f, -2f), Quaternion.Euler(0f, 40f, 0f));
            var shapes = new GameObject("Collision").transform;
            shapes.SetParent(root.transform, false);
            Primitive(PrimitiveType.Cube, shapes, new Vector3(0f, 0.72f, 0f), new Vector3(1.2f, 0.04f, 0.8f));
            Primitive(PrimitiveType.Cylinder, shapes, new Vector3(0.5f, 0.35f, 0.3f), new Vector3(0.06f, 0.35f, 0.06f));
            Primitive(PrimitiveType.Sphere, shapes, new Vector3(0f, 0.8f, 0f), Vector3.one * 0.1f);

            var publisher = root.AddComponent<CollisionObjectPublisher>();
            publisher.objectId = "table";
            publisher.compoundRoots = new[] { shapes };

            var msg = new CollisionObjectMsg();
            Assert.IsTrue(publisher.TryBuildGeometry(msg, out bool sendsMesh));
            Assert.IsFalse(sendsMesh);
            Assert.AreEqual(3, msg.primitives.Length);
            Assert.AreEqual(3, msg.primitive_poses.Length);

            // ROS axes: x, y, z-up = Unity x, z, y.
            Assert.AreEqual(SolidPrimitiveMsg.BOX, msg.primitives[0].type);
            AssertNumbers(new[] { 1.2, 0.8, 0.04 }, msg.primitives[0].dimensions);
            AssertPosition(msg.primitive_poses[0], 0.0, 0.0, 0.72);

            Assert.AreEqual(SolidPrimitiveMsg.CYLINDER, msg.primitives[1].type);
            AssertNumbers(new[] { 0.7, 0.03 }, msg.primitives[1].dimensions);   // height, radius
            AssertPosition(msg.primitive_poses[1], 0.5, 0.3, 0.35);

            Assert.AreEqual(SolidPrimitiveMsg.SPHERE, msg.primitives[2].type);
            AssertNumbers(new[] { 0.05 }, msg.primitives[2].dimensions);
            AssertPosition(msg.primitive_poses[2], 0.0, 0.0, 0.8);

            foreach (var pose in msg.primitive_poses)
                Assert.AreEqual(1.0, System.Math.Abs(pose.orientation.w), 1e-5, "The shapes are not turned relative to the table.");
        }

        [Test]
        public void CompoundRootsWithoutPrimitives_SendNothing()
        {
            root = new GameObject("empty");
            var shapes = new GameObject("Collision").transform;
            shapes.SetParent(root.transform, false);
            var publisher = root.AddComponent<CollisionObjectPublisher>();
            publisher.compoundRoots = new[] { shapes };

            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("No Unity primitives"));
            Assert.IsFalse(publisher.TryBuildGeometry(new CollisionObjectMsg(), out _));
        }

        [Test]
        public void CollisionMesh_IsPublishedInPlaceOfTheDrawnMesh()
        {
            // Drawn: a sphere (515 vertices). Collided with: four points.
            root = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var publisher = root.AddComponent<CollisionObjectPublisher>();
            publisher.isMesh = true;
            publisher.collisionMesh = Tetrahedron("Cube_collision");

            var msg = new CollisionObjectMsg();
            Assert.IsTrue(publisher.TryBuildGeometry(msg, out bool sendsMesh));
            Assert.IsTrue(sendsMesh);
            Assert.AreEqual(1, msg.meshes.Length);
            Assert.AreEqual(4, msg.meshes[0].vertices.Length);
            Assert.AreEqual(4, msg.meshes[0].triangles.Length);
            // Unity (1, 2, 3) is ROS (1, 3, 2).
            Assert.AreEqual(1.0, msg.meshes[0].vertices[3].x, 1e-6);
            Assert.AreEqual(3.0, msg.meshes[0].vertices[3].y, 1e-6);
            Assert.AreEqual(2.0, msg.meshes[0].vertices[3].z, 1e-6);

            Object.DestroyImmediate(publisher.collisionMesh);
        }

        [Test]
        public void WithoutACollisionMesh_TheDrawnMeshIsPublished()
        {
            root = new GameObject("object");
            root.AddComponent<MeshFilter>().sharedMesh = Tetrahedron("shape");
            var publisher = root.AddComponent<CollisionObjectPublisher>();
            publisher.isMesh = true;

            var msg = new CollisionObjectMsg();
            Assert.IsTrue(publisher.TryBuildGeometry(msg, out bool sendsMesh));
            Assert.IsTrue(sendsMesh);
            Assert.AreEqual(4, msg.meshes[0].vertices.Length);

            Object.DestroyImmediate(root.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void AMeshNamedLikeAPrimitive_IsStillAMesh_WhenMarkedAsOne()
        {
            // Simulation assets are full of meshes called "Cube": with isMesh off, the name alone
            // would turn this one into a box the size of the object's scale.
            root = new GameObject("object");
            root.AddComponent<MeshFilter>().sharedMesh = Tetrahedron("Cube");
            var publisher = root.AddComponent<CollisionObjectPublisher>();

            var asPrimitive = new CollisionObjectMsg();
            Assert.IsTrue(publisher.TryBuildGeometry(asPrimitive, out bool sendsMesh));
            Assert.IsFalse(sendsMesh);
            Assert.AreEqual(SolidPrimitiveMsg.BOX, asPrimitive.primitives[0].type);

            publisher.isMesh = true;
            var asMesh = new CollisionObjectMsg();
            Assert.IsTrue(publisher.TryBuildGeometry(asMesh, out sendsMesh));
            Assert.IsTrue(sendsMesh);

            Object.DestroyImmediate(root.GetComponent<MeshFilter>().sharedMesh);
        }

        private static Mesh Tetrahedron(string name)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.forward, new Vector3(1f, 2f, 3f) };
            mesh.triangles = new[] { 0, 1, 2, 0, 3, 1, 1, 3, 2, 2, 3, 0 };
            return mesh;
        }

        private static void AssertNumbers(double[] expected, double[] actual)
        {
            Assert.AreEqual(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++) Assert.AreEqual(expected[i], actual[i], 1e-5, $"dimension {i}");
        }

        private static void AssertPosition(RosMessageTypes.Geometry.PoseMsg pose, double x, double y, double z)
        {
            Assert.AreEqual(x, pose.position.x, 1e-5, "x");
            Assert.AreEqual(y, pose.position.y, 1e-5, "y");
            Assert.AreEqual(z, pose.position.z, 1e-5, "z");
        }
    }
}
