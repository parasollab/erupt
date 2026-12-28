using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using Erupt.Plugins;
using Erupt.Ui;
using RosMessageTypes.EruptInterfaces;

namespace Erupt.Plugins.MoveIt
{
    /// <summary>
    /// Tier 3 "Planner settings" tab for MoveIt (Guidelines Part 2 tier 3 inventory). Seven
    /// interactive elements at most, per the Part 8 design review: pipeline, planner,
    /// parameters, allowed time, mirror toggle, plan, reset. The attempts and the planner's own
    /// parameters are on the page the parameters button opens (<see cref="PlannerParametersPage"/>). Start and goal are not here —
    /// they come from the end effector's tier 2 verbs. The tab shows the robot that was active
    /// when it was built; the plugin builds a new one when the active robot changes.
    /// </summary>
    public sealed class PlannerSettingsTab
    {
        private static readonly int[] AttemptChoices = { 1, 5, 10, 20 };
        private static readonly float[] TimeChoices = { 1f, 2f, 5f, 10f };
        private static readonly Vector2 ButtonSize = new(300f, 60f);

        private readonly MoveItPlugin plugin;
        private readonly MoveItPlanningClient client;
        private readonly Action<PlanResult> onPlanProduced;
        private readonly Action<string> onPlanFailed;
        private readonly Button pipelineButton, plannerButton, planButton, resetButton;
        private readonly TMPro.TextMeshProUGUI status;
        private readonly RectTransform root;

        private string[] pipelines = Array.Empty<string>();
        private string[] planners = Array.Empty<string>();
        private int pipelineIndex = -1, plannerIndex = -1, attemptsIndex = 2, timeIndex = 2;

        public PlannerSettingsTab(MoveItPlugin plugin, RectTransform content)
        {
            this.plugin = plugin;
            client = plugin.Client;
            root = content;

            var column = UiBuilder.CreateColumn("Planner", content, 8f);
            UiBuilder.Stretch(column.GetComponent<RectTransform>());
            Transform t = column.transform;

            // Pipeline and planner are rebuilt when the query answers; until then they cycle over nothing.
            pipelineButton = UiBuilder.CreateButton("Pipeline", t, "Pipeline: —", ButtonSize, NextPipeline);
            plannerButton = UiBuilder.CreateButton("Planner", t, "Planner: —", ButtonSize, NextPlanner);
            UiBuilder.CreateButton("Parameters", t, "Parameters", ButtonSize, OpenParameters);
            UiBuilder.CreateCycle("Time", t, "Time", TimeChoices.Select(s => $"{s:0.#}s").ToArray(), timeIndex, ButtonSize, i => timeIndex = i);
            // Not a self-contained toggle: the mirror also starts with an execution and stops when
            // the user moves the robot, so the button shows the client's state.
            mirrorButton = UiBuilder.CreateButton("Mirror", t, MirrorText(), ButtonSize, () => client?.SetMirroring(!client.IsMirroring));
            planButton = UiBuilder.CreateButton("Plan", t, "Plan", ButtonSize, () => plugin.RequestPlan(Preferences, _ => { }));
            resetButton = UiBuilder.CreateButton("Reset", t, "Reset start/goal", ButtonSize, () => { plugin.ResetPlanningState(); Refresh(); });
            status = UiBuilder.CreateLabel("Status", t, "No start/goal set", 22f);
            UiBuilder.FitText(status, sideMargin: 12f);   // MoveIt's own words for a failure can be long

            controls = column.gameObject;
            if (client != null) parameters = new PlannerParamsClient(client.Robot);
            page = PlannerParametersPage.Create(content, BuildAttempts, OnParameterChanged, () => ReadParameters(reset: true), CloseParameters);

            SeedFromSettings();
            Refresh();

            onPlanProduced = _ => Refresh();
            onPlanFailed = m => { status.text = $"Planning failed: {m}"; };
            plugin.PlanProduced += onPlanProduced;
            plugin.PlanDiscarded += onPlanProduced;
            plugin.PlanFailed += onPlanFailed;
            plugin.GoalChanged += Refresh;
            if (client != null) client.PlannersUpdated += OnPlanners;
            onMirroringChanged = _ => { if (mirrorButton != null) UiBuilder.SetButtonText(mirrorButton, MirrorText()); };
            if (client != null) client.MirroringChanged += onMirroringChanged;
        }

