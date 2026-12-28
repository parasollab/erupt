using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.Tests;
using Erupt.Ros;
using Erupt.Ros.Tests;
using Erupt.Ui;
using Unity.Robotics.ROSTCPConnector;
using RosMessageTypes.Geometry;
using RosMessageTypes.Moveit;
using RosMessageTypes.MoveitTaskConstructorMsgs;
using RosMessageTypes.EruptInterfaces;
using RosMessageTypes.Trajectory;
using Erupt.Robot.Tests;
using GetSolutionRequest = RosMessageTypes.EruptInterfaces.GetSolutionRequest;
using GetSolutionResponse = RosMessageTypes.EruptInterfaces.GetSolutionResponse;

namespace Erupt.Plugins.Mtc.Tests
{
    /// <summary>
    /// The tier 3 MTC tab: solution browser, the stage list (what is on it with a solution,
    /// without one and while the robot executes), element budget, the record button, the
    /// preview button and its scope, and the stage attempts previewed from their start scene.
    /// </summary>
    public class SolutionsTabTests
    {
        const string k_Task = "introspection_host_42_0xbeef:1";
        const string k_TopicTask = "introspection_host_42_0xbeef";

        private FakeRosBus bus;
        private GameObject pluginGo, canvasGo;
        private MtcPlugin plugin;
        private PickPlaceClient client;
        private MtcSolutionPlayer player;
        private FakeRobotModel robot;
        private FakeUiHost ui;
        private SolutionsTab tab;
        private Erupt.Robot.RobotRegistry robots;
        private FakeRosBus.FakeActionClient<PickPlaceGoal, PickPlaceResult, PickPlaceFeedback> plan;
        private FakeRosBus.FakeActionClient<ExecuteSolutionGoal, ExecuteSolutionResult, ExecuteSolutionFeedback> execute;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            bus = new FakeRosBus();
            RosBus.Override(bus);
            bus.SetServiceHandler("/get_solution", request =>
                new GetSolutionResponse(true, "", Solution(((GetSolutionRequest)request).solution_id)));

            pluginGo = new GameObject("mtc");
            client = pluginGo.AddComponent<PickPlaceClient>();
            pluginGo.AddComponent<PickPlaceTaskRecorder>();
            player = pluginGo.AddComponent<MtcSolutionPlayer>();   // before the plugin, which finds its siblings in Awake
            plugin = pluginGo.AddComponent<MtcPlugin>();
            robot = new FakeRobotModel("fr3_joint1");
            ui = new FakeUiHost();
            yield return null;                                   // Start of every component; the client connects when the plugin registers
            robots = FakeRobots.Single(bus, robot);
            ((IEruptPlugin)plugin).OnRegister(new EruptContext { Ros = bus, Ui = ui, Undo = new UndoStack(), Robots = robots });
            plan = bus.ActionClient<PickPlaceGoal, PickPlaceResult, PickPlaceFeedback>("/pick_place");
            execute = bus.ActionClient<ExecuteSolutionGoal, ExecuteSolutionResult, ExecuteSolutionFeedback>("/execute_solution");

            var canvas = UiBuilder.CreateWorldCanvas("Tier3", null, new Vector2(800f, 900f));
            canvasGo = canvas.gameObject;
            tab = new SolutionsTab(plugin, UiBuilder.CreatePanel("Content", canvas.transform, Color.clear));
        }

        [TearDown]
        public void TearDown()
        {
            tab.Dispose();
            RosBus.Reset();
            Object.DestroyImmediate(canvasGo);
            Object.DestroyImmediate(pluginGo);
            FakeRobots.DestroyAll(robots);
        }

        [UnityTest]
        public IEnumerator ManySolutions_ShowAtMostThreeInServerOrder_WithinSevenElements()
        {
            yield return Plan(8, 7, 6, 5, 4, 3, 2, 1);

            Assert.AreEqual(8, client.SolutionIds.Count);
            Assert.AreEqual(SolutionsTab.MaxSolutionButtons, tab.SolutionButtons.Count);
            Assert.LessOrEqual(tab.InteractiveElementCount, 7, "record + 3 solutions + preview + scope + attempt; nothing to cancel");
            Assert.IsFalse(Button("Cancel").interactable);
            Assert.That(ButtonText(tab.SolutionButtons[0]), Does.Contain("solution 8"), "statistics lists solved[] by ascending cost");
        }

