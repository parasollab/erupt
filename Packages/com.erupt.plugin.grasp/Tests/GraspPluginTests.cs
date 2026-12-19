using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Erupt.Environment;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.Tests;
using Erupt.Robot;
using Erupt.Robot.Tests;
using Erupt.Ros.Tests;
using Erupt.Ui;
using RosMessageTypes.EruptInterfaces;
using RosMessageTypes.Geometry;
using RosMessageTypes.Sensor;

namespace Erupt.Plugins.Grasp.Tests
{
    /// <summary>
    /// One grasp plugin, three robots (left, right, third), each with a grasp generator in its
    /// namespace on a fake bus: who is asked, what is shown, which robot a chosen grasp poses,
    /// and every way the grasps stop holding.
    /// </summary>
    public class GraspPluginTests
    {
        private FakeRosBus bus;
        private RobotRegistry robots;
        private RobotInstance left, right, third;
        private GameObject pluginGo, selectionGo, routerGo, cube;
        private GraspPlugin plugin;
        private FakeUiHost ui;
        private UndoStack undo;
        private SelectionService selection;
        private ISelectable cubeSelectable;
        private float now;
        private readonly List<InteractionRefusal> refusals = new();
        private readonly List<RobotProfile> profiles = new();
        private readonly Dictionary<string, List<GenerateGraspsRequest>> requests = new();

        [SetUp]
        public void SetUp()
        {
            bus = new FakeRosBus();
            now = 100f;
            refusals.Clear();
            requests.Clear();

            robots = FakeRobots.Three(bus, profile: Profile);
            left = robots.All[0];
            right = robots.All[1];
            third = robots.All[2];

            // A router without input sources says so; these tests only use its refusal channel.
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("no interaction sources found"));
            routerGo = new GameObject("router");
            var router = routerGo.AddComponent<InteractionRouter>();
            router.Refused += refusals.Add;
            selectionGo = new GameObject("selection");
            selection = selectionGo.AddComponent<SelectionService>();

            cube = Obstacle("cube_1", new Vector3(0.4f, 0.2f, 0.1f));
            cubeSelectable = cube.GetComponent<SelectableMarker>();

            pluginGo = new GameObject("grasp");
            plugin = pluginGo.AddComponent<GraspPlugin>();
            plugin.Clock = () => now;
            ui = new FakeUiHost();
            undo = new UndoStack();
            ((IEruptPlugin)plugin).OnRegister(new EruptContext
            {
                Ros = bus, Ui = ui, Undo = undo, Robots = robots, Selection = selection, Router = router
            });
        }

        [TearDown]
        public void TearDown()
        {
            if (plugin != null && plugin.IsRegistered) ((IEruptPlugin)plugin).OnUnregister(plugin.Context);
            Object.DestroyImmediate(pluginGo);
            Object.DestroyImmediate(selectionGo);
            Object.DestroyImmediate(routerGo);
            if (cube != null) Object.DestroyImmediate(cube);
            FakeRobots.DestroyAll(robots);
            foreach (RobotProfile profile in profiles) Object.DestroyImmediate(profile);
            profiles.Clear();
            foreach (GameObject left in Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (left != null && (left.name.StartsWith("Grasps (") || left.name == "other")) Object.DestroyImmediate(left);
        }

        // A robot whose ROS side calls its joints and links ros_<name>, with a prismatic gripper.
        private RobotProfile Profile(string id)
        {
            var profile = ScriptableObject.CreateInstance<RobotProfile>();
            profile.endEffectorLink = id + "_tool";
            profile.names = new RobotNameMap { localPrefix = id + "_", rosPrefix = "ros_" };
            profile.gripper = new GripperSpec
            {
                kind = GripperKind.Prismatic, driverJoint = id + "_finger", open = 0.04f, closed = 0f, openWidthMetres = 0.08f
            };
            profiles.Add(profile);
            return profile;
        }

        private static GameObject Obstacle(string id, Vector3 position)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = id;
            go.transform.position = position;
            go.transform.localScale = new Vector3(0.04f, 0.04f, 0.12f);
            go.AddComponent<EnvironmentObject>().Initialize(id, EnvironmentOwner.Unity, PrimitiveType.Cube, false);
            SelectableMarker.Ensure(go, SelectionKind.Obstacle, id);
            return go;
        }

