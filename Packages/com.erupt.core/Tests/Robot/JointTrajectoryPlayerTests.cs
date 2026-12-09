using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using RosMessageTypes.BuiltinInterfaces;
using RosMessageTypes.Trajectory;
using Erupt.Robot;

namespace Erupt.Robot.Tests
{
    /// <summary>
    /// The speed of a trajectory replay: a factor of the trajectory's own timing, which may be
    /// changed while the replay runs.
    /// </summary>
    public class JointTrajectoryPlayerTests
    {
        private GameObject plainGo, scaledGo;

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(plainGo);
            Object.DestroyImmediate(scaledGo);
        }

        // Two players on the same trajectory in the same frames: whatever the frames take,
        // the one at half speed is half as far, so the test does not depend on the clock.
        [UnityTest]
        public IEnumerator Speed_IsAFactorOfTheTrajectorysOwnTiming_AndMayChangeWhileItPlays()
        {
            var plainRobot = new FakeRobotModel("joint");
            var scaledRobot = new FakeRobotModel("joint");
            plainGo = new GameObject("plain player");
            scaledGo = new GameObject("scaled player");
            var plain = plainGo.AddComponent<JointTrajectoryPlayer>();
            var scaled = scaledGo.AddComponent<JointTrajectoryPlayer>();
            plain.SetRobot(plainRobot);
            scaled.SetRobot(scaledRobot);
            Assert.AreEqual(1f, plain.Speed, "A trajectory plays as it was timed unless told otherwise.");

            // Long enough that neither comes to its end during the test.
            var trajectory = new JointTrajectoryMsg
            {
                joint_names = new[] { "joint" },
                points = new[]
                {
                    new JointTrajectoryPointMsg { positions = new[] { 0.0 }, time_from_start = new DurationMsg { sec = 0, nanosec = 0 } },
                    new JointTrajectoryPointMsg { positions = new[] { 1000.0 }, time_from_start = new DurationMsg { sec = 1000, nanosec = 0 } }
                }
            };
            scaled.Speed = 0.5f;
            plain.StartReplay(trajectory);
            scaled.StartReplay(trajectory);
            for (int i = 0; i < 10; i++) yield return null;

            float plainAt = plainRobot.Positions[0], scaledAt = scaledRobot.Positions[0];
            Assert.Greater(plainAt, 0f, "The replay is under way.");
            Assert.AreEqual(plainAt * 0.5f, scaledAt, plainAt * 0.01f + 1e-5f, "Half the speed, half as far.");

            // Changed while it plays: from the next frame on it covers twice the ground.
            scaled.Speed = 2f;
            for (int i = 0; i < 10; i++) yield return null;
            float plainStep = plainRobot.Positions[0] - plainAt, scaledStep = scaledRobot.Positions[0] - scaledAt;
            Assert.AreEqual(plainStep * 2f, scaledStep, plainStep * 0.02f + 1e-5f);

            scaled.Speed = -3f;
            Assert.Greater(scaled.Speed, 0f, "A replay never stands still or runs backwards.");
            scaled.Speed = float.NaN;
            Assert.AreEqual(1f, scaled.Speed);

            plain.StopReplay();
            scaled.StopReplay();
            yield return null;
            yield return null;
        }
    }
}