        // A tick, a cross and a play triangle used to mark the stages and the steps. None of
        // them is in TextMeshPro's default font, and each was drawn as an empty box.
        private void AssertEveryCharacterCanBeDrawn()
        {
            foreach (var label in tab.Root.GetComponentsInChildren<TMPro.TextMeshProUGUI>(true))
            {
                Assert.IsNotNull(label.font, label.name);
                string shown = System.Text.RegularExpressions.Regex.Replace(label.text ?? "", "<[^>]+>", "");
                foreach (char character in shown)
                {
                    if (char.IsControl(character) || char.IsWhiteSpace(character)) continue;
                    Assert.IsTrue(label.font.HasCharacter(character, true),
                        $"'{character}' (U+{(int)character:X4}) in '{label.name}' is not in the font and would be drawn as an empty box.");
                }
            }
        }

        [Test]
        public void BeforeATask_TheTabSaysHowToGetOne_InThePlaceOfTheList()
        {
            Assert.IsTrue(tab.HintShown);
            Assert.IsEmpty(tab.StageLines);
            Assert.AreEqual("", tab.SummaryText);
            AssertEveryCharacterCanBeDrawn();
        }

        [UnityTest]
        public IEnumerator WithASolution_TheListIsItsStages_AndCountsNothing()
        {
            yield return Plan(7, 4);
            var stats = PickPlaceClientTests.Statistics(k_TopicTask, 7, 4);
            stats.stages[2].failed = new uint[] { 300 };
            stats.stages[2].num_failed = 1;
            bus.Inbound("/pick_place/statistics", stats);
            yield return null;

            CollectionAssert.AreEqual(new[] { "move to pick", "grasp" }, tab.StageLines.Select(l => l.Name).ToArray(),
                "The task's name is the tab's title; the list is the task's stages, in order.");
            Assert.That(tab.StageLines.Select(l => l.Note), Is.All.Empty,
                "A solution is there: what each stage solved and how often it failed is not what is looked for.");
            Assert.That(tab.StageLines.Select(l => l.State), Is.All.EqualTo(SolutionsTab.StageState.Idle));
            Assert.That(tab.SummaryText, Does.Contain("Solution 7").And.Contain("2 steps").And.Contain("cost 1.00"));
            Assert.IsFalse(tab.HintShown);

            // Nothing on the tab is a character the font does not have, whatever the scope
            // and the attempt buttons are made to say.
            foreach (char mark in "✓✗▶")
                Assert.That(tab.SummaryText + string.Concat(tab.StageLines.Select(l => l.Name + l.Note)), Does.Not.Contain(mark.ToString()));
            for (int press = 0; press < 6; press++)
            {
                tab.ScopeButton.onClick.Invoke();
                for (int next = 0; next < 3 && tab.AttemptButton.interactable; next++)
                {
                    tab.AttemptButton.onClick.Invoke();
                    AssertEveryCharacterCanBeDrawn();
                }
            }
            AssertEveryCharacterCanBeDrawn();
        }

        [UnityTest]
        public IEnumerator WithoutASolution_EveryStageSaysWhatItSolvedAndWhatFailed()
        {
            Task goal = client.PlanAsync("object", new PoseStampedMsg());
            var accepted = plan.Accept();
            yield return null;
            plan.Feedback(new PickPlaceFeedback(k_Task, "planning", 0, float.PositiveInfinity));
            bus.Inbound("/pick_place/description", PickPlaceClientTests.Description(k_TopicTask));
            var stats = PickPlaceClientTests.Statistics(k_TopicTask);       // the task itself: nothing solved
            stats.stages[2].solved = new uint[0];
            stats.stages[2].num_failed = 3;
            bus.Inbound("/pick_place/statistics", stats);
            yield return null;

            Assert.AreEqual("No solution yet", tab.SummaryText);
            Assert.IsFalse(tab.HintShown);
            var moveToPick = tab.StageLines.Single(l => l.Name == "move to pick");
            Assert.AreEqual("4 solved", moveToPick.Note, "The counts say what they count.");
            Assert.AreEqual(SolutionsTab.StageState.Idle, moveToPick.State);
            var grasp = tab.StageLines.Single(l => l.Name == "grasp");
            Assert.AreEqual("3 failed", grasp.Note, "The stage that failed says how often.");
            Assert.AreEqual(SolutionsTab.StageState.Blocked, grasp.State, "Nothing solved and something failed: this is where planning stopped.");
            AssertEveryCharacterCanBeDrawn();

            accepted.Complete(RosActionGoalStatus.Aborted, new PickPlaceResult(false, "planning failed", k_Task, 0,
                new MoveItErrorCodesMsg(MoveItErrorCodesMsg.PLANNING_FAILED, "", "")));
            while (!goal.IsCompleted) yield return null;
            yield return null;

            Assert.AreEqual("No solution found", tab.SummaryText);
            Assert.AreEqual("3 failed", tab.StageLines.Single(l => l.Name == "grasp").Note, "The counts stay, to be read.");
            AssertEveryCharacterCanBeDrawn();
        }

