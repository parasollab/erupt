using System.Collections.Generic;
using System.Linq;
using Erupt.Plugins.MoveIt;
using Erupt.Ros;
using Erupt.Ros.Tests;
using NUnit.Framework;
using RosMessageTypes.Moveit;
using RosMessageTypes.Shape;
using UnityEditor;
using UnityEngine;

namespace Erupt.Plugins.SimImport.Editor.Tests
{
    /// <summary>
    /// End to end, from the numbers in the bundle to the messages on the wire: an imported
    /// environment, shared with the planning scenes of three robots that stand where the
    /// simulator's three robots stood, reaches each planning scene at the pose it had relative to
    /// that robot in the simulator. The expected poses are computed here from the bundle alone,
    /// in the simulator's frame, without any of the importer's conversions.
    /// </summary>
    public class ImportedEnvironmentPlanningSceneTests
    {
        private static readonly string[] Namespaces = { "robot1", "robot2", "robot3" };
        private static readonly string[] SimRobots = { "left", "right", "wall" };

        private FakeRosBus bus;
        private PlanningSceneFanout fanout;
        private EnvironmentBundle bundle;
        private GameObject environment;
        private readonly List<GameObject> created = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            Fixtures.DeleteOutput();
            EnvironmentImportSettings settings = Fixtures.Settings(Fixtures.Cell);
            settings.publishGround = true;
            EnvironmentImportResult result = EnvironmentImporter.Run(settings);
            Assert.IsTrue(result.Succeeded, result.Report.ToMarkdown());
            bundle = result.Bundle;

            // The scene's world origin is somewhere, turned: nothing may depend on it.
            var origin = new GameObject("origin").transform;
            origin.SetPositionAndRotation(new Vector3(-2f, 0.3f, 5f), Quaternion.Euler(0f, 110f, 0f));
            created.Add(origin.gameObject);
            environment = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(result.PrefabPath));
            environment.transform.SetPositionAndRotation(origin.position, origin.rotation);
            created.Add(environment);

            // One planning scene per robot, its frame where the importer puts a robot's planning
            // frame: on the simulator's base link (EnvironmentSceneTests checks that it does).
            bus = new FakeRosBus();
            fanout = new PlanningSceneFanout();
            for (int i = 0; i < 3; i++)
            {
                BundleRobot sim = bundle.Robot(SimRobots[i]);
                BundleLink simBase = sim.Link(sim.arms[0].baseLink);
                var frame = new GameObject(Namespaces[i] + " planning frame").transform;
                frame.SetPositionAndRotation(origin.TransformPoint(SimConversion.Position(simBase.position)),
                    origin.rotation * SimConversion.Rotation(simBase.rotation));
                created.Add(frame.gameObject);
                fanout.AddEndpoint(bus.Scoped(Namespaces[i]), Namespaces[i], frame, "world");
            }

