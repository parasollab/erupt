#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.MoveIt;
using Erupt.Robot;
using Erupt.Ros;
using Erupt.Ros.Tests;
using Erupt.Ui;
using RosMessageTypes.BuiltinInterfaces;
using RosMessageTypes.Moveit;
using RosMessageTypes.Sensor;
using RosMessageTypes.Trajectory;

namespace Erupt.App.Guide.Tests
{
    /// <summary>
    /// The reference scene with its guide, on the fake bus: the scene's own ERUPT root, robot,
    /// plugins and tier UI, and a ROS side that answers plan requests and reports the joint
    /// states the test gives it. The user's actions are made the way the UI makes them (a
    /// select on the handle, a press on a menu button, a drag of the hand). Skipped in a
    /// project that does not have the scene.
    /// </summary>
    public abstract class GuideSceneFixture
    {
        protected const string ScenePath = "Assets/Scenes/KitchenFR3.unity";

        protected FakeRosBus bus;
        protected MemoryUserSettingsStore settings;
        protected Scene scene;
        private GameObject rosConnection;

        protected Camera cam;
        protected TierUiRig ui;
        protected PluginHost host;
        protected MoveItPlugin moveIt;
        protected SelectionService selection;
        protected RobotInstance robot;
        protected DemoGuide guide;

        /// <summary>Set before the scene is loaded: what the user's settings hold from an earlier session.</summary>
        protected virtual void SeedSettings(MemoryUserSettingsStore store) { }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            Assume.That(File.Exists(ScenePath), "The reference scene is not in this project.");

            bus = new FakeRosBus();
            RosBus.Override(bus);
            // The scene's visualization suite asks the connector itself for a connection: give it
            // one that never connects, or a real one keeps trying (and logging) into later tests.
            rosConnection = IdleRosConnection.Create();
            settings = new MemoryUserSettingsStore();
            SeedSettings(settings);
            UserSettings.Store = settings;
            // The scene carries the XR rig, which reports missing devices when run headless.
            LogAssert.ignoreFailingMessages = true;
            AnswerPlans();