        // A task as the server builds it: a container ("pick object") among the task's stages.
        private static TaskDescriptionMsg NestedDescription() => new TaskDescriptionMsg
        {
            task_id = k_TopicTask,
            stages = new[]
            {
                new StageDescriptionMsg { id = 1, parent_id = 0, name = "pick and place" },
                new StageDescriptionMsg { id = 2, parent_id = 1, name = "move to pick" },
                new StageDescriptionMsg { id = 3, parent_id = 1, name = "pick object" },
                new StageDescriptionMsg { id = 4, parent_id = 3, name = "approach object" },
                new StageDescriptionMsg { id = 5, parent_id = 3, name = "grasp pose IK" },
                new StageDescriptionMsg { id = 6, parent_id = 5, name = "generate grasp pose" },   // owns no step
                new StageDescriptionMsg { id = 7, parent_id = 1, name = "move home" },
            }
        };

        private static SolutionMsg NestedSolution(uint id) => new SolutionMsg
        {
            sub_solution = new[] { new SubSolutionMsg { info = new SolutionInfoMsg { id = id, cost = 1f, stage_id = 1 } } },
            sub_trajectory = new uint[] { 2, 4, 5, 7 }.Select((stage, i) => new SubTrajectoryMsg
            {
                info = new SolutionInfoMsg { id = id + 10 * stage, cost = 0.25f, stage_id = stage },
                trajectory = Motion(i, i + 0.5),
            }).ToArray()
        };

        private string[] Lines() => tab.StageLines.Select(l => new string(' ', 2 * l.Depth) + l.Name).ToArray();
        private SolutionsTab.StageState StateOf(string name) => tab.StageLines.Single(l => l.Name == name).State;

        [UnityTest]
        public IEnumerator AContainerStage_IsOneLine_AndOpensForThePreviewScopedToIt()
        {
            bus.SetServiceHandler("/get_solution", request =>
                new GetSolutionResponse(true, "", NestedSolution(((GetSolutionRequest)request).solution_id)));
            yield return Plan(NestedDescription(), 7, 4);

            CollectionAssert.AreEqual(new[] { "move to pick", "pick object", "move home" }, Lines());
            Assert.AreEqual("2 steps", tab.StageLines[1].Note, "A closed container says how much it stands for.");
            Assert.That(tab.SummaryText, Does.Contain("4 steps"));

            tab.ScopeButton.onClick.Invoke();
            Assert.AreEqual(2u, plugin.PreviewStageId, "The task's own container is the whole solution again, and is skipped.");
            Assert.AreEqual(SolutionsTab.StageState.InScope, StateOf("move to pick"));
            Assert.AreEqual(SolutionsTab.StageState.Idle, StateOf("pick object"));

            tab.ScopeButton.onClick.Invoke();
            Assert.AreEqual(3u, plugin.PreviewStageId);
            Assert.That(ButtonText(tab.ScopeButton), Is.EqualTo("Plays: pick object"));
            CollectionAssert.AreEqual(new[] { "move to pick", "pick object", "  approach object", "  grasp pose IK", "move home" }, Lines(),
                "The stages the preview plays are listed; one that owns no step of the solution is not.");
            Assert.AreEqual(SolutionsTab.StageState.InScope, StateOf("pick object"));
            Assert.AreEqual(SolutionsTab.StageState.InScope, StateOf("approach object"));
            Assert.AreEqual(SolutionsTab.StageState.InScope, StateOf("grasp pose IK"));
            Assert.AreEqual(SolutionsTab.StageState.Idle, StateOf("move to pick"));
            Assert.AreEqual("", tab.StageLines[1].Note);

            tab.ScopeButton.onClick.Invoke();
            Assert.AreEqual(4u, plugin.PreviewStageId);
            Assert.AreEqual(SolutionsTab.StageState.Idle, StateOf("pick object"), "Only part of it plays.");
            Assert.AreEqual(SolutionsTab.StageState.InScope, StateOf("approach object"));
            Assert.AreEqual(SolutionsTab.StageState.Idle, StateOf("grasp pose IK"));

            while (plugin.PreviewStageId != null) tab.ScopeButton.onClick.Invoke();
            CollectionAssert.AreEqual(new[] { "move to pick", "pick object", "move home" }, Lines(), "Back to the whole solution, the container closes.");
            AssertEveryCharacterCanBeDrawn();
        }

