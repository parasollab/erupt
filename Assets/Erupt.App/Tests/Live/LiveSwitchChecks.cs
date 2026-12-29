using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Erupt.Plugins.RobotSwitch;
using Erupt.Robot;

namespace Erupt.App.Live.Tests
{
    /// <summary>Switching robots: asked from a robot's manager, followed by the scene, against the real stack.</summary>
    public abstract partial class LiveSceneFixture
    {
        /// <summary>
        /// A robot is switched to another model and back, as the Robot tab does it. After each
        /// switch the robot in the scene is the one the ROS side runs, it mirrors the new
        /// stack's joint states, a box that was in the scene before is in the new robot's
        /// planning scene where it stands in the app, and the new robot plans and executes.
        /// </summary>
        /// <remarks>
        /// Needs the ROS side started with a robot manager (<c>switchable.launch.py</c>).
        /// Without one the test is ignored: a stack that cannot switch is not a fault of the app.
        /// </remarks>
        protected static IEnumerator AssertRobotIsSwitchedAndBack(Func<RobotInstance> arm, string preferred = "ur5e")
        {
            Host.TryGet(out RobotSwitchPlugin switcher);
            Assert.IsNotNull(switcher, "The robot-switch plugin is registered.");
            RobotInstance robot = arm();
            string id = robot.Id;
            RobotSwitchSession session = switcher.SessionFor(robot);
            Assert.IsNotNull(session, $"The robot-switch plugin serves '{id}'.");

            bool silent = false;
            yield return LiveRos.Until(() => session.ManagerPresent, 8f, t => silent = t);
            if (silent)
                Assert.Ignore($"The ROS side of '{id}' runs no robot manager. Start it with switchable.launch.py to run this test.");
            yield return LiveRos.Until(() => switcher.SessionFor(arm())?.Status?.state == "ready", 150f, $"the robot manager of '{id}' to be ready");

            // A scene that starts with another robot than its ROS side takes the ROS side's robot first.
            yield return LiveRos.Until(() => arm() != null && arm().Profile.rosRobotName == switcher.SessionFor(arm())?.Status?.active_robot,
                                       20f, $"the robot '{id}' in the scene to be the one its ROS side runs");
            string original = arm().Profile.rosRobotName;
            string[] offered = switcher.Offered(arm());
            Assert.IsNotEmpty(offered, "The manager and the scene know a robot to switch to.");
            string other = offered.Contains(preferred) ? preferred : offered.Contains("fr3") ? "fr3" : offered[0];

            // A box that has to be there, at the same place, for every robot.
            GameObject box = AddShape(PrimitiveType.Cube, arm().PlanningFrame, new Vector3(0.55f, 0.35f, 0.25f), Quaternion.identity,
                                      new Vector3(0.08f, 0.08f, 0.08f));
            string boxId = IdOf(box);
            yield return AssertInPlanningScene(arm(), box, boxId);
            Vector3 boxAt = box.transform.position;

            foreach (string target in new[] { other, original })
            {
                RobotInstance before = arm();
                Vector3 baseAt = before.transform.position;
                int refusalsBefore = Refusals.Count;
                Context.Robots.SetActive(before);
                switcher.Switch(before, target);
                Assert.IsEmpty(Refusals.Skip(refusalsBefore).Select(r => r.Reason).ToList(), $"Switching to '{target}' is not refused.");
                yield return LiveRos.Until(() => (arm() != null && arm().Profile.rosRobotName == target) || Refusals.Count > refusalsBefore,
                                           300f, $"the robot '{id}' in the scene to become '{target}' ({switcher.StatusSummary})");
                Assert.IsEmpty(Refusals.Skip(refusalsBefore).Select(r => r.Reason).ToList(), $"The switch to '{target}' succeeded.");

                RobotInstance now = arm();
                Assert.AreNotSame(before, now);
                Assert.IsTrue(before == null, "The old robot is gone.");
                Assert.AreEqual(id, now.Id);
                Assert.AreSame(now, Context.Robots.Active);
                Assert.Less(Vector3.Distance(baseAt, now.transform.position), 1e-3f, "The new robot stands where the old one stood.");
                Assert.IsEmpty(now.Validate(), "The new robot is a complete robot.");
                // The status says the robot is ready a moment before the action's result arrives.
                yield return LiveRos.Until(() => switcher.StatusSummary == $"Robot: {target}", 10f, $"the Robot tab to name '{target}' ({switcher.StatusSummary})");
                Debug.Log($"[switch] '{id}' is now '{target}': {switcher.Message}");

                // The new robot hears the new stack, and the box is in its planning scene where it stands in the app.
                yield return AssertJointStatesMirrored(now);
                Assert.IsTrue(box != null, "The box is still in the scene.");
                Assert.Less(Vector3.Distance(boxAt, box.transform.position), 1e-3f, "The box did not move.");
                yield return AssertInPlanningScene(now, box, boxId, 30f);
                yield return AssertPlanAndExecute(now, new Vector3(0.06f, -0.08f, 0.06f));
            }

            DeleteWithVerb(box);
            yield return AssertNotInPlanningScene(arm(), boxId);
            AssertNoExceptions();
        }
    }
}
