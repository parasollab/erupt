using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Ui;

namespace Erupt.Plugins.Tests
{
    public class PlanningPluginTests
    {
        private GameObject go;
        private FakePlanner planner;
        private FakeUiHost ui;
        private EruptContext context;

        [SetUp]
        public void SetUp()
        {
            go = new GameObject("planner");
            planner = go.AddComponent<FakePlanner>();
            ui = new FakeUiHost();
            context = new EruptContext { Ui = ui, Undo = new UndoStack() };
            ((IEruptPlugin)planner).OnRegister(context);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(go);

        [Test]
        public void Register_ContributesTheGuidelineVerbsAndOneTab()
        {
            CollectionAssert.IsSubsetOf(new[] { "set-goal", "plan", "preview", "execute" }, ui.Bound.Keys);
            Assert.AreEqual(3, ui.Registered.Count, "Only 'plan', 'stop-preview' and 'delete-plan' are new; the rest already exist in the table and are bound, not added.");
            Assert.AreEqual((SelectionKind.EndEffector, "plan", "fake"), ui.Registered[0]);
            Assert.AreEqual((SelectionKind.Trajectory, PlanningPlugin.StopPreviewVerb, "fake"), ui.Registered[1]);
            Assert.AreEqual((SelectionKind.Trajectory, PlanningPlugin.DeletePlanVerb, "fake"), ui.Registered[2]);
            // The preview speed is a value on the plan's menu, not an action: a slider entry.
            Verb speed = ui.Verbs.For(SelectionKind.Trajectory).First(v => v.Id == PlanningPlugin.PreviewSpeedVerb);
            Assert.IsTrue(speed.IsSlider);
            Assert.AreEqual("fake", speed.PluginId);
            // A planner whose preview ends by itself never shows it.
            Assert.IsFalse(planner.IsPreviewPlaying(null));
            Assert.AreEqual(new[] { "planner-fake" }, ui.Tabs);

            Verb plan = ui.Verbs.For(SelectionKind.EndEffector).First(v => v.Id == "plan");
            Assert.AreEqual(VerbOrigin.Plugin, plan.Origin);
            Assert.AreEqual("fake", plan.PluginId);
        }

        [Test]
        public void SetGoalVerb_ReachesThePlugin()
        {
            var target = new GameObject("ee").AddComponent<SelectableMarker>();
            target.SetKind(SelectionKind.EndEffector);
            ui.Bound["set-goal"](target);
            Assert.AreSame(target, planner.GoalTarget);
            Object.DestroyImmediate(target.gameObject);
        }

        // The plan's handle lives under the plugin, so a marker says which robot it is for.
        [Test]
        public void APlansHandle_BelongsToTheActiveRobot()
        {
            var robots = Erupt.Robot.Tests.FakeRobots.Registry(new Erupt.Ros.Tests.FakeRosBus());
            var robotGo = new GameObject("another planner");
            try
            {
                var left = Erupt.Robot.Tests.FakeRobots.Add(robots, "left", "left", new Erupt.Robot.Tests.FakeRobotModel("j1"));
                var right = Erupt.Robot.Tests.FakeRobots.Add(robots, "right", "right", new Erupt.Robot.Tests.FakeRobotModel("j1"));
                robots.SetActive(right);
                var other = robotGo.AddComponent<FakePlanner>();
                ((IEruptPlugin)other).OnRegister(new EruptContext { Ui = new FakeUiHost(), Undo = new UndoStack(), Robots = robots });

                other.RequestPlan(new PlanPreferences(), _ => { });

                Assert.AreSame(right, robots.OwnerOf(other.Results[0].gameObject));
                Assert.AreNotSame(left, robots.OwnerOf(other.Results[0].gameObject));
            }
            finally
            {
                Object.DestroyImmediate(robotGo);
                Erupt.Robot.Tests.FakeRobots.DestroyAll(robots);
            }

            // Without robots in the context the handle is simply unowned.
            planner.RequestPlan(new PlanPreferences(), _ => { });
            Assert.IsNull(planner.Results[0].GetComponent<Erupt.Robot.RobotOwned>());
        }

        [Test]
        public void Plan_SpawnsATrajectorySelectable_AndRaisesPlanProduced()
        {
            PlanResult seen = null;
            planner.PlanProduced += r => seen = r;

            ui.Bound["plan"](null);

            Assert.AreEqual(1, planner.PlanCalls);
            Assert.IsNotNull(seen);
            Assert.AreSame(seen, planner.LastResult);
            Assert.AreEqual("fake", seen.PlannerId, "PublishResult fills the planner id.");
            Assert.AreEqual(1, planner.Results.Count);
            var selectable = planner.Results[0];
            Assert.AreEqual(SelectionKind.Trajectory, selectable.Kind, "Trajectory verbs need a Trajectory selectable to attach to.");
            Assert.AreSame(seen, selectable.Result);
            Assert.AreSame(planner, selectable.Owner);
        }

        [Test]
        public void TheDeleteVerb_ThrowsThePlanAway_AndThePlanBeforeItIsTheLastAgain()
        {
            ui.Bound["plan"](null);
            ui.Bound["plan"](null);
            TrajectorySelectable first = planner.Results[0], second = planner.Results[1];
            PlanResult discarded = null;
            planner.PlanDiscarded += r => discarded = r;
            Assert.IsTrue(ui.Verbs.IsShownFor(SelectionKind.Trajectory, PlanningPlugin.DeletePlanVerb, second));

            // The plan whose preview keeps playing is stopped first.
            planner.Looping = second.Result;
            ui.Bound[PlanningPlugin.DeletePlanVerb](second);

            Assert.AreEqual(1, planner.StopCalls, "Its preview was stopped.");
            Assert.AreSame(second.Result, discarded);
            CollectionAssert.AreEqual(new[] { first }, planner.Results.ToArray());
            Assert.AreSame(first.Result, planner.LastResult, "The plan before it is the last plan again.");

            planner.Looping = null;
            ui.Bound[PlanningPlugin.DeletePlanVerb](first);
            Assert.AreEqual(1, planner.StopCalls, "A plan that is not playing stops nothing.");
            Assert.IsEmpty(planner.Results);
            Assert.IsNull(planner.LastResult);
            Assert.IsFalse(planner.Discard(first.Result), "A plan that is gone is not thrown away twice.");
        }

        [Test]
        public void APlannerThatKeepsItsPlans_HasNoDeleteOnThem_AndTheSpeedIsOnlyOnAPlan()
        {
            ui.Bound["plan"](null);
            TrajectorySelectable plan = planner.Results[0];
            Assert.IsTrue(ui.Verbs.IsShownFor(SelectionKind.Trajectory, PlanningPlugin.DeletePlanVerb, plan));
            Assert.IsTrue(ui.Verbs.IsShownFor(SelectionKind.Trajectory, PlanningPlugin.PreviewSpeedVerb, plan));

            planner.KeepsItsPlans = true;
            Assert.IsFalse(ui.Verbs.IsShownFor(SelectionKind.Trajectory, PlanningPlugin.DeletePlanVerb, plan));

            // Something of the Trajectory kind that is no planner's plan has neither.
            var other = new GameObject("not a plan").AddComponent<SelectableMarker>();
            other.SetKind(SelectionKind.Trajectory);
            Assert.IsFalse(ui.Verbs.IsShownFor(SelectionKind.Trajectory, PlanningPlugin.DeletePlanVerb, other));
            Assert.IsFalse(ui.Verbs.IsShownFor(SelectionKind.Trajectory, PlanningPlugin.PreviewSpeedVerb, other));
            Object.DestroyImmediate(other.gameObject);

            // On the menu: what plays the plan, then how fast, then Delete, which stays last.
            planner.KeepsItsPlans = false;
            string[] row = ui.Verbs.For(SelectionKind.Trajectory, plan).Where(v => v.IsAvailable).Select(v => v.Id).ToArray();
            CollectionAssert.AreEqual(new[] { "execute", "preview", PlanningPlugin.StopPreviewVerb, PlanningPlugin.PreviewSpeedVerb, PlanningPlugin.DeletePlanVerb },
                ui.Verbs.For(SelectionKind.Trajectory).Where(v => v.IsAvailable).Select(v => v.Id).ToArray());
            Assert.AreEqual(PlanningPlugin.DeletePlanVerb, row[row.Length - 1]);
        }

        [Test]
        public void ThePreviewSpeed_IsSnappedAndClamped_Kept_AndHandedToThePlanner()
        {
            IUserSettingsStore before = UserSettings.Store;
            var store = new MemoryUserSettingsStore();
            UserSettings.Store = store;
            try
            {
                Assert.AreEqual(1f, PlanningPlugin.PreviewSpeed, 1e-6f, "A plan plays as it was timed until the user says otherwise.");

                Verb entry = ui.Verbs.For(SelectionKind.Trajectory).First(v => v.Id == PlanningPlugin.PreviewSpeedVerb);
                entry.Slider.Set(0.52f);   // what the slider on the plan's menu does
                Assert.AreEqual(0.5f, PlanningPlugin.PreviewSpeed, 1e-6f, "In steps of a tenth.");
                Assert.AreEqual(0.5f, entry.Slider.Get(), 1e-6f);
                Assert.IsTrue(store.Has(PlanningPlugin.PreviewSpeedKey), "Kept between sessions.");
                CollectionAssert.AreEqual(new[] { 0.5f }, planner.PreviewSpeeds, "The planner is told, for the previews that are playing.");
                Assert.AreEqual("50 %", entry.Slider.Format(0.5f));

                PlanningPlugin.PreviewSpeed = 0.5f;
                Assert.AreEqual(1, planner.PreviewSpeeds.Count, "The same value again is no change.");

                PlanningPlugin.PreviewSpeed = 0f;
                Assert.AreEqual(PlanningPlugin.SlowestPreview, PlanningPlugin.PreviewSpeed, 1e-6f);
                PlanningPlugin.PreviewSpeed = 7f;
                Assert.AreEqual(PlanningPlugin.FastestPreview, PlanningPlugin.PreviewSpeed, 1e-6f);

                // A planner that has left is not told any more.
                ((IEruptPlugin)planner).OnUnregister(context);
                Assert.AreEqual(1, store.Saves, "Written out when the planner goes.");
                int told = planner.PreviewSpeeds.Count;
                PlanningPlugin.PreviewSpeed = 1f;
                Assert.AreEqual(told, planner.PreviewSpeeds.Count);
            }
            finally
            {
                UserSettings.Store = before;
            }
        }

        [Test]
        public void PreviewAndExecuteVerbs_UseTheSelectedTrajectory()
        {
            ui.Bound["plan"](null);
            var selectable = planner.Results[0];

            ui.Bound["preview"](selectable);
            ui.Bound["execute"](selectable);
            Assert.AreEqual(1, planner.PreviewCalls);
            Assert.AreEqual(1, planner.ExecuteCalls);

            // A non-trajectory selection does nothing rather than throwing.
            var obstacle = new GameObject("o").AddComponent<SelectableMarker>();
            ui.Bound["preview"](obstacle);
            Assert.AreEqual(1, planner.PreviewCalls);
            Object.DestroyImmediate(obstacle.gameObject);
        }

        [UnityTest]
        public IEnumerator Unregister_DestroysTheTrajectorySelectables()
        {
            ui.Bound["plan"](null);
            var selectableGo = planner.Results[0].gameObject;

            ((IEruptPlugin)planner).OnUnregister(context);
            yield return null;

            Assert.IsTrue(selectableGo == null, "Trajectory selectables belong to the registration.");
            Assert.IsEmpty(planner.Results);
            Assert.IsFalse(planner.IsRegistered);
        }
    }
}