        [UnityTest]
        public IEnumerator WhileExecuting_TheListFollowsTheRobot_IntoAContainerAndOutAgain()
        {
            bus.SetServiceHandler("/get_solution", request =>
                new GetSolutionResponse(true, "", NestedSolution(((GetSolutionRequest)request).solution_id)));
            yield return Plan(NestedDescription(), 7, 4);

            plugin.Execute(plugin.Results.Single(r => r.gameObject.activeSelf).Result, _ => { });
            var goal = execute.Accept();
            yield return null;
            Assert.AreEqual(SolutionsTab.StageState.Running, StateOf("move to pick"));
            CollectionAssert.AreEqual(new[] { "move to pick", "pick object", "move home" }, Lines());

            execute.Feedback(new ExecuteSolutionFeedback(0, 4, 2));            // step 1 is done: the robot approaches
            CollectionAssert.AreEqual(new[] { "move to pick", "pick object", "  approach object", "  grasp pose IK", "move home" }, Lines());
            Assert.AreEqual(SolutionsTab.StageState.Done, StateOf("move to pick"));
            Assert.AreEqual(SolutionsTab.StageState.RunningInside, StateOf("pick object"));
            Assert.AreEqual(SolutionsTab.StageState.Running, StateOf("approach object"));
            Assert.AreEqual(SolutionsTab.StageState.Idle, StateOf("grasp pose IK"));
            Assert.AreEqual(1, tab.StageLines.Count(l => l.State == SolutionsTab.StageState.Running), "One line is the one the robot is in.");

            execute.Feedback(new ExecuteSolutionFeedback(2, 4, 5));            // steps 1-3 are done: the robot goes home
            CollectionAssert.AreEqual(new[] { "move to pick", "pick object", "move home" }, Lines());
            Assert.AreEqual(SolutionsTab.StageState.Done, StateOf("pick object"));
            Assert.AreEqual(SolutionsTab.StageState.Running, StateOf("move home"));
            AssertEveryCharacterCanBeDrawn();

            goal.Complete(RosActionGoalStatus.Succeeded, new ExecuteSolutionResult(true, "", new MoveItErrorCodesMsg()));
            while (client.Busy) yield return null;
        }

        [UnityTest]
        public IEnumerator ATaskWithMoreStagesThanTheTabHasRoomFor_SaysHowManyAreNotDrawn()
        {
            const int count = SolutionsTab.MaxStageRows + 9;
            var stages = new System.Collections.Generic.List<StageDescriptionMsg> { new StageDescriptionMsg { id = 1, parent_id = 0, name = "long task" } };
            for (uint i = 0; i < count; i++) stages.Add(new StageDescriptionMsg { id = 10 + i, parent_id = 1, name = $"stage {i + 1}" });
            bus.SetServiceHandler("/get_solution", request => new GetSolutionResponse(true, "", new SolutionMsg
            {
                sub_trajectory = stages.Skip(1).Select(stage => new SubTrajectoryMsg
                {
                    info = new SolutionInfoMsg { id = 500 + stage.id, cost = 0.1f, stage_id = stage.id },
                    trajectory = Motion(0.0, 0.1),
                }).ToArray()
            }));
            yield return Plan(new TaskDescriptionMsg { task_id = k_TopicTask, stages = stages.ToArray() }, 7);

            Assert.AreEqual(count, tab.StageLines.Count);
            var drawn = tab.Root.GetComponentsInChildren<TMPro.TextMeshProUGUI>(false).Where(l => l.name == "Name").Select(l => l.text).ToList();
            Assert.AreEqual(SolutionsTab.MaxStageRows, drawn.Count);
            Assert.AreEqual($"stage {SolutionsTab.MaxStageRows - 1}", drawn[^2]);
            Assert.AreEqual("+ 10 more", drawn[^1]);
            AssertEveryCharacterCanBeDrawn();
        }

        [UnityTest]
        public IEnumerator FirstSolution_IsFetchedSelectedAndGetsAWorldHandle()
        {
            yield return Plan(7, 4);

            Assert.AreEqual(7u, plugin.SelectedSolutionId);
            Assert.IsNotNull(plugin.SelectedSolution);
            var selectable = plugin.Results.Single();
            Assert.IsTrue(selectable.gameObject.activeSelf);
            Assert.IsNotNull(selectable.GetComponentInChildren<Collider>(), "A plan needs a collider to be ray-selectable.");
            Assert.AreEqual(SelectionKind.Trajectory, selectable.Kind);
            CollectionAssert.AreEqual(new[] { "move to pick", "grasp" }, tab.StageLines.Select(l => l.Name).ToArray(),
                "The lines are named from the description by stage_id");
        }

