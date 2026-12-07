using NUnit.Framework;
using RosMessageTypes.Geometry;
using UnityEngine;
using Erupt.Ros;

namespace Erupt.Plugins.Correction.Tests
{
    /// <summary>The rollout file, the change of frame, how a push fades, and a rollout made ready for a robot.</summary>
    public class RolloutTests
    {
        private ChainModel model;
        private GameObject frame;

        [SetUp]
        public void SetUp()
        {
            model = new ChainModel();
            // A planning frame that is not the world: turned and off the origin.
            frame = new GameObject("planning frame");
            frame.transform.SetPositionAndRotation(new Vector3(1f, 0.5f, -2f), Quaternion.Euler(0f, 70f, 0f));
            model.Root.SetParent(frame.transform, false);
        }

        [TearDown]
        public void TearDown()
        {
            model.Destroy();
            Object.DestroyImmediate(frame);
        }

        // --- the file ------------------------------------------------------------------

        [Test]
        public void ARolloutFile_IsReadBack()
        {
            Rollout written = TestRollouts.For(model, frame.transform);

            Assert.IsTrue(Rollout.TryParse(TestRollouts.Json(written), out Rollout read, out string problem), problem);
            Assert.AreEqual(TestRollouts.Steps, read.steps);
            Assert.AreEqual(8, read.JointCount);
            Assert.AreEqual((TestRollouts.Steps - 1) / TestRollouts.Rate, read.Duration, 1e-5f);
            Assert.IsTrue(read.HasToolPoses);
            Assert.AreEqual(2, read.objects.Length);
        }

        [Test]
        public void AFileThatIsNotARollout_IsRefusedWithWhatIsWrong()
        {
            Assert.IsFalse(Rollout.TryParse("", out _, out string empty));
            StringAssert.Contains("empty", empty);

            Assert.IsFalse(Rollout.TryParse("{ not json", out _, out string invalid));
            StringAssert.Contains("not valid JSON", invalid);

            Assert.IsFalse(Rollout.TryParse("{\"format\":\"something-else\"}", out _, out string other));
            StringAssert.Contains("not a rollout file", other);

            Rollout rollout = TestRollouts.For(model, frame.transform);
            rollout.positions = new float[10];
            Assert.IsFalse(Rollout.TryParse(TestRollouts.Json(rollout), out _, out string sizes));
            StringAssert.Contains("joint values", sizes);

            rollout = TestRollouts.For(model, frame.transform);
            rollout.objects[0].poses = new float[7];
            Assert.IsFalse(Rollout.TryParse(TestRollouts.Json(rollout), out _, out string poses));
            StringAssert.Contains(TestRollouts.Cup, poses);
        }

        [Test]
        public void BaseFrame_IsTheCoresChangeOfAxes_AndGoesBothWays()
        {
            // x, y, z, then w, x, y, z of a right-handed, z-up pose.
            float[] pose = { 0.3f, -0.2f, 0.7f, 0.5f, 0.5f, -0.5f, 0.5f };

            Pose unity = BaseFrame.ToUnity(pose, 0);

            Assert.That(Vector3.Distance(unity.position, RosUnityConversion.RosToUnityPosition(new PointMsg(0.3, -0.2, 0.7))), Is.LessThan(1e-6f));
            Quaternion expected = RosUnityConversion.RosToUnityQuaternion(new QuaternionMsg(0.5, -0.5, 0.5, 0.5));
            Assert.That(Quaternion.Angle(unity.rotation, expected), Is.LessThan(1e-3f));

            var back = new float[7];
            BaseFrame.FromUnity(unity, back, 0);
            for (int i = 0; i < 7; i++) Assert.AreEqual(pose[i], back[i], 1e-6f, $"value {i}");
            Assert.AreEqual(new Vector3(1f, 3f, 2f), BaseFrame.VectorFromUnity(new Vector3(1f, 2f, 3f)));
        }

        // --- after a push --------------------------------------------------------------

        [Test]
        public void APush_FadesSmoothly_OverTheRecoveryTime()
        {
            Assert.AreEqual(1f, PathDeformation.Remaining(0f, 1f));
            Assert.AreEqual(1f, PathDeformation.Remaining(-0.3f, 1f), "not let go of yet");
            Assert.AreEqual(0.5f, PathDeformation.Remaining(0.5f, 1f), 1e-6f);
            Assert.AreEqual(0f, PathDeformation.Remaining(1f, 1f));
            Assert.AreEqual(0f, PathDeformation.Remaining(7f, 1f));
            for (int i = 1; i <= 20; i++)
                Assert.Less(PathDeformation.Remaining(i * 0.05f, 1f), PathDeformation.Remaining((i - 1) * 0.05f, 1f), $"at {i * 0.05f} s");
            // It leaves the push and reaches the path without a corner.
            Assert.That(1f - PathDeformation.Remaining(0.01f, 1f), Is.LessThan(0.001f));
            Assert.That(PathDeformation.Remaining(0.99f, 1f), Is.LessThan(0.001f));
            Assert.AreEqual(0f, PathDeformation.Remaining(0.1f, 0f), "no recovery time: back at once");
        }

        // --- ready for a robot ---------------------------------------------------------

