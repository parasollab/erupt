using NUnit.Framework;
using UnityEngine;

namespace Erupt.Plugins.SimImport.Editor.Tests
{
    public class RobotPlacementTests
    {
        private static float[] Yaw(float degrees)
        {
            float half = degrees * Mathf.Deg2Rad * 0.5f;
            return new[] { 0f, 0f, Mathf.Sin(half), Mathf.Cos(half) };
        }

        private static void AssertVector(Vector3 expected, Vector3 actual, string what = "") =>
            Assert.Less(Vector3.Distance(expected, actual), 1e-4f, $"{what} expected {expected:F4}, was {actual:F4}");

        private static void AssertRotation(Quaternion expected, Quaternion actual, string what = "") =>
            Assert.Less(Quaternion.Angle(expected, actual), 0.02f, $"{what} expected {expected.eulerAngles}, was {actual.eulerAngles}");

        [Test]
        public void Positions_SwapYAndZ()
        {
            AssertVector(new Vector3(1f, 3f, 2f), SimConversion.Position(new[] { 1f, 2f, 3f }));
            AssertVector(new Vector3(1.2f, 0.04f, 0.8f), SimConversion.Extents(new[] { 1.2f, 0.8f, 0.04f }));
        }

        [Test]
        public void AYawInTheSimulator_TurnsTheOtherWayAboutUnitysVertical()
        {
            // The simulator's x axis turned 30 degrees towards its y is Unity's x turned towards z.
            Quaternion rotation = SimConversion.Rotation(Yaw(30f));
            AssertVector(new Vector3(Mathf.Cos(30f * Mathf.Deg2Rad), 0f, Mathf.Sin(30f * Mathf.Deg2Rad)), rotation * Vector3.right);
            AssertVector(Vector3.up, rotation * Vector3.up);
            AssertRotation(Quaternion.identity, SimConversion.Rotation(new[] { 0f, 0f, 0f, 0f }), "A zero quaternion is no rotation.");
        }

        [Test]
        public void PrimitiveScales_MatchUnitysPrimitives()
        {
            AssertVector(new Vector3(1.2f, 0.04f, 0.8f), SimConversion.PrimitiveScale("box", new[] { 1.2f, 0.8f, 0.04f }));
            AssertVector(Vector3.one * 0.06f, SimConversion.PrimitiveScale("sphere", new[] { 0.06f, 0.06f, 0.06f }));
            // Unity's cylinder is 2 m tall at a y scale of 1.
            AssertVector(new Vector3(0.06f, 0.35f, 0.06f), SimConversion.PrimitiveScale("cylinder", new[] { 0.06f, 0.06f, 0.7f }));
        }

        [TestCase(0f)]
        [TestCase(40f)]
        [TestCase(-90f)]
        [TestCase(120f)]
        public void ARobotAtYawPsi_HasAUnityYawOfNinetyMinusPsi(float psi)
        {
            RobotPlacement.LinkPose(null, new[] { 1f, 2f, 0.5f }, Yaw(psi), 0f, out Vector3 position, out Quaternion rotation);
            AssertVector(new Vector3(1f, 0.5f, 2f), position);
            AssertRotation(Quaternion.Euler(0f, 90f - psi, 0f), rotation);
        }

        [Test]
        public void AYawOffset_TurnsTheRobotAnticlockwiseSeenFromAbove()
        {
            RobotPlacement.LinkPose(null, new[] { 0f, 0f, 0f }, Yaw(0f), 30f, out _, out Quaternion rotation);
            AssertRotation(Quaternion.Euler(0f, 60f, 0f), rotation);
        }

        // A robot the way Robot Setup builds it: links in the URDF importer's frames, and a
        // PlanningFrame child that turns the base link's frame into ERUPT's world convention.
        private static GameObject Robot(out Transform baseLink, out Transform planningFrame)
        {
            var root = new GameObject("robot");
            root.transform.SetPositionAndRotation(new Vector3(7f, 8f, 9f), Quaternion.Euler(10f, 20f, 30f));
            baseLink = new GameObject("base").transform;
            baseLink.SetParent(root.transform, false);
            baseLink.localPosition = new Vector3(0.05f, 0.1f, -0.02f);
            baseLink.localRotation = Quaternion.Euler(0f, 25f, 0f);
            planningFrame = new GameObject("PlanningFrame").transform;
            planningFrame.SetParent(root.transform, false);
            planningFrame.SetPositionAndRotation(baseLink.position, baseLink.rotation * Quaternion.Euler(0f, -90f, 0f));
            return root;
        }

        [Test]
        public void ThePlacedRobotsPlanningFrame_IsTheSimulatorsBaseFrame()
        {
            // The property the import rests on: the robot's ROS world (its planning frame) lands
            // exactly on the simulator's base link, so a body that was at some pose relative to
            // the simulator's robot is at that pose in the planning scene.
            var origin = new GameObject("origin").transform;
            origin.SetPositionAndRotation(new Vector3(-3f, 0.2f, 4f), Quaternion.Euler(0f, 70f, 0f));
            GameObject prefabLike = Robot(out Transform prefabBase, out _);
            GameObject placed = Robot(out _, out Transform frame);
            try
            {
                float[] simPosition = { 2.43f, -1.64f, 0.75f };
                float[] simRotation = { 0.1f, -0.2f, 0.6f, 0.7681f };
                RobotPlacement.LinkPose(origin, simPosition, simRotation, 0f, out Vector3 linkPosition, out Quaternion linkRotation);
                RobotPlacement.RootPose(prefabLike.transform, prefabBase, linkPosition, linkRotation, out Vector3 rootPosition, out Quaternion rootRotation);
                placed.transform.SetPositionAndRotation(rootPosition, rootRotation);

                AssertVector(origin.TransformPoint(SimConversion.Position(simPosition)), frame.position, "planning frame position");
                AssertRotation(origin.rotation * SimConversion.Rotation(simRotation), frame.rotation, "planning frame rotation");
            }
            finally
            {
                Object.DestroyImmediate(origin.gameObject);
                Object.DestroyImmediate(prefabLike);
                Object.DestroyImmediate(placed);
            }
        }

        [Test]
        public void FindLink_LooksThroughTheWholeRobot()
        {
            GameObject robot = Robot(out Transform baseLink, out _);
            try
            {
                Assert.AreSame(baseLink, RobotPlacement.FindLink(robot.transform, "base"));
                Assert.AreSame(robot.transform, RobotPlacement.FindLink(robot.transform, "robot"));
                Assert.IsNull(RobotPlacement.FindLink(robot.transform, "tool0"));
                Assert.IsNull(RobotPlacement.FindLink(robot.transform, ""));
            }
            finally
            {
                Object.DestroyImmediate(robot);
            }
        }
    }
}