        [UnityTest]
        public IEnumerator ExecutingTheSecondSolution_HighlightFollowsFeedback_AndCancelShowsAsCancelled()
        {
            yield return Plan(7, 4);
            tab.SolutionButtons[1].onClick.Invoke();
            Assert.AreEqual(4u, plugin.SelectedSolutionId);
            var result = plugin.Results.Single(r => r.gameObject.activeSelf).Result;

            ExecutionStatus last = default;
            plugin.Execute(result, s => last = s);
            Assert.AreEqual(4u, execute.LastGoal.solution_id);
            Assert.AreEqual(k_Task, execute.LastGoal.task_id);
            var goal = execute.Accept();
            yield return null;

            var record = tab.Root.GetComponentsInChildren<UnityEngine.UI.Button>(true).First(b => b.name == "Record");
            var cancel = tab.Root.GetComponentsInChildren<UnityEngine.UI.Button>(true).First(b => b.name == "Cancel");
            Assert.IsFalse(record.interactable, "No new plan while a goal is active");
            Assert.IsTrue(cancel.interactable);
            Assert.AreEqual(SolutionsTab.StageState.Running, StateOf("move to pick"));
            Assert.AreEqual(SolutionsTab.StageState.Idle, StateOf("grasp"));
            AssertEveryCharacterCanBeDrawn();

            execute.Feedback(new ExecuteSolutionFeedback(0, 2, 2));
            Assert.AreEqual(SolutionsTab.StageState.Done, StateOf("move to pick"), "The stage behind is done; the stage in hand is the running one.");
            Assert.AreEqual(SolutionsTab.StageState.Running, StateOf("grasp"));
            Assert.AreEqual("EXECUTING: step 1/2 done", tab.StatusText);
            AssertEveryCharacterCanBeDrawn();

            cancel.onClick.Invoke();
            Assert.IsTrue(goal.CancelRequested);
            goal.CompleteCancel(RosActionCancelReturnCode.None);
            goal.Complete(RosActionGoalStatus.Canceled,
                new ExecuteSolutionResult(false, "", new MoveItErrorCodesMsg(MoveItErrorCodesMsg.PREEMPTED, "", "")));
            while (client.Busy) yield return null;
            yield return null;

            Assert.AreEqual("CANCELED", tab.StatusText);
            Assert.AreEqual(ExecutionPhase.Canceled, last.Phase);
            Assert.IsFalse(cancel.interactable);
        }

        [UnityTest]
        public IEnumerator Replanning_ClearsTheBrowser()
        {
            yield return Plan(7, 4);
            Assert.AreEqual(2, tab.SolutionButtons.Count);

            Task replan = client.PlanAsync("object", new PoseStampedMsg());
            yield return null;
            Assert.AreEqual(0, tab.SolutionButtons.Count);
            Assert.IsNull(plugin.SelectedSolutionId);
            Assert.IsEmpty(plugin.Results);
            Assert.IsEmpty(tab.StageLines);
            Assert.AreEqual("", tab.SummaryText);

            plan.Reject();
            while (!replan.IsCompleted) yield return null;
            Assert.That(tab.StatusText, Does.StartWith("REJECTED"));
        }

        [Test]
        public void Record_IsAvailable_WithNothingToSwitchFirst()
        {
            var record = tab.Root.GetComponentsInChildren<UnityEngine.UI.Button>(true).First(b => b.name == "Record");
            Assert.IsTrue(record.interactable, "The server is there and idle: a pick & place can be recorded.");
            Assert.AreEqual("Record pick & place", record.GetComponentInChildren<TMPro.TextMeshProUGUI>().text);
        }

        // --- preview scope ----------------------------------------------------------------

        [UnityTest]
        public IEnumerator ScopingToAStage_PreviewsOnlyItsSteps()
        {
            yield return Plan(7, 4);
            CollectionAssert.AreEqual(new uint[] { 1, 2, 3 }, plugin.PreviewableStages, "stages with steps, in tree order");
            Assert.That(ButtonText(tab.ScopeButton), Is.EqualTo(SolutionsTab.WholeSolutionText));

            tab.ScopeButton.onClick.Invoke();
            Assert.AreEqual(2u, plugin.PreviewStageId, "stage 1 holds every step: that is the whole solution, which the button has already");
            Assert.That(ButtonText(tab.ScopeButton), Is.EqualTo("Plays: move to pick"));
            Assert.AreEqual(SolutionsTab.StageState.InScope, StateOf("move to pick"), "which steps the preview plays is marked in the list");
            Assert.AreEqual(SolutionsTab.StageState.Idle, StateOf("grasp"));

            robot.Applied.Clear();
            ui.Bound["preview"](plugin.Results.Single());              // the shared tier 2 verb on the handle
            yield return new WaitForSeconds(0.1f);

            Assert.IsTrue(player.IsPlaying, "a partial preview holds its end state");
            Assert.That(tab.StatusText, Does.Contain("Previewing move to pick of solution 7"));
            var positions = robot.Applied.Select(a => a.positions[0]).ToList();
            Assert.That(positions, Has.Member(1.0).And.Member(2.0), "step 1 (stage 2) plays");
            Assert.That(positions, Has.No.Member(3.0).And.No.Member(4.0), "step 2 (stage 3) never plays");

            tab.ScopeButton.onClick.Invoke();
            tab.ScopeButton.onClick.Invoke();
            Assert.IsNull(plugin.PreviewStageId, "wraps back to the whole solution");
            player.Stop();
        }