        [Test]
        public void Tracks_FindTheToolPointInTheEndEffectorLink()
        {
            Rollout rollout = TestRollouts.For(model, frame.transform);

            RolloutTracks tracks = RolloutTracks.Build(rollout, model, frame.transform, null, _ => null, out string problem);

            Assert.IsNotNull(tracks, problem);
            Assert.That(Vector3.Distance(tracks.ToolInEndEffector.position, TestRollouts.Tool.position), Is.LessThan(1e-4f));
            Assert.That(Quaternion.Angle(tracks.ToolInEndEffector.rotation, TestRollouts.Tool.rotation), Is.LessThan(0.05f));
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 5, 6 }, tracks.ArmColumns, "the finger is not a joint of the arm");
            Assert.AreEqual(TestRollouts.Steps, tracks.PlannedTool.Length);
        }

        [Test]
        public void Tracks_WithoutToolPosesInTheFile_FollowTheEndEffectorLink()
        {
            Rollout rollout = TestRollouts.For(model, frame.transform, toolPoses: false);

            RolloutTracks tracks = RolloutTracks.Build(rollout, model, frame.transform, null, _ => null, out string problem);

            Assert.IsNotNull(tracks, problem);
            Assert.AreEqual(Pose.identity, tracks.ToolInEndEffector);
            model.ApplyJointState(new[] { "j1", "j2", "j3", "j4", "j5", "j6", "j7" }, TestRollouts.JointsAt(33));
            Pose endEffector = Poses.LocalTo(frame.transform, model.EndEffector);
            Assert.That(Vector3.Distance(tracks.PlannedTool[33].position, endEffector.position), Is.LessThan(1e-5f));
        }

        [Test]
        public void ARolloutOfAnotherRobotModel_IsRefused()
        {
            Rollout rollout = TestRollouts.For(model, frame.transform);
            // The same joint angles on an arm that is not this one: the tool is elsewhere.
            for (int step = 0; step < rollout.steps; step++)
                rollout.positions[step * rollout.JointCount + 3] += 0.4f * step / rollout.steps;

            RolloutTracks tracks = RolloutTracks.Build(rollout, model, frame.transform, null, _ => null, out string problem);

            Assert.IsNull(tracks);
            StringAssert.Contains("not recorded with this robot model", problem);
        }

        [Test]
        public void ARolloutWithJointsTheRobotLacks_IsRefused_NamingThem()
        {
            Rollout rollout = TestRollouts.For(model, frame.transform);
            rollout.jointNames[2] = "elbow_of_another_robot";

            RolloutTracks tracks = RolloutTracks.Build(rollout, model, frame.transform, null, _ => null, out string problem);

            Assert.IsNull(tracks);
            StringAssert.Contains("elbow_of_another_robot", problem);
        }

        [Test]
        public void Tracks_ListWhatTheSceneLacks_AndWhatLeavesTheJointLimits()
        {
            Rollout rollout = TestRollouts.For(model, frame.transform);
            // The finger opens further than its limit of 0.04 m at one step.
            rollout.positions[10 * rollout.JointCount + 7] = 0.06f;
            var vase = new GameObject(TestRollouts.Vase);

            RolloutTracks tracks = RolloutTracks.Build(rollout, model, frame.transform, null,
                id => id == TestRollouts.Vase ? vase : null, out string problem);

            Assert.IsNotNull(tracks, problem);
            CollectionAssert.AreEqual(new[] { TestRollouts.Cup }, tracks.MissingObjects);
            Assert.AreEqual(1, tracks.OutsideLimits.Count);
            Assert.AreEqual("finger", tracks.OutsideLimits[0].joint);
            Assert.AreEqual(0.02f, tracks.OutsideLimits[0].excess, 1e-4f);
            Object.DestroyImmediate(vase);
        }

        [Test]
        public void AnObjectIsCarried_WhileItKeepsItsPlaceAtAToolThatTravels()
        {
            Rollout rollout = TestRollouts.For(model, frame.transform);
            RolloutTracks tracks = RolloutTracks.Build(rollout, model, frame.transform, null, _ => null, out _);
            ObjectTrack cup = tracks.Objects[0], vase = tracks.Objects[1];

            Assert.IsTrue(cup.MovesInRollout);
            Assert.IsFalse(vase.MovesInRollout);
            for (int step = 0; step < tracks.Steps; step++)
            {
                bool carried = step >= TestRollouts.PickStep && step <= TestRollouts.PlaceStep;
                Assert.AreEqual(carried, cup.Carried[step], $"cup at step {step}");
                Assert.IsFalse(vase.Carried[step], $"vase at step {step}");
            }
        }

        [Test]
        public void AnObjectResting_BesideAToolThatRests_IsNotCarried()
        {
            var tool = new Pose[30];
            var thing = new Pose[30];
            for (int step = 0; step < 30; step++)
            {
                // The tool waits for ten steps, then leaves.
                tool[step] = new Pose(new Vector3(0.01f * Mathf.Max(0, step - 10), 0.2f, 0f), Quaternion.identity);
                thing[step] = new Pose(new Vector3(0.02f, 0.1f, 0f), Quaternion.identity);
            }

            CollectionAssert.DoesNotContain(RolloutTracks.FindCarried(thing, tool), true);
        }
    }
}