        private void Status(RobotInstance robot, bool ready = true, string message = "GraspGenX at tcp://127.0.0.1:5556") =>
            bus.Inbound($"/{robot.Id}/{GraspSession.StatusTopic}", new GraspGeneratorStatusMsg(ready, "franka_panda", message));

        private void AllReady()
        {
            foreach (RobotInstance robot in robots.All) Status(robot);
        }

        private static GraspMsg Grasp(float score, bool reachable, string reason = "", double x = 0.4, params double[] joints)
        {
            var grasp = new GraspMsg
            {
                score = score, reachable = reachable, reason = reason,
                pose = new PoseMsg(new PointMsg(x, 0.1, 0.3), new QuaternionMsg(0, 0, 0, 1)),
                link_pose = new PoseMsg(new PointMsg(x, 0.1, 0.4), new QuaternionMsg(0, 0, 0, 1))
            };
            if (reachable)
                grasp.ik_solution = new JointStateMsg
                {
                    name = new[] { "ros_joint1", "ros_joint2" },
                    position = joints.Length == 2 ? joints : new[] { 0.5, -0.25 }
                };
            return grasp;
        }

        // Three grasps as the ROS side sends them: the reachable ones first, best first.
        private static GenerateGraspsResponse Answer(params GraspMsg[] grasps) => new()
        {
            success = true, frame_id = "world", gripper = "franka_panda", gripper_width = 0.08f, gripper_depth = 0.1034f,
            grasps = grasps.Length > 0 ? grasps : new[]
            {
                Grasp(0.9f, true, x: 0.40, joints: new[] { 0.5, -0.25 }),
                Grasp(0.6f, true, x: 0.42, joints: new[] { 0.7, 0.1 }),
                Grasp(0.95f, false, "The gripper would hit 'table'", x: 0.44)
            }
        };

        private void Serve(RobotInstance robot, GenerateGraspsResponse answer)
        {
            requests[robot.Id] = new List<GenerateGraspsRequest>();
            bus.SetServiceHandler($"/{robot.Id}/{GraspSession.Service}", request =>
            {
                requests[robot.Id].Add((GenerateGraspsRequest)request);
                return answer;
            });
        }

        // The usual start of a test: the right robot is active, every generator is ready, the cube is selected.
        private void Ready(GenerateGraspsResponse answer = null)
        {
            AllReady();
            foreach (RobotInstance robot in robots.All) Serve(robot, answer ?? Answer());
            robots.SetActive(right);
            selection.Select(cubeSelectable);
        }

        private FakeRobotModel Model(RobotInstance robot) => (FakeRobotModel)robot.Model;

        // A line renderer keeps its colours in eight bits a channel.
        private static bool SameColor(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) < 0.01f && Mathf.Abs(a.g - b.g) < 0.01f && Mathf.Abs(a.b - b.b) < 0.01f && Mathf.Abs(a.a - b.a) < 0.01f;

        private bool Shown(string verb) => ui.Verbs.IsShownFor(SelectionKind.Obstacle, verb, cubeSelectable);

        // ------------------------------------------------------------------ wire names

        [Test]
        public void EveryRobot_HasItsServiceAndStatus_InItsNamespace()
        {
            foreach (string id in FakeRobots.ThreeIds)
            {
                CollectionAssert.Contains(bus.RegisteredServices, $"/{id}/generate_grasps");
                CollectionAssert.Contains(bus.Subscriptions, $"/{id}/grasp_generator_status");
            }
            Assert.AreEqual(3, plugin.Sessions.Count);
        }

        [Test]
        public void ASingleRobot_InTheRootNamespace_UsesTheAbsoluteNames()
        {
            var oneBus = new FakeRosBus();
            RobotRegistry one = FakeRobots.Single(oneBus, new FakeRobotModel("j1").WithGripper("finger"));
            var go = new GameObject("grasp alone");
            var alone = go.AddComponent<GraspPlugin>();
            try
            {
                ((IEruptPlugin)alone).OnRegister(new EruptContext { Ros = oneBus, Robots = one, Ui = new FakeUiHost(), Undo = new UndoStack() });
                CollectionAssert.Contains(oneBus.RegisteredServices, "/generate_grasps");
                CollectionAssert.Contains(oneBus.Subscriptions, "/grasp_generator_status");
            }
            finally
            {
                ((IEruptPlugin)alone).OnUnregister(alone.Context);
                Object.DestroyImmediate(go);
                FakeRobots.DestroyAll(one);
            }
        }