        // --- the tab's own preview button -----------------------------------------------
        //
        // The solution's handle is at the end effector and the panel opens in front of the
        // user: on the headset the handle's menu, which had the only Preview, stood behind the
        // panel, and the button on the tab that read "Preview: whole solution" played nothing.

        [UnityTest]
        public IEnumerator Preview_OnTheTab_PlaysTheSelectedSolution_AndTheSameButtonStopsIt()
        {
            Assert.IsFalse(tab.PreviewButton.interactable, "Nothing to preview before a task.");
            Assert.That(ButtonText(tab.PreviewButton), Is.EqualTo(SolutionsTab.PreviewText));

            yield return Plan(7, 4);
            Assert.IsTrue(tab.PreviewButton.interactable, "The first solution is selected and has arrived.");
            string planned = tab.StatusText;
            player.PreviewSpeed = 0.01f;                               // 20 ms of motion, played over two seconds
            robot.Applied.Clear();

            tab.PreviewButton.onClick.Invoke();

            Assert.IsTrue(player.IsPlaying, "The press plays the preview.");
            Assert.IsTrue(plugin.IsPreviewing);
            Assert.That(ButtonText(tab.PreviewButton), Is.EqualTo(SolutionsTab.StopPreviewText), "While it plays, the button that started it stops it.");
            Assert.IsTrue(tab.PreviewButton.interactable);
            Assert.That(tab.StatusText, Is.EqualTo("Previewing solution 7..."));
            Assert.IsTrue(plugin.IsPreviewPlaying(plugin.Results.Single().Result), "The solution's own menu offers Stop Preview meanwhile.");
            yield return null;
            Assert.IsNotEmpty(robot.Applied, "The robot is moved.");

            tab.PreviewButton.onClick.Invoke();

            Assert.IsFalse(player.IsPlaying, "The second press stops it.");
            Assert.That(ButtonText(tab.PreviewButton), Is.EqualTo(SolutionsTab.PreviewText));
            Assert.That(tab.StatusText, Is.EqualTo(planned), "The line no longer says that a preview plays.");
            Assert.IsFalse(plugin.IsPreviewPlaying(plugin.Results.Single().Result));
        }

        [UnityTest]
        public IEnumerator Preview_OnTheTab_GoesBackToPreview_WhenThePreviewEndsByItself()
        {
            yield return Plan(7, 4);
            string planned = tab.StatusText;

            tab.PreviewButton.onClick.Invoke();
            Assert.That(ButtonText(tab.PreviewButton), Is.EqualTo(SolutionsTab.StopPreviewText));
            int frames = 0;
            while (player.IsPlaying && frames++ < 600) yield return null;   // two steps of 10 ms

            Assert.IsFalse(player.IsPlaying);
            Assert.That(ButtonText(tab.PreviewButton), Is.EqualTo(SolutionsTab.PreviewText));
            Assert.IsTrue(tab.PreviewButton.interactable, "And it can be watched again.");
            Assert.That(tab.StatusText, Is.EqualTo(planned));
        }

        [UnityTest]
        public IEnumerator Preview_OnTheTab_PlaysTheStageTheScopeNames()
        {
            yield return Plan(7, 4);
            tab.ScopeButton.onClick.Invoke();                         // move to pick
            robot.Applied.Clear();

            tab.PreviewButton.onClick.Invoke();
            yield return new WaitForSeconds(0.1f);

            Assert.That(tab.StatusText, Is.EqualTo("Previewing move to pick of solution 7..."));
            var positions = robot.Applied.Select(a => a.positions[0]).ToList();
            Assert.That(positions, Has.Member(1.0).And.Member(2.0), "step 1 (stage 2) plays");
            Assert.That(positions, Has.No.Member(3.0).And.No.Member(4.0), "step 2 (stage 3) never plays");
            player.Stop();
        }

        [UnityTest]
        public IEnumerator Preview_OnTheTab_IsNotOffered_WhileTheRobotExecutes_AndTheTabStaysWithinSevenElements()
        {
            yield return Plan(8, 7, 6, 5);
            Assert.LessOrEqual(tab.InteractiveElementCount, 7, "idle, with solutions");

            plugin.Execute(plugin.Results.Single(r => r.gameObject.activeSelf).Result, _ => { });
            var goal = execute.Accept();
            yield return null;

            Assert.IsFalse(tab.PreviewButton.interactable, "The robot follows the real one now.");
            Assert.IsTrue(Button("Cancel").interactable);
            Assert.IsFalse(Button("Record").interactable, "Cancel and Record are never offered together.");
            Assert.LessOrEqual(tab.InteractiveElementCount, 7, "executing");

            goal.Complete(RosActionGoalStatus.Succeeded, new ExecuteSolutionResult(true, "", new MoveItErrorCodesMsg()));
            yield return null;
            Assert.IsTrue(tab.PreviewButton.interactable, "Offered again once the execution is over.");
        }