        // --- the planner's parameters ----------------------------------------------------

        /// <summary>Shown for "default": there is no name to set parameters under.</summary>
        public const string PickPlannerText = "Pick a planner on the MoveIt tab to change its parameters.";
        // An unanswered change is given up after this long, as a planner query is.
        private const float AnswerTimeoutSeconds = 4f;

        private readonly GameObject controls;
        private readonly PlannerParamsClient parameters;
        private readonly PlannerParametersPage page;
        private Dictionary<string, string> unsent = new();
        private bool sending;
        private float sentAt;
        private bool disposed;

        /// <summary>The page with the attempts and the planner's parameters.</summary>
        public PlannerParametersPage ParametersPage => page;

        private void BuildAttempts(Transform parent) =>
            UiBuilder.CreateCycle("Attempts", parent, "Attempts", AttemptChoices.Select(a => a.ToString()).ToArray(), attemptsIndex, ButtonSize, i => attemptsIndex = i);

        private void OpenParameters()
        {
            controls.SetActive(false);
            page.Open();
            ReadParameters();
        }

        private void CloseParameters()
        {
            page.Close();
            controls.SetActive(true);
        }

        private void ReadParameters(bool reset = false)
        {
            if (reset) unsent.Clear();
            if (plannerIndex < 0 || parameters == null) { page.Show(Array.Empty<PlannerParamMsg>(), PickPlannerText); return; }
            string planner = planners[plannerIndex];
            page.Show(Array.Empty<PlannerParamMsg>(), client.IsOnline ? $"Asking MoveIt about {planner}..." : "ROS is not connected.");
            if (!client.IsOnline) return;
            parameters.Describe(pipelines[pipelineIndex], planner, (list, why) => { if (!disposed) page.Show(list, why); }, reset);
        }

        private void OnParameterChanged(string name, string value)
        {
            unsent[name] = value;
            if (sending && Time.realtimeSinceStartup - sentAt < AnswerTimeoutSeconds) return;
            SendParameters();
        }

        // One request at a time: a slider that is being dragged changes faster than MoveIt
        // answers, and what it passed on the way does not matter.
        private void SendParameters()
        {
            if (!client.IsOnline || plannerIndex < 0) { sending = false; unsent.Clear(); ReadParameters(); return; }
            Dictionary<string, string> sent = unsent;
            unsent = new Dictionary<string, string>();
            sending = true;
            sentAt = Time.realtimeSinceStartup;
            string pipeline = pipelines[pipelineIndex], planner = planners[plannerIndex];
            parameters.Set(pipeline, planner, sent, () =>
            {
                if (disposed) return;
                if (unsent.Count > 0) { SendParameters(); return; }
                parameters.Describe(pipeline, planner, (list, why) =>
                {
                    if (disposed) return;
                    sending = false;
                    if (unsent.Count > 0) { SendParameters(); return; }
                    // Rebuilt only when MoveIt says otherwise: a slider may still be held.
                    string refused = list.Where(p => sent.TryGetValue(p.name, out string value) && !PlannerParametersPage.Same(p.value, value))
                                         .Select(p => p.name).FirstOrDefault();
                    if (why != null) page.Show(list, why);
                    else if (refused != null) page.Show(list, $"MoveIt did not take the value for {refused.Replace('_', ' ')}.");
                });
            });
        }

        private readonly Button mirrorButton;
        private readonly Action<bool> onMirroringChanged;
        private string MirrorText() => $"Mirror joints: {(client != null && client.IsMirroring ? "on" : "off")}";

        public RectTransform Root => root;
        public int InteractiveElementCount => UiBuilder.CountInteractive(root);