        // ------------------------------------------------------------------ the verb

        [Test]
        public void TheVerb_IsOffered_WhileTheActiveRobotsGeneratorIsHeard()
        {
            robots.SetActive(right);
            Assert.IsFalse(Shown(GraspPlugin.GraspsVerb), "Nothing was heard yet: no button that cannot work.");

            Status(left);
            Assert.IsFalse(Shown(GraspPlugin.GraspsVerb), "The left robot's generator says nothing about the right robot.");
            Status(right);
            Assert.IsTrue(Shown(GraspPlugin.GraspsVerb));
            robots.SetActive(third);
            Assert.IsFalse(Shown(GraspPlugin.GraspsVerb));
            robots.SetActive(right);

            // A generator that stops publishing is gone.
            now += plugin.StatusTimeoutSeconds + 1f;
            plugin.Tick();
            Assert.IsFalse(Shown(GraspPlugin.GraspsVerb));
            Assert.IsFalse(Shown(GraspPlugin.ReachVerb));
            Assert.IsFalse(Shown(GraspPlugin.IndexVerb));
        }

        [Test]
        public void ARobotWithoutAGripper_IsNotOfferedGrasps_AndSaysWhy()
        {
            RobotInstance bare = FakeRobots.Add(robots, "bare", "bare", new FakeRobotModel("b1"));
            Status(bare);
            robots.SetActive(bare);
            Assert.IsFalse(Shown(GraspPlugin.GraspsVerb));

            plugin.GenerateFor(cubeSelectable);
            StringAssert.Contains("has no gripper", refusals.Last().Reason);
            Assert.IsNull(plugin.Current);
        }

        [Test]
        public void Grasps_AskTheActiveRobot_ForTheObject_TheCount_AndItsEndEffectorLink()
        {
            Ready();
            plugin.NumberOfGrasps = 12;
            plugin.MinimumScore = 0.5f;

            ui.Bound[GraspPlugin.GraspsVerb](cubeSelectable);

            Assert.AreEqual(1, requests["right"].Count);
            Assert.AreEqual(0, requests["left"].Count);
            Assert.AreEqual(0, requests["third"].Count);
            GenerateGraspsRequest request = requests["right"][0];
            Assert.AreEqual("cube_1", request.object_id);
            Assert.AreEqual(12u, request.num_grasps);
            Assert.AreEqual(0.5f, request.min_score, 1e-6f);
            Assert.AreEqual("ros_tool", request.link_name, "The link is named as the ROS side names it.");
        }

        // ------------------------------------------------------------------ what is shown