        // --- stage attempts (partial / failed) -----------------------------------------

        [UnityTest]
        public IEnumerator PartialStageAttempt_IsFetchedWithItsStartScene_Previewed_AndNeverExecutable()
        {
            var requests = RecordGetSolution(id => new GetSolutionResponse(true, "", Solution(id)));
            yield return Plan(7, 4);
            tab.ScopeButton.onClick.Invoke();                         // stage 2: solved 100..103, none complete
            Assert.AreEqual(2u, plugin.PreviewStageId);
            Assert.That(ButtonText(tab.AttemptButton), Is.EqualTo("Attempt: 4 to preview"));
            Assert.IsTrue(tab.AttemptButton.interactable);
            int before = requests.Count;

            tab.AttemptButton.onClick.Invoke();

            Assert.AreEqual(before + 1, requests.Count);
            Assert.AreEqual(100u, requests[^1].solution_id);
            Assert.IsTrue(requests[^1].include_start_scene, "A partial solution starts mid-task; its start scene is needed.");
            Assert.IsTrue(player.IsPlaying, "The tap must end in a preview.");
            Assert.That(plugin.PreviewStatus, Does.Contain("Previewing stage solution 100"));
            Assert.That(ButtonText(tab.AttemptButton), Is.EqualTo("Attempt: #100 partial (1/4)"));
            Assert.AreEqual(7u, plugin.SelectedSolutionId, "Partial solutions must never become the executable selection.");
            Assert.AreEqual(1, plugin.Results.Count, "and get no handle, so execute can never reach them");
            player.Stop();
        }

        [UnityTest]
        public IEnumerator FailedAttempt_ShowsWhyItFailed()
        {
            RecordGetSolution(id => new GetSolutionResponse(true, "", new SolutionMsg
            {
                sub_solution = new[] { new SubSolutionMsg { info = new SolutionInfoMsg { id = id, stage_id = 3, comment = "object in collision with table" } } },
            }));
            yield return Plan(7, 4);
            var stats = PickPlaceClientTests.Statistics(k_TopicTask, 7, 4);
            stats.stages[2].failed = new uint[] { 300 };
            bus.Inbound("/pick_place/statistics", stats);

            var attempts = plugin.AttemptsOf(3);
            Assert.AreEqual(2, attempts.Count, "the partial 200 and the failed 300");
            Assert.IsTrue(attempts[1].Failed);

            plugin.PreviewStageSolution(300, failed: true);

            Assert.That(plugin.PreviewStatus, Does.Contain("object in collision with table"));
            Assert.That(tab.StatusText, Does.Contain("object in collision with table"));
            Assert.AreEqual(7u, plugin.SelectedSolutionId);
            Assert.IsFalse(player.IsPlaying, "nothing to play; the reason is the preview");
        }

        [UnityTest]
        public IEnumerator ServerRefusingAPartialSolution_IsShown_AndTheBrowserStaysUsable()
        {
            RecordGetSolution(id => id >= 100
                ? new GetSolutionResponse(false, "unknown solution id 100 for task t", new SolutionMsg())
                : new GetSolutionResponse(true, "", Solution(id)));
            yield return Plan(7, 4);

            plugin.PreviewStageSolution(100);
            Assert.That(plugin.PreviewStatus, Does.Contain("unknown solution id 100"));

            tab.SolutionButtons[1].onClick.Invoke();
            Assert.AreEqual(4u, plugin.SelectedSolutionId);
            Assert.IsNotNull(plugin.SelectedSolution, "An older server rejecting partial ids must not break the browser.");
        }

        [UnityTest]
        public IEnumerator NoAttemptPreviewWhileExecuting()
        {
            var requests = RecordGetSolution(id => new GetSolutionResponse(true, "", Solution(id)));
            yield return Plan(7, 4);
            plugin.Execute(plugin.Results.Single().Result, _ => { });
            execute.Accept();
            yield return null;
            int before = requests.Count;

            plugin.PreviewStageSolution(100);

            Assert.AreEqual(before, requests.Count);
            Assert.That(plugin.PreviewStatus, Does.Contain("executing"));
            Assert.IsFalse(tab.AttemptButton.interactable);
        }