            foreach (CollisionObjectPublisher publisher in environment.GetComponentsInChildren<CollisionObjectPublisher>(true))
                Assert.IsTrue(((ICollisionObjectSink)fanout).ObjectChanged(publisher, true), publisher.objectId);
        }

        [TearDown]
        public void TearDown()
        {
            fanout?.Dispose();
            foreach (GameObject go in created)
                if (go != null) Object.DestroyImmediate(go);
            created.Clear();
            Fixtures.DeleteOutput();
        }

        private CollisionObjectMsg Sent(string ns, string id) =>
            bus.PublishedOn($"/{ns}/collision_object").Cast<CollisionObjectMsg>().Single(m => m.id == id);

        // The pose of a body relative to a robot's base link, in the simulator's frame.
        private void Relative(int robot, BundleBody body, out Vector3 position, out Quaternion rotation)
        {
            BundleRobot sim = bundle.Robot(SimRobots[robot]);
            BundleLink simBase = sim.Link(sim.arms[0].baseLink);
            Quaternion inverse = Quaternion.Inverse(Fixtures.Q(simBase.rotation));
            position = inverse * (Fixtures.V(body.position) - Fixtures.V(simBase.position));
            rotation = inverse * Fixtures.Q(body.rotation);
        }

        [Test]
        public void EveryBody_ReachesEveryPlanningScene_AtItsPoseRelativeToThatRobot()
        {
            foreach (BundleBody body in bundle.bodies)
            {
                for (int i = 0; i < 3; i++)
                {
                    CollisionObjectMsg msg = Sent(Namespaces[i], body.id);
                    Assert.AreEqual(CollisionObjectMsg.ADD, msg.operation);
                    Assert.AreEqual("world", msg.header.frame_id);

                    Relative(i, body, out Vector3 position, out Quaternion rotation);
                    var sentPosition = new Vector3((float)msg.pose.position.x, (float)msg.pose.position.y, (float)msg.pose.position.z);
                    Assert.Less(Vector3.Distance(position, sentPosition), 2e-4f,
                        $"{body.id} for {Namespaces[i]}: expected {position:F4}, sent {sentPosition:F4}");
                    var sentRotation = new Quaternion((float)msg.pose.orientation.x, (float)msg.pose.orientation.y,
                        (float)msg.pose.orientation.z, (float)msg.pose.orientation.w);
                    Assert.Less(Quaternion.Angle(rotation, sentRotation), 0.05f,
                        $"{body.id} for {Namespaces[i]}: expected {rotation}, sent {sentRotation}");
                }
            }
            foreach (string ns in Namespaces)
                Assert.AreEqual(bundle.bodies.Length, bus.CountOn($"/{ns}/collision_object"), ns);
        }

        [Test]
        public void Primitives_GoOutWithTheSimulatorsSizes_PosedInTheBody()
        {
            BundleBody table = bundle.bodies.First(b => b.id == "table");
            CollisionObjectMsg msg = Sent("robot2", "table");
            Assert.AreEqual(0, msg.meshes.Length);
            Assert.AreEqual(table.primitives.Length, msg.primitives.Length);

            for (int i = 0; i < table.primitives.Length; i++)
            {
                BundlePrimitive source = table.primitives[i];
                SolidPrimitiveMsg sent = msg.primitives[i];
                if (source.shape == "box")
                {
                    Assert.AreEqual(SolidPrimitiveMsg.BOX, sent.type);
                    for (int axis = 0; axis < 3; axis++) Assert.AreEqual(source.size[axis], sent.dimensions[axis], 1e-5, $"box axis {axis}");
                }
                else
                {
                    Assert.AreEqual(SolidPrimitiveMsg.CYLINDER, sent.type);
                    Assert.AreEqual(source.size[2], sent.dimensions[0], 1e-5, "height");
                    Assert.AreEqual(source.size[0] * 0.5, sent.dimensions[1], 1e-5, "radius");
                }
                Assert.AreEqual(source.position[0], msg.primitive_poses[i].position.x, 1e-5);
                Assert.AreEqual(source.position[1], msg.primitive_poses[i].position.y, 1e-5);
                Assert.AreEqual(source.position[2], msg.primitive_poses[i].position.z, 1e-5);
            }

            // A ball is a sphere in the simulator and the hull of one here: a mesh.
            Assert.AreEqual(1, Sent("robot1", "ball").meshes.Length);
            Assert.AreEqual(0, Sent("robot1", "ball").primitives.Length);
        }

        [Test]
        public void ACollisionMesh_GoesOutWithTheSimulatorsVertices()
        {
            // The loose bracket: MuJoCo collides with the hull of its mesh, ten points.
            BundleBody bracket = bundle.bodies.First(b => b.id == "bracket");
            MeshMsg sent = Sent("robot3", "bracket").meshes.Single();
            Mesh expected = bundle.BuildMesh(bracket.collisionMesh, "expected");
            try
            {
                Assert.AreEqual(expected.vertexCount, sent.vertices.Length);
                Assert.AreEqual(bundle.TriangleCount(bracket.collisionMesh), sent.triangles.Length);
                Vector3[] unity = expected.vertices;
                for (int i = 0; i < unity.Length; i++)
                {
                    // Back in the simulator's axes: Unity (x, y, z) is the simulator's (x, z, y).
                    Assert.AreEqual(unity[i].x, sent.vertices[i].x, 1e-6);
                    Assert.AreEqual(unity[i].z, sent.vertices[i].y, 1e-6);
                    Assert.AreEqual(unity[i].y, sent.vertices[i].z, 1e-6);
                }
                // An L-shaped bracket lying flat is 2 cm thick along the simulator's z.
                double low = sent.vertices.Min(v => v.z), high = sent.vertices.Max(v => v.z);
                Assert.AreEqual(0.02, high - low, 1e-5);
            }
            finally
            {
                Object.DestroyImmediate(expected);
            }
        }
    }
}