        [Test]
        public void TheAnswer_IsShownAsAnOutlinePerGrasp_WithTheFirstChosen()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);

            Assert.IsNotNull(plugin.Current);
            Assert.AreSame(right, plugin.Current.Robot);
            Assert.AreSame(cube, plugin.Current.Object);
            Assert.AreEqual(3, plugin.Current.Count);
            Assert.AreEqual(2, plugin.Current.ReachableCount);
            Assert.AreEqual(0, plugin.Current.ChosenIndex);
            Assert.AreEqual(3, plugin.Widget.Outlines.Count);
            CollectionAssert.Contains(ui.Widgets, plugin.Widget);
            Assert.IsTrue(Shown(GraspPlugin.ReachVerb));
            Assert.IsTrue(Shown(GraspPlugin.IndexVerb));
            Assert.AreEqual(0, refusals.Count);
            StringAssert.Contains("3 grasps", plugin.ResultSummary);
            StringAssert.Contains("2 reachable", plugin.ResultSummary);

            // The chosen outline stands out; an unreachable one is grey.
            Assert.IsTrue(SameColor(GraspSetWidget.ChosenColor, plugin.Widget.Outlines[0].startColor));
            Assert.IsTrue(SameColor(GraspSetWidget.UnreachableColor, plugin.Widget.Outlines[2].startColor));
            Assert.Greater(plugin.Widget.Outlines[0].widthMultiplier, plugin.Widget.Outlines[1].widthMultiplier);
        }

        [Test]
        public void AnOutlinesColour_IsItsScore_NotItsRankInTheSet()
        {
            var good = new GraspCandidate { Reachable = true, Score = 1f };
            var poor = new GraspCandidate { Reachable = true, Score = 0f };
            var middling = new GraspCandidate { Reachable = true, Score = 0.5f };
            Assert.IsTrue(SameColor(GraspSetWidget.BestColor, GraspSetWidget.ColorFor(good)));
            Assert.IsTrue(SameColor(GraspSetWidget.WorstColor, GraspSetWidget.ColorFor(poor)));
            Assert.IsTrue(SameColor(Color.Lerp(GraspSetWidget.WorstColor, GraspSetWidget.BestColor, 0.5f), GraspSetWidget.ColorFor(middling)));
            Assert.IsTrue(SameColor(GraspSetWidget.UnreachableColor, GraspSetWidget.ColorFor(new GraspCandidate { Reachable = false, Score = 1f })));

            // Grasps that are all good are all bright, whichever is the best.
            Ready(Answer(Grasp(0.97f, true), Grasp(0.95f, true), Grasp(0.93f, true)));
            plugin.GenerateFor(cubeSelectable);
            Assert.IsTrue(SameColor(GraspSetWidget.ColorFor(new GraspCandidate { Reachable = true, Score = 0.93f }),
                                    plugin.Widget.Outlines[2].startColor));
            Assert.Less(Vector4.Distance(GraspSetWidget.BestColor, plugin.Widget.Outlines[2].startColor), 0.08f);
        }

        [Test]
        public void TheGripperCopy_GivesWayToTheRobotsOwnGripper_WhenTheRobotIsAtTheGrasp()
        {
            // The robot's end-effector link, which the fake model does not have by itself.
            var tool = new GameObject("right_tool").transform;
            tool.SetParent(right.transform, false);
            Model(right).Links["right_tool"] = tool;
            Ready();
            plugin.GenerateFor(cubeSelectable);
            plugin.Tick();
            Assert.IsFalse(plugin.Widget.RobotIsThere);

            GraspCandidate chosen = plugin.Current.Chosen;
            tool.SetPositionAndRotation(chosen.Link.position, chosen.Link.rotation);
            plugin.Tick();
            Assert.IsTrue(plugin.Widget.RobotIsThere);

            plugin.Choose(1);
            plugin.Tick();
            Assert.IsFalse(plugin.Widget.RobotIsThere, "Another grasp is somewhere else.");
        }

        [Test]
        public void Poses_AreTakenFromTheRobotsPlanningFrame()
        {
            var frame = new GameObject("planning frame").transform;
            frame.SetParent(right.transform, false);
            frame.SetPositionAndRotation(new Vector3(2f, 0f, -1f), Quaternion.Euler(0f, 90f, 0f));
            right.SetPlanningFrame(frame);
            Ready(Answer(Grasp(0.9f, true, x: 0.4)));

            plugin.GenerateFor(cubeSelectable);
            GraspCandidate grasp = plugin.Current.Grasps[0];

            // ROS (0.4, 0.1, 0.3) is Unity (0.4, 0.3, 0.1) in the frame, which is turned a quarter about up.
            Vector3 expected = frame.TransformPoint(new Vector3(0.4f, 0.3f, 0.1f));
            Assert.Less(Vector3.Distance(expected, grasp.Grasp.position), 1e-5f);
            // An unrotated grasp approaches along ROS +Z (up) and closes along ROS +X (the frame's right).
            Assert.Less(Vector3.Angle(Vector3.up, GraspPoses.Approach(grasp.Grasp)), 0.01f);
            Assert.Less(Vector3.Angle(frame.right, GraspPoses.Closing(grasp.Grasp)), 0.01f);
            Assert.Less(Vector3.Distance(grasp.Grasp.position + 0.1f * Vector3.up, GraspPoses.Fingertips(grasp.Grasp, 0.1f)), 1e-6f);
            // The link's transform is laid out as the URDF importer lays links out.
            Assert.Less(Quaternion.Angle(Erupt.Ros.RosUnityConversion.LinkToWorldConvention(grasp.Link.rotation), frame.rotation), 0.01f);
            Assert.Less(Vector3.Distance(frame.TransformPoint(new Vector3(0.4f, 0.4f, 0.1f)), grasp.Link.position), 1e-5f);
            // The outline stands at the grasp.
            Assert.Less(Vector3.Distance(grasp.Grasp.position, plugin.Widget.Outlines[0].transform.position), 1e-5f);
        }

        [Test]
        public void UnreachableGrasps_AreLeftOut_WhenTheyAreNotToBeShown()
        {
            Ready();
            plugin.ShowUnreachable = false;
            plugin.GenerateFor(cubeSelectable);
            Assert.AreEqual(2, plugin.Current.Count);
            Assert.IsTrue(plugin.Current.Grasps.All(grasp => grasp.Reachable));
        }

        [Test]
        public void WhenNothingIsReachable_AndUnreachableAreHidden_TheReasonIsGiven()
        {
            Ready(Answer(Grasp(0.9f, false, "Out of the arm's reach"), Grasp(0.8f, false, "Out of the arm's reach")));
            plugin.ShowUnreachable = false;
            plugin.GenerateFor(cubeSelectable);

            Assert.IsNull(plugin.Current);
            Assert.AreEqual(RefusalCode.OutOfReach, refusals.Last().Code);
            StringAssert.Contains("None of the 2 grasps", refusals.Last().Reason);
            StringAssert.Contains("out of the arm's reach", refusals.Last().Reason);
            Assert.AreSame(cube.transform, refusals.Last().Subject);
        }

        // ------------------------------------------------------------------ choosing

        [Test]
        public void TheSlider_StepsThroughTheGrasps_AndSaysWhichOneItIs()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);
            VerbSlider slider = ui.Verbs.For(SelectionKind.Obstacle).First(v => v.Id == GraspPlugin.IndexVerb).Slider;

            Assert.AreEqual(0f, slider.Get());
            Assert.AreEqual("1 of 3 · 0.90", slider.Format(0f));
            slider.Set(0.5f);
            Assert.AreEqual(1, plugin.Current.ChosenIndex);
            Assert.AreEqual(0.5f, slider.Get(), 1e-6f);
            slider.Set(1f);
            Assert.AreEqual(2, plugin.Current.ChosenIndex);
            Assert.AreEqual("3 of 3 · 0.95 · out of reach", slider.Format(1f));
            Assert.IsTrue(SameColor(GraspSetWidget.ChosenColor, plugin.Widget.Outlines[2].startColor));
            Assert.IsFalse(SameColor(GraspSetWidget.ChosenColor, plugin.Widget.Outlines[0].startColor));
        }

        [Test]
        public void PointingAtAnOutline_ChoosesIt_AndLeavesTheObjectSelected()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);
            Collider catcher = plugin.Widget.CatcherOf(1);
            Assert.IsNotNull(catcher);
            Assert.IsTrue(catcher.isTrigger, "A solid collider would push what it touches.");
            // A press on the catcher resolves to the object itself: the selection does not change.
            Assert.AreSame(cubeSelectable, SelectionService.Resolve(catcher.gameObject));
            Assert.Less(Mathf.Abs(catcher.transform.lossyScale.x - 1f), 1e-4f, "The object's scale is undone for the catchers.");

            Assert.IsTrue(plugin.ChooseAt(catcher));
            Assert.AreEqual(1, plugin.Current.ChosenIndex);
            Assert.IsFalse(plugin.ChooseAt(cube.GetComponent<Collider>()), "The object's own collider is not a grasp.");
            Assert.AreEqual(1, plugin.Current.ChosenIndex);
        }

        // ------------------------------------------------------------------ reaching

        [Test]
        public void ReachGrasp_PosesTheRobotTheGraspsAreFor_WithItsGripperOpen_AndUndoPutsItBack()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);
            plugin.Choose(1);
            float[] before = Model(right).GetJointStatePositions();

            ui.Bound[GraspPlugin.ReachVerb](cubeSelectable);

            // The joints arrive in the ROS side's names and are written in the robot's own.
            CollectionAssert.AreEqual(new[] { 0.7f, 0.1f, 0.04f }, Model(right).GetJointStatePositions());
            CollectionAssert.AreEqual(new[] { "right_joint1", "right_joint2", "right_finger" }, Model(right).Applied.Last().names);
            Assert.AreEqual(1, Model(right).ControlTakenCount, "Whatever was feeding the robot lets go.");
            Assert.AreEqual(0, Model(left).Applied.Count);
            Assert.AreEqual(0, Model(third).Applied.Count);
            Assert.AreEqual(0, refusals.Count);
            Assert.AreEqual("Reach grasp of cube_1", undo.NextUndoLabel);
            Assert.IsNotNull(plugin.Current, "The grasps stay, so that another can be tried.");

            undo.Undo();
            CollectionAssert.AreEqual(before, Model(right).GetJointStatePositions());
        }

        [Test]
        public void ReachGrasp_OfAGraspOutOfReach_IsRefusedWithTheRosSidesReason()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);
            plugin.Choose(2);

            plugin.ReachChosen(cubeSelectable);

            Assert.AreEqual(0, Model(right).Applied.Count);
            Assert.AreEqual(RefusalCode.OutOfReach, refusals.Last().Code);
            Assert.AreEqual("The gripper would hit 'table'.", refusals.Last().Reason);
            Assert.IsFalse(undo.CanUndo);
        }

        [Test]
        public void ReachGrasp_SaysWhenTheRobotsOwnLimitsHoldItBack()
        {
            Model(right).WithLimits(new JointLimit("right_joint1", JointKind.Revolute, -0.6f, 0.6f));
            Ready();
            plugin.GenerateFor(cubeSelectable);
            plugin.Choose(1);   // asks for 0.7 on joint1

            plugin.ReachChosen(cubeSelectable);

            Assert.AreEqual(0.6f, Model(right).GetJointStatePositions()[0], 1e-6f);
            Assert.AreEqual(RefusalCode.JointLimit, refusals.Last().Code);
            StringAssert.Contains("right_joint1", refusals.Last().Reason);
        }

        [Test]
        public void ReachGrasp_WithoutGrasps_IsRefused()
        {
            Ready();
            plugin.ReachChosen(cubeSelectable);
            StringAssert.Contains("Ask for grasps", refusals.Last().Reason);
            Assert.AreEqual(0, Model(right).Applied.Count);
        }

        // ------------------------------------------------------------------ what can go wrong

        [Test]
        public void WithoutAGenerator_AskingIsRefused_WithWhatToDo()
        {
            robots.SetActive(right);
            plugin.GenerateFor(cubeSelectable);
            StringAssert.Contains("No grasp generator is running", refusals.Last().Reason);
            StringAssert.Contains("grasp:=true", refusals.Last().Reason);
            StringAssert.Contains("'right'", refusals.Last().Reason, "With several robots the refusal names the one.");
        }

        [Test]
        public void AGeneratorThatIsNotReady_RefusesWithItsOwnMessage()
        {
            Ready();
            Status(right, ready: false, message: "The grasp server at tcp://10.0.0.5:5556 does not answer");
            plugin.GenerateFor(cubeSelectable);
            Assert.AreEqual("The grasp server at tcp://10.0.0.5:5556 does not answer.", refusals.Last().Reason);
            Assert.AreEqual(0, requests["right"].Count);
            Assert.IsTrue(Shown(GraspPlugin.GraspsVerb), "The button stays, and says why it cannot work.");
        }

        [Test]
        public void AFailureOnTheRosSide_IsRefusedWithItsMessage()
        {
            Ready(new GenerateGraspsResponse { success = false, message = "MoveIt's planning scene has no object 'cube_1'" });
            plugin.GenerateFor(cubeSelectable);
            Assert.IsNull(plugin.Current);
            Assert.AreEqual("MoveIt's planning scene has no object 'cube_1'.", refusals.Last().Reason);
            Assert.AreEqual(RefusalCode.PlanFailed, refusals.Last().Code);
        }

        [Test]
        public void NoGraspsFound_IsSaid()
        {
            Ready(new GenerateGraspsResponse { success = true, grasps = new GraspMsg[0] });
            plugin.GenerateFor(cubeSelectable);
            Assert.IsNull(plugin.Current);
            StringAssert.Contains("No grasps were found for 'cube_1'", refusals.Last().Reason);
        }

        [Test]
        public void AnAnswerThatDoesNotCome_IsGivenUpOn()
        {
            AllReady();
            robots.SetActive(right);
            selection.Select(cubeSelectable);   // nothing serves /right/generate_grasps

            plugin.GenerateFor(cubeSelectable);
            Assert.IsTrue(plugin.IsGenerating);
            Assert.AreEqual(0, refusals.Count);

            now += plugin.RequestTimeoutSeconds - 1f;
            Status(right);
            plugin.Tick();
            Assert.IsTrue(plugin.IsGenerating);

            now += 2f;
            plugin.Tick();
            Assert.IsFalse(plugin.IsGenerating);
            StringAssert.Contains("did not answer", refusals.Last().Reason);
        }

        [Test]
        public void AnObjectThePlanningSceneDoesNotKnow_IsRefused()
        {
            Ready();
            var other = new GameObject("other");
            ISelectable unknown = SelectableMarker.Ensure(other, SelectionKind.Obstacle, "counter");
            selection.Select(unknown);
            plugin.GenerateFor(unknown);
            StringAssert.Contains("'counter' is not an object of the planning scene", refusals.Last().Reason);
            Assert.AreEqual(0, requests["right"].Count);
        }

        // ------------------------------------------------------------------ when the grasps stop holding

        [Test]
        public void Grasps_GoAway_WhenTheObjectIsDeselected()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);
            GraspSetWidget widget = plugin.Widget;

            selection.ClearSelection();

            Assert.IsNull(plugin.Current);
            Assert.IsNull(plugin.Widget);
            CollectionAssert.DoesNotContain(ui.Widgets, widget);
            Assert.IsNull(cube.transform.Find("Grasp catchers") is Transform t && t.gameObject.activeSelf ? t : null,
                          "Nothing of the grasps is left on the object.");
        }

        [Test]
        public void Grasps_Stay_WhileTheRobotIsWorkedWith_AndGoWhenAnotherObjectIsSelected()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);
            plugin.Choose(1);

            // Set Goal and Plan are on the end effector: selecting it keeps the grasps, and the
            // object's menu has them again when the user comes back for another.
            selection.Select(FakeRobots.EndEffectorOf(right));
            Assert.IsNotNull(plugin.Current);
            Assert.AreEqual(1, plugin.Current.ChosenIndex);
            selection.Select(cubeSelectable);
            Assert.IsNotNull(plugin.Current);
            Assert.IsTrue(Shown(GraspPlugin.ReachVerb));

            GameObject otherGo = Obstacle("other", new Vector3(1f, 0f, 0f));
            selection.Select(otherGo.GetComponent<SelectableMarker>());
            Assert.IsNull(plugin.Current, "Another object is another matter.");
        }

        [Test]
        public void Grasps_GoAway_WhenTheObjectMoves()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);
            plugin.Tick();
            Assert.IsNotNull(plugin.Current, "An object that stays keeps its grasps.");

            cube.transform.position += new Vector3(0.05f, 0f, 0f);
            plugin.Tick();
            Assert.IsNull(plugin.Current);
            Assert.IsFalse(Shown(GraspPlugin.ReachVerb));
        }

        [Test]
        public void Grasps_GoAway_WhenTheObjectIsResizedOrRemoved()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);
            cube.transform.localScale *= 1.5f;
            plugin.Tick();
            Assert.IsNull(plugin.Current);

            plugin.GenerateFor(cubeSelectable);
            Assert.IsNotNull(plugin.Current);
            Object.DestroyImmediate(cube);
            plugin.Tick();
            Assert.IsNull(plugin.Current);
        }

        [Test]
        public void Grasps_GoAway_WhenTheirRobotsBaseMoves_AndNotWhenAnothersDoes()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);

            Assert.IsTrue(left.PlaceBase(new Pose(new Vector3(1f, 0f, 0f), Quaternion.identity)));
            Assert.IsNotNull(plugin.Current);
            Assert.IsTrue(right.PlaceBase(new Pose(new Vector3(0f, 0f, 1f), Quaternion.identity)));
            Assert.IsNull(plugin.Current);
        }

        [Test]
        public void Grasps_GoAway_WhenTheirRobotLeaves()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);
            Object.DestroyImmediate(right.gameObject);
            Assert.IsNull(plugin.Current);
            Assert.AreEqual(2, plugin.Sessions.Count);
        }

        [Test]
        public void AskingAgain_ReplacesTheGrasps()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);
            GraspSetWidget first = plugin.Widget;
            plugin.Choose(1);

            plugin.GenerateFor(cubeSelectable);

            Assert.AreNotSame(first, plugin.Widget);
            Assert.AreEqual(0, plugin.Current.ChosenIndex);
            Assert.AreEqual(1, ui.Widgets.Count);
            Assert.AreEqual(2, requests["right"].Count);
        }

        [Test]
        public void AnAnswerForAnObjectThatIsNoLongerSelected_IsDropped()
        {
            AllReady();
            robots.SetActive(right);
            selection.Select(cubeSelectable);
            // The answer arrives after the user has selected something else.
            bus.SetServiceHandler($"/right/{GraspSession.Service}", _ =>
            {
                selection.ClearSelection();
                return Answer();
            });

            plugin.GenerateFor(cubeSelectable);

            Assert.IsNull(plugin.Current);
            Assert.AreEqual(0, refusals.Count);
            Assert.AreEqual(0, ui.Widgets.Count);
        }

        // ------------------------------------------------------------------ registration and the tab

        [Test]
        public void Unregistering_TakesEverythingAway()
        {
            Ready();
            plugin.GenerateFor(cubeSelectable);
            CollectionAssert.Contains(ui.Tabs, GraspPlugin.TabId);

            ((IEruptPlugin)plugin).OnUnregister(plugin.Context);

            Assert.IsNull(plugin.Current);
            Assert.AreEqual(0, ui.Widgets.Count);
            CollectionAssert.DoesNotContain(ui.Tabs, GraspPlugin.TabId);
            // What still comes in is nobody's any more.
            Status(right);
            selection.ClearSelection();
        }

        [Test]
        public void TheTab_NamesTheActiveRobot_AndSaysWhatItsGeneratorSays()
        {
            Assert.AreEqual("Grasps · left", ui.TabsById[GraspPlugin.TabId].Label);
            robots.SetActive(third);
            Assert.AreEqual("Grasps · third", ui.TabsById[GraspPlugin.TabId].Label);
            StringAssert.Contains("No grasp generator is running for Robot 'third'", plugin.GeneratorSummary);
            Status(third, message: "Stand-in grasp server: synthetic grasps, not GraspGenX");
            StringAssert.Contains("franka_panda", plugin.GeneratorSummary);
            StringAssert.Contains("Stand-in", plugin.GeneratorSummary);
        }

        [Test]
        public void TheTab_HasThreeControls_AndTheySetWhatIsAskedFor()
        {
            Canvas canvas = UiBuilder.CreateWorldCanvas("tab", null, new Vector2(460f, 600f));
            try
            {
                var tab = new GraspsTab(plugin, canvas.GetComponent<RectTransform>());
                Assert.AreEqual(3, tab.InteractiveElementCount);
                Assert.LessOrEqual(tab.InteractiveElementCount, 7);

                tab.NumberSlider.value = 40f;
                Assert.AreEqual(40, plugin.NumberOfGrasps);
                tab.ScoreSlider.value = 0.5f;
                Assert.AreEqual(0.5f, plugin.MinimumScore, 1e-4f);
                tab.UnreachableToggle.onClick.Invoke();
                Assert.IsFalse(plugin.ShowUnreachable);

                robots.SetActive(right);
                Status(right);
                StringAssert.Contains("franka_panda", tab.Status);
                tab.Dispose();
            }
            finally
            {
                Object.DestroyImmediate(canvas.gameObject);
            }
        }
    }
}
