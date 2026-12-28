using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.Tests;
using Erupt.Robot;
using Erupt.Robot.Tests;
using Erupt.Ros.Tests;
using Erupt.Ui;
using RosMessageTypes.EruptInterfaces;
using RosMessageTypes.Moveit;

namespace Erupt.Plugins.MoveIt.Tests
{
    /// <summary>The parameters page of the MoveIt tab, for the second of three robots.</summary>
    public class PlannerParametersTests
    {
        private FakeRosBus bus;
        private GameObject pluginGo, canvasGo;
        private MoveItPlugin plugin;
        private PlannerSettingsTab tab;
        private RobotRegistry robots;
        private readonly List<SetPlannerParamsRequest> sets = new();
        private readonly List<DescribePlannerParamsRequest> described = new();
        private Dictionary<string, string> onMoveIt;
        private bool takesChanges;

        [SetUp]
        public void SetUp()
        {
            sets.Clear();
            described.Clear();
            takesChanges = true;
            onMoveIt = new Dictionary<string, string> { ["goal_bias"] = "0.05", ["intermediate_states"] = "0", ["max_states"] = "0", ["range"] = "0.0" };
            bus = new FakeRosBus();
            bus.SetServiceHandler("/right/query_planner_interface", _ => new QueryPlannerInterfacesResponse
            {
                planner_interfaces = new[] { new PlannerInterfaceDescriptionMsg { pipeline_id = "ompl", planner_ids = new[] { "RRTConnect" } } }
            });
            bus.SetServiceHandler("/right/describe_planner_params", request =>
            {
                described.Add((DescribePlannerParamsRequest)request);
                return new DescribePlannerParamsResponse(true, "", new[]
                {
                    Param("goal_bias", PlannerParamMsg.NUMBER, true, 0, 1, 0.05),
                    Param("intermediate_states", PlannerParamMsg.BOOL),
                    Param("max_states", PlannerParamMsg.INTEGER, true, 8, 1000, 1),
                    Param("range", PlannerParamMsg.NUMBER),
                });
            });
            bus.SetServiceHandler("/right/set_planner_params", request =>
            {
                var set = (SetPlannerParamsRequest)request;
                sets.Add(set);
                for (int i = 0; takesChanges && i < set.@params.keys.Length; i++) onMoveIt[set.@params.keys[i]] = set.@params.values[i];
                return new SetPlannerParamsResponse();
            });

            pluginGo = new GameObject("moveit");
            pluginGo.SetActive(false);
            plugin = pluginGo.AddComponent<MoveItPlugin>();
            robots = FakeRobots.Three(bus);
            ((IEruptPlugin)plugin).OnRegister(new EruptContext { Ros = bus, Robots = robots, Ui = new FakeUiHost(), Undo = new UndoStack() });
            robots.SetActive(robots.All.First(r => r.Id == "right"));
            plugin.Client.QueryPlanners();

            Canvas canvas = UiBuilder.CreateWorldCanvas("Tier3", null, new Vector2(800f, 900f));
            canvasGo = canvas.gameObject;
            tab = new PlannerSettingsTab(plugin, UiBuilder.CreatePanel("Content", canvas.transform, Color.clear));
        }

        [TearDown]
        public void TearDown()
        {
            tab.Dispose();
            Object.DestroyImmediate(canvasGo);
            Object.DestroyImmediate(pluginGo);
            FakeRobots.DestroyAll(robots);
        }

        private PlannerParamMsg Param(string name, byte type, bool ranged = false, double min = 0, double max = 0, double step = 0) =>
            new PlannerParamMsg(name, type, onMoveIt[name], "0", ranged, min, max, step);

        private T Shown<T>(string name) where T : Selectable =>
            tab.Root.GetComponentsInChildren<T>(false).FirstOrDefault(s => s.name == name);

        private void Press(string name) => Shown<Button>(name).onClick.Invoke();

        private void OpenRrtConnect()
        {
            Press("Planner");
            Press("Parameters");
        }