        private System.Collections.Generic.List<GetSolutionRequest> RecordGetSolution(System.Func<uint, GetSolutionResponse> respond)
        {
            var requests = new System.Collections.Generic.List<GetSolutionRequest>();
            bus.SetServiceHandler("/get_solution", request =>
            {
                var r = (GetSolutionRequest)request;
                requests.Add(r);
                return respond(r.solution_id);
            });
            return requests;
        }

        private IEnumerator Plan(params uint[] ids) => Plan(PickPlaceClientTests.Description(k_TopicTask), ids);

        private IEnumerator Plan(TaskDescriptionMsg description, params uint[] ids)
        {
            Task goal = client.PlanAsync("object", new PoseStampedMsg());
            var accepted = plan.Accept();
            yield return null;
            plan.Feedback(new PickPlaceFeedback(k_Task, "planning", (uint)ids.Length, 1f));
            bus.Inbound("/pick_place/description", description);
            bus.Inbound("/pick_place/statistics", PickPlaceClientTests.Statistics(k_TopicTask, ids));
            accepted.Complete(RosActionGoalStatus.Succeeded, new PickPlaceResult(true, "", k_Task, 0, new MoveItErrorCodesMsg()));
            while (!goal.IsCompleted) yield return null;
            yield return null;                                   // destroyed solution buttons leave the hierarchy
        }

        private static string ButtonText(UnityEngine.UI.Button button) =>
            button.GetComponentInChildren<TMPro.TextMeshProUGUI>().text;

        [UnityTest]
        public IEnumerator ThePlannerAndItsParameters_GoWithTheNextTask()
        {
            bus.SetServiceHandler("/query_planner_interface", _ => new QueryPlannerInterfacesResponse
            {
                planner_interfaces = new[] { new PlannerInterfaceDescriptionMsg { pipeline_id = "ompl", planner_ids = new[] { "RRTConnect", "RRTstar" } } }
            });
            // value "1" is what the MoveIt tab set on move_group; a task starts from the configured "0".
            bus.SetServiceHandler("/describe_planner_params", _ => new DescribePlannerParamsResponse(true, "",
                new[] { new PlannerParamMsg("intermediate_states", PlannerParamMsg.BOOL, "1", "0", false, 0, 0, 0) }));

            tab.PlannerButton.onClick.Invoke();
            Assert.IsTrue(tab.PlannerPage.IsOpen);
            Press("PlannerChoice");
            Assert.AreEqual("RRTConnect", client.PlannerId);
            Press("intermediate_states");
            Assert.LessOrEqual(tab.InteractiveElementCount, 7);
            Press("Back");
            Assert.That(ButtonText(tab.PlannerButton), Is.EqualTo("Planner: RRTConnect"));

            yield return Plan(1);
            Assert.AreEqual("RRTConnect", plan.LastGoal.planner_id);
            CollectionAssert.AreEqual(new[] { "intermediate_states" }, plan.LastGoal.planner_params.keys);
            CollectionAssert.AreEqual(new[] { "1" }, plan.LastGoal.planner_params.values);

            client.SetPlanner("RRTstar");
            Assert.IsEmpty(client.PlannerParams, "Another planner does not get this one's parameters.");
        }

        private void Press(string name) =>
            tab.Root.GetComponentsInChildren<UnityEngine.UI.Button>(false).First(b => b.name == name).onClick.Invoke();

        private UnityEngine.UI.Button Button(string name) =>
            tab.Root.GetComponentsInChildren<UnityEngine.UI.Button>(true).First(b => b.name == name);

        // Two steps: stage 2 moves fr3_joint1 from 1 to 2, stage 3 from 3 to 4.
        private static SolutionMsg Solution(uint id) => new SolutionMsg
        {
            sub_solution = new[] { new SubSolutionMsg { info = new SolutionInfoMsg { id = id, cost = 1f, stage_id = 1 } } },
            sub_trajectory = new[]
            {
                new SubTrajectoryMsg { info = new SolutionInfoMsg { id = id + 10, cost = 0.5f, stage_id = 2 }, trajectory = Motion(1.0, 2.0) },
                new SubTrajectoryMsg { info = new SolutionInfoMsg { id = id + 20, cost = 0.5f, stage_id = 3 }, trajectory = Motion(3.0, 4.0) },
            }
        };

        private static RobotTrajectoryMsg Motion(double from, double to) => new RobotTrajectoryMsg
        {
            joint_trajectory = new JointTrajectoryMsg
            {
                joint_names = new[] { "fr3_joint1" },
                points = new[]
                {
                    new JointTrajectoryPointMsg { positions = new[] { from } },
                    new JointTrajectoryPointMsg { positions = new[] { to }, time_from_start = new RosMessageTypes.BuiltinInterfaces.DurationMsg(0, 10_000_000) },
                }
            }
        };
    }
}