            yield return EditorSceneManager.LoadSceneAsyncInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Additive));
            scene = SceneManager.GetSceneByPath(ScenePath);
            Assert.IsTrue(scene.IsValid() && scene.isLoaded);
            SceneManager.SetActiveScene(scene);
            yield return null;
            yield return null;
            yield return new WaitForFixedUpdate();
            yield return null;

            host = Find<PluginHost>();
            ui = Find<TierUiRig>();
            selection = Find<SelectionService>();
            guide = Find<DemoGuide>();
            Assert.IsNotNull(host, "the ERUPT root");
            Assert.IsNotNull(guide, "The reference scene has the guide.");
            Assert.IsTrue(host.TryGet(out moveIt), "the MoveIt plugin");
            robot = host.Context.Robots.All.Single(r => r.gameObject.scene == scene);
            cam = Camera.main;
            Assert.IsNotNull(cam);

            // The ROS robot stands at its ready pose, and says so.
            ReportJoints(ReadyNames, ReadyPositions);
            // The view has settled on the robot, and the guide has found the scene, however long
            // the first frames took.
            yield return Seconds(0.5f);
            var controls = Find<Erupt.Interaction.Backends.DesktopControls>();
            yield return Until(() => (controls == null || !controls.FirstViewPending) && guide.Card != null && guide.Step != GuideStep.Unavailable,
                10f, "the view of the robot and the guide's first step");
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (scene.IsValid() && scene.isLoaded) yield return SceneManager.UnloadSceneAsync(scene);
            scene = default;
            if (rosConnection != null) UnityEngine.Object.DestroyImmediate(rosConnection);
            RosBus.Reset();
            RobotRegistry.Default.SetBus(null);
            UserSettings.Store = null;
            LogAssert.ignoreFailingMessages = false;
        }

        protected T Find<T>() where T : Component =>
            UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None).FirstOrDefault(c => c.gameObject.scene == scene);

        // Frames, not WaitForSeconds: a headless run renders thousands of frames a second.
        protected static IEnumerator Seconds(float seconds)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        protected static IEnumerator Until(Func<bool> condition, float seconds, string what)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!condition() && Time.realtimeSinceStartup < end) yield return null;
            Assert.IsTrue(condition(), $"Timed out waiting for {what}.");
        }

        // ---- what the user does -----------------------------------------------------------------------

        protected Transform Handle => robot.Interaction.Handle;
        protected Transform Hand => robot.Model.EndEffector;

        /// <summary>Select the end effector the way a press on its handle does.</summary>
        protected IEnumerator SelectHand()
        {
            Collider collider = Handle.GetComponentInChildren<Collider>();
            Assert.IsNotNull(collider, "The handle can be pointed at.");
            Vector3 from = cam.transform.position;
            Assert.IsTrue(collider.Raycast(new Ray(from, (collider.bounds.center - from).normalized), out RaycastHit hit, 100f));
            robot.Interaction.SelectFromHit(hit);
            yield return null;
            yield return null;
            Assert.AreEqual(SelectionKind.EndEffector, selection.CurrentKind);
        }

        /// <summary>Press a button of the menu on the selection.</summary>
        protected IEnumerator Press(string verbId)
        {
            Button button = ui.TierTwo.ButtonFor(verbId);
            Assert.IsNotNull(button, $"'{verbId}' is on the menu.");
            Assert.IsTrue(button.interactable, $"'{verbId}' can be pressed.");
            button.onClick.Invoke();
            yield return null;
            yield return null;
        }

        /// <summary>Carry the hand by an offset, as a drag of its handle does, and let go.</summary>
        protected IEnumerator MoveHand(Vector3 offset)
        {
            Vector3 target = Hand.position + offset;
            robot.Model.BeginInteraction();
            for (int i = 0; i < 40; i++)
            {
                robot.Model.TrySolveToTarget(target);
                yield return null;
            }
            robot.Model.EndInteraction();
            yield return null;
        }

        // ---- the fake ROS side ------------------------------------------------------------------------

        protected string CommandTopic => "/" + robot.Profile.trajectoryCommandTopic;
        protected string[] ReadyNames => robot.Names.ToRos(robot.Profile.InitialPose.joints.Select(j => j.joint).ToArray());
        protected double[] ReadyPositions => robot.Profile.InitialPose.joints.Select(j => (double)j.value).ToArray();

        protected void ReportJoints(string[] rosNames, double[] positions) =>
            bus.Inbound("/joint_states", new JointStateMsg { name = rosNames, position = positions });

        /// <summary>The trajectory the app last sent to the robot's controller; null when it sent none.</summary>
        protected JointTrajectoryMsg LastCommand => bus.PublishedOn(CommandTopic).OfType<JointTrajectoryMsg>().LastOrDefault();

        /// <summary>The ROS robot arrives at the end of the trajectory it was last sent, and says so until the app has taken note.</summary>
        protected IEnumerator RosRobotArrives()
        {
            JointTrajectoryMsg sent = LastCommand;
            Assert.IsNotNull(sent, "A trajectory was sent to the robot.");
            MoveItPlanningClient client = moveIt.SessionFor(robot).Client;
            float end = Time.realtimeSinceStartup + 5f;
            while (client.IsFollowingExecution && Time.realtimeSinceStartup < end)
            {
                ReportJoints(sent.joint_names, sent.points[^1].positions);
                yield return null;
            }
            Assert.IsFalse(client.IsFollowingExecution, "The app noticed that the robot arrived.");
            yield return null;
            yield return null;
        }

        /// <summary>The requests the planner was sent, oldest first.</summary>
        protected readonly System.Collections.Generic.List<MotionPlanRequestMsg> planRequests = new();

        /// <summary>When set, MoveIt answers plan requests with this error instead of a plan.</summary>
        protected int? planError;

        // MoveIt's answer to a plan request: straight from the start state to the goal constraints.
        private void AnswerPlans()
        {
            bus.SetServiceHandler("/plan_kinematic_path", message =>
            {
                MotionPlanRequestMsg request = ((GetMotionPlanRequest)message).motion_plan_request;
                planRequests.Add(request);
                if (planError.HasValue)
                    return new GetMotionPlanResponse(new MotionPlanResponseMsg { error_code = new MoveItErrorCodesMsg { val = planError.Value } });
                JointConstraintMsg[] goal = request.goal_constraints[0].joint_constraints;
                JointStateMsg start = request.start_state.joint_state;
                string[] joints = goal.Select(c => c.joint_name).ToArray();
                double[] from = joints.Select(j => start.position[Array.IndexOf(start.name, j)]).ToArray();
                double[] to = goal.Select(c => c.position).ToArray();
                return new GetMotionPlanResponse(new MotionPlanResponseMsg
                {
                    error_code = new MoveItErrorCodesMsg { val = MoveItErrorCodesMsg.SUCCESS },
                    planning_time = 0.1,
                    group_name = request.group_name,
                    trajectory = new RobotTrajectoryMsg
                    {
                        joint_trajectory = new JointTrajectoryMsg
                        {
                            joint_names = joints,
                            points = new[]
                            {
                                new JointTrajectoryPointMsg { positions = from, time_from_start = new DurationMsg { sec = 0 } },
                                new JointTrajectoryPointMsg { positions = to, time_from_start = new DurationMsg { sec = 2 } }
                            }
                        }
                    }
                });
            });
        }
    }
}
#endif