        [Test]
        public void WithoutANamedPlanner_ThePageAsksForOne()
        {
            Press("Parameters");
            Assert.AreEqual(PlannerSettingsTab.PickPlannerText, tab.ParametersPage.Message);
            Assert.IsNotNull(Shown<Button>("Attempts"));
            Assert.IsEmpty(described);
            Press("Back");
            Assert.IsNotNull(Shown<Button>("Plan"));
        }

        [Test]
        public void EveryParameterIsListed_WithTheControlItsValueNeeds_WithinSevenElements()
        {
            OpenRrtConnect();
            Assert.AreEqual("RRTConnect", described.Single().planner_id);
            Assert.IsFalse(described.Single().reset);
            Assert.AreEqual(7, tab.InteractiveElementCount);
            Assert.IsNotNull(Shown<Slider>("goal_bias"));
            Assert.IsNotNull(Shown<Button>("intermediate_states"));
            Assert.IsNotNull(Shown<Button>("max_states"), "0 is outside the suggested range, so it is not put on a slider.");
            Press("More");
            Assert.IsNotNull(Shown<Button>("range"));
        }

        [Test]
        public void AChange_GoesToThisRobotsMoveIt_AndLeavesTheOtherParameters()
        {
            OpenRrtConnect();
            Press("intermediate_states");
            SetPlannerParamsRequest set = sets.Single();
            Assert.AreEqual("ompl", set.pipeline_id);
            Assert.AreEqual("RRTConnect", set.planner_config);
            Assert.AreEqual(robots.Active.Profile != null ? robots.Active.Profile.armGroup ?? "" : "", set.group);
            Assert.IsFalse(set.replace);
            CollectionAssert.AreEqual(new[] { "intermediate_states" }, set.@params.keys);
            CollectionAssert.AreEqual(new[] { "1" }, set.@params.values);

            Shown<Slider>("goal_bias").value = 0.5f;
            Assert.AreEqual("0.5", onMoveIt["goal_bias"]);
            Assert.AreEqual("", tab.ParametersPage.Message);
        }

        [Test]
        public void AChangeMoveItDoesNotTake_IsSaid_AndTheOldValueIsShown()
        {
            OpenRrtConnect();
            takesChanges = false;
            Shown<Slider>("goal_bias").value = 0.5f;
            Assert.AreEqual("MoveIt did not take the value for goal bias.", tab.ParametersPage.Message);
            Assert.AreEqual(0.05f, Shown<Slider>("goal_bias").value, 1e-4f);
        }

        [Test]
        public void TheKeypad_RefusesWhatIsNotAValue_AndSendsWhatIs()
        {
            OpenRrtConnect();
            Press("max_states");
            Assert.IsTrue(tab.ParametersPage.KeypadOpen);
            Press("ParamKey_7");
            Press("SetEntry");
            Assert.IsTrue(tab.ParametersPage.KeypadOpen);
            Assert.AreEqual("Enter a number from 8 to 1000.", tab.ParametersPage.Message);
            Press("ParamKey_5");
            Press("SetEntry");
            Assert.IsFalse(tab.ParametersPage.KeypadOpen);
            Assert.AreEqual("75", onMoveIt["max_states"]);
        }

        [Test]
        public void AStepSoShortThatItBlocksMoveIt_IsRefused()
        {
            var range = new PlannerParamMsg("range", PlannerParamMsg.NUMBER, "0.5", "0.0", true, 0, 40, 0.4);
            Assert.IsNotNull(PlannerParametersPage.WhyNot(range, "0.0001"));
            Assert.IsNull(PlannerParametersPage.WhyNot(range, "0"));
            Assert.IsNull(PlannerParametersPage.WhyNot(range, "0.4"));
        }

        [Test]
        public void Reset_AsksMoveItForItsStartUpConfiguration_InsteadOfSettingValues()
        {
            OpenRrtConnect();
            Press("ResetParameters");
            Assert.IsTrue(described.Last().reset);
            Assert.IsEmpty(sets);
        }

        [Test]
        public void ClosingTheTab_PutsTheKeypadAway()
        {
            OpenRrtConnect();
            Press("max_states");
            canvasGo.SetActive(false);
            canvasGo.SetActive(true);
            Assert.IsFalse(tab.ParametersPage.KeypadOpen);
            Assert.IsNotNull(Shown<Button>("Back"));
        }
    }
}