        /// <summary>What the plan button (and the tier 2 plan verb) sends.</summary>
        public PlanPreferences Preferences => new PlanPreferences
        {
            PipelineId = pipelineIndex >= 0 ? pipelines[pipelineIndex] : plugin.Settings.planningPipelineId,
            PlannerId = plannerIndex >= 0 ? planners[plannerIndex] : plugin.Settings.defaultPlannerId,
            Attempts = AttemptChoices[attemptsIndex],
            AllowedTimeSeconds = TimeChoices[timeIndex]
        };

        public void Dispose()
        {
            disposed = true;
            if (plugin == null) return;
            plugin.PlanProduced -= onPlanProduced;
            plugin.PlanDiscarded -= onPlanProduced;
            plugin.PlanFailed -= onPlanFailed;
            plugin.GoalChanged -= Refresh;
            if (client != null) client.PlannersUpdated -= OnPlanners;
            if (client != null) client.MirroringChanged -= onMirroringChanged;
        }

        private void SeedFromSettings()
        {
            var s = plugin.Settings;
            attemptsIndex = Mathf.Max(0, Array.IndexOf(AttemptChoices, s.defaultNumPlanningAttempts));
            timeIndex = Mathf.Max(0, Array.IndexOf(TimeChoices, s.defaultAllowedPlanningTime));
            if (client != null && client.Planners.Count > 0) OnPlanners(client.Planners);
        }

        private void OnPlanners(IReadOnlyList<PlannerListing> listings)
        {
            pipelines = listings.Select(l => l.PipelineId).ToArray();
            pipelineIndex = Math.Max(0, Array.IndexOf(pipelines, plugin.Settings.planningPipelineId));
            if (pipelines.Length == 0) pipelineIndex = -1;
            FillPlanners();
            Refresh();
            // MoveIt is back, perhaps restarted with its own values.
            if (page.IsOpen) ReadParameters();
        }

        private void FillPlanners()
        {
            planners = pipelineIndex >= 0 && client != null ? client.PlannersFor(pipelines[pipelineIndex]) : Array.Empty<string>();
            // -1 is "the pipeline's default": no planner is named and MoveIt uses the one it
            // configured for the group. That is the choice until the settings name a planner
            // the pipeline lists, or the user picks one. (Picking the first of the list instead
            // sent every plan to whichever planner sorts first, configured or not.)
            plannerIndex = Array.IndexOf(planners, plugin.Settings.defaultPlannerId);
        }

        private void NextPipeline()
        {
            if (pipelines.Length == 0) return;
            pipelineIndex = (pipelineIndex + 1) % pipelines.Length;
            FillPlanners();
            Refresh();
        }

        private void NextPlanner()
        {
            if (planners.Length == 0) return;
            // default -> each listed planner -> default
            plannerIndex = plannerIndex + 1 >= planners.Length ? -1 : plannerIndex + 1;
            Refresh();
        }

        private void Refresh()
        {
            UiBuilder.SetButtonText(pipelineButton, $"Pipeline: {(pipelineIndex >= 0 ? pipelines[pipelineIndex] : "—")}");
            UiBuilder.SetButtonText(plannerButton, $"Planner: {(plannerIndex >= 0 ? planners[plannerIndex] : planners.Length > 0 ? "default" : "—")}");
            bool ready = plugin.HasStart && plugin.HasGoal;
            UiBuilder.SetInteractable(planButton, ready);
            UiBuilder.SetInteractable(resetButton, plugin.HasStart || plugin.HasGoal);
            PlanResult last = client != null ? plugin.LastResultFor(client.Robot) : plugin.LastResult;
            if (last != null)
                status.text = $"Plan: {last.Trajectory?.points?.Length ?? 0} waypoints in {last.PlanningTimeSeconds:0.00}s";
            else
                status.text = ready ? "Start and goal set"
                            : plugin.HasGoal ? "Goal set — use Set Start on the end effector"
                            : plugin.HasStart ? "Start set — use Set Goal on the end effector"
                            : "Use Set Start and Set Goal on the end effector";
        }
    }
}
