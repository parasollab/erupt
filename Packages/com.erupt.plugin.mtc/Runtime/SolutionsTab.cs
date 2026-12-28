using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.MoveIt;
using Erupt.Ui;
using RosMessageTypes.EruptInterfaces;
using RosMessageTypes.MoveitTaskConstructorMsgs;

namespace Erupt.Plugins.Mtc
{
    /// <summary>
    /// Tier 3 "MTC" tab: the solution browser and the execution panel, in two columns under a
    /// line with the task's name and the status. On the left the controls: the pick/place
    /// recorder entry (which is the plan button), the current task's solutions, <b>Preview</b>
    /// for the selected one (<b>Stop preview</b> while it plays), what the preview plays (the
    /// whole solution or one stage of it), the scoped stage's partial / failed attempts
    /// (cycling to one previews it from its start scene) and cancel. On the right one list of
    /// the task's stages (<see cref="StageLines"/>), which shows no more than is needed:
    /// the stages the selected solution goes through, a container stage ("pick object") as one
    /// line that opens while the robot is inside it or the preview is scoped to it, and the
    /// counts of what each stage solved and failed only while there is no solution, where they
    /// say why.
    /// Interactive elements: record or cancel (never both: there is something to cancel only
    /// while the server is busy, and nothing can be recorded then) + up to three solution
    /// buttons + preview + scope + attempt = 7 (Part 8); three buttons cover a default plan
    /// (<c>PickPlaceClient.maxSolutions</c> = 3). The planner button, which opens the planner of
    /// the next task and its parameters (<see cref="PlannerParametersPage"/>), shares its place
    /// with attempt: with solutions on the list, attempt has it while a stage is scoped and
    /// planner has it while the scope is the whole solution.
    /// Preview is also a tier 2 verb on the selected solution's handle, next to execute. The
    /// handle is at the robot's end effector, and the panel this tab is on opens in front of
    /// the user, so the handle's menu is as a rule behind the panel: the user who has just
    /// watched the solutions arrive on the tab previews the one they chose from the tab.
    /// The tab shows the robot that was active when it was built (the plugin builds a new one
    /// when the active robot changes); a robot whose ROS side offers no pick-and-place action
    /// reads <see cref="UnavailableText"/> and cannot record.
    /// </summary>
    public sealed class SolutionsTab
    {
        public const int MaxSolutionButtons = 3;
        /// <summary>The most lines the stage list draws; a longer list ends in "+ N more".</summary>
        public const int MaxStageRows = 22;

        // Eight buttons and their gaps in the height the panel leaves under the header line.
        private static readonly Vector2 ButtonSize = new(300f, 50f);
        private static readonly Color SelectedColor = new(0.18f, 0.32f, 0.18f, 0.94f);
        private static readonly Color IdleColor = new(0.16f, 0.17f, 0.20f, 0.94f);

        // The layout, in canvas units: a header line, the controls' column, the stage list.
        private const float Padding = 16f, HeaderHeight = 56f, Gap = 10f, ColumnGap = 24f;
        private const float SummaryHeight = 30f, RowHeight = 28f, SmallestRowHeight = 18f, RowSpacing = 2f;
        private const float RailWidth = 5f, NameInset = 16f, IndentStep = 22f, NoteWidth = 190f;

        // A line's state is drawn, not written: a mark at its left edge, the colour of its
        // name and, for the stage the robot is in, a plate behind it. Nothing here is a
        // character of a symbol font: a tick, a cross and a play triangle (U+2713, U+2717,
        // U+25B6) are in neither TextMeshPro's default font nor the font file its fallback
        // draws from, and were drawn as empty boxes.
        private static readonly Color TextColor = Color.white;
        private static readonly Color QuietTextColor = new(0.60f, 0.63f, 0.65f, 1f);
        private static readonly Color StatusColor = new(0.82f, 0.85f, 0.89f, 1f);
        private static readonly Color RunningColor = new(0.49f, 0.99f, 0.49f, 1f);
        private static readonly Color DoneColor = new(0.49f, 0.99f, 0.49f, 0.40f);
        private static readonly Color ScopeColor = new(0.45f, 0.66f, 0.95f, 1f);
        private static readonly Color ScopePlateColor = new(0.45f, 0.66f, 0.95f, 0.10f);
        private static readonly Color FailedColor = new(1f, 0.54f, 0.48f, 1f);
        private static readonly Color IdleRailColor = new(1f, 1f, 1f, 0.16f);
        private const string FailedMark = "<color=#FF8A7A>", MarkEnd = "</color>";

        /// <summary>Status shown for a robot whose ROS side has no pick-and-place server (or is not connected yet).</summary>
        public const string UnavailableText = "Pick-and-place not available for this robot";
        /// <summary>What stands in the place of the stage list before there is a task.</summary>
        public const string HintText = "Record a pick & place to see its stages here.";

        /// <summary>How a line of the stage list is drawn.</summary>
        public enum StageState
        {
            /// <summary>Nothing to say about it.</summary>
            Idle,
            /// <summary>The preview verb plays it (the scope is this stage or one it is part of).</summary>
            InScope,
            /// <summary>The robot is in this stage.</summary>
            Running,
            /// <summary>The robot is in one of the stages listed under this one.</summary>
            RunningInside,
            /// <summary>The robot has finished it.</summary>
            Done,
            /// <summary>Planning got nothing out of it: no solution and at least one failure.</summary>
            Blocked,
        }

        /// <summary>One line of the stage list.</summary>
        public readonly struct StageLine
        {
            public readonly uint Id;
            public readonly string Name;
            /// <summary>0 for a stage of the task itself, 1 for a stage of a container among those, ...</summary>
            public readonly int Depth;
            public readonly StageState State;
            /// <summary>How many solutions the stage found and how many attempts failed; both 0 when the line shows no counts.</summary>
            public readonly int Solved, Failed;
            /// <summary>For a container whose stages are not listed under it: how many steps of the solution it stands for; else 0.</summary>
            public readonly int Steps;

            public StageLine(uint id, string name, int depth, StageState state, int solved = 0, int failed = 0, int steps = 0)
            {
                Id = id; Name = name; Depth = depth; State = state; Solved = solved; Failed = failed; Steps = steps;
            }

            /// <summary>What stands at the end of the line, in words; empty when there is nothing to count.</summary>
            public string Note =>
                Steps > 0 ? $"{Steps} steps" :
                Solved > 0 ? (Failed > 0 ? $"{Solved} solved  {Failed} failed" : $"{Solved} solved") :
                Failed > 0 ? $"{Failed} failed" : "";
        }

        // One drawn line; the lines are kept and reused, as the statistics arrive many times a second.
        private sealed class Row
        {
            public GameObject Root;
            public Image Plate, Rail;
            public TMPro.TextMeshProUGUI Name, Note;
        }

        private readonly MtcPlugin plugin;
        // The active robot's client and recorder when the tab was built: what it subscribed to.
        private readonly PickPlaceClient client;
        private readonly PickPlaceTaskRecorder recorder;
        private readonly RectTransform root;
        private readonly Button recordButton, cancelButton, previewButton, scopeButton, attemptButton, plannerButton;
        private readonly TMPro.TextMeshProUGUI taskLabel, statusLabel, summaryLabel, hintLabel;
        private readonly Transform solutionsRow, stageList;
        private readonly List<Button> solutionButtons = new();
        private readonly Dictionary<Button, uint> idByButton = new();
        private readonly List<MtcPlugin.StageAttempt> attempts = new();
        private readonly List<StageLine> lines = new();
        private readonly List<Row> rows = new();
        private int attemptIndex = -1;

        public SolutionsTab(MtcPlugin plugin, RectTransform content)
        {
            this.plugin = plugin;
            client = plugin.PickPlace;
            recorder = plugin.Recorder;
            root = content;

            RectTransform frame = Area("Mtc", content);
            UiBuilder.Stretch(frame);
            frame.offsetMin = new Vector2(Padding, Padding);
            frame.offsetMax = new Vector2(-Padding, 0f);

            // The line along the top: what the task is, and what is happening to it.
            RectTransform header = Area("Header", frame);
            header.anchorMin = new Vector2(0f, 1f);
            header.anchorMax = Vector2.one;
            header.pivot = new Vector2(0.5f, 1f);
            header.sizeDelta = new Vector2(0f, HeaderHeight);
            taskLabel = UiBuilder.CreateLabel("Task", header, "No task", 26f);
            // Left and Right, not MidlineLeft and MidlineRight: those centre on the glyphs a text
            // happens to have, and a list of them stands a little higher or lower line by line.
            taskLabel.alignment = TMPro.TextAlignmentOptions.Left;
            taskLabel.fontStyle = TMPro.FontStyles.Bold;
            Span(taskLabel.rectTransform, 0f, 0.40f);
            UiBuilder.FitText(taskLabel);                      // a task carries the name it was given
            statusLabel = UiBuilder.CreateLabel("Status", header, "Idle", 20f);
            statusLabel.alignment = TMPro.TextAlignmentOptions.Right;
            statusLabel.color = StatusColor;
            Span(statusLabel.rectTransform, 0.42f, 1f);
            UiBuilder.FitText(statusLabel, wraps: true);       // object ids and the server's own words
            RectTransform rule = UiBuilder.CreatePanel("Rule", header, IdleRailColor);
            rule.GetComponent<Image>().raycastTarget = false;
            rule.anchorMin = Vector2.zero;
            rule.anchorMax = new Vector2(1f, 0f);
            rule.pivot = new Vector2(0.5f, 0f);
            rule.sizeDelta = new Vector2(0f, 2f);

            // Left: the controls, in the order they are used.
            var controls = UiBuilder.CreateColumn("Controls", frame, 8f);
            var controlsRect = controls.GetComponent<RectTransform>();
            controlsRect.anchorMin = Vector2.zero;
            controlsRect.anchorMax = new Vector2(0f, 1f);
            controlsRect.pivot = new Vector2(0f, 1f);
            controlsRect.offsetMin = Vector2.zero;
            controlsRect.offsetMax = new Vector2(ButtonSize.x, -(HeaderHeight + Gap));
            Transform t = controls.transform;
            recordButton = UiBuilder.CreateButton("Record", t, "Record pick & place", ButtonSize, OnRecord);
            solutionsRow = UiBuilder.CreateColumn("Solutions", t, 6f).transform;
            previewButton = UiBuilder.CreateButton("Preview", t, PreviewText, ButtonSize, OnPreview);
            scopeButton = UiBuilder.CreateButton("Scope", t, WholeSolutionText, ButtonSize, NextScope);
            attemptButton = UiBuilder.CreateButton("Attempt", t, "Attempt: —", ButtonSize, NextAttempt);
            plannerButton = UiBuilder.CreateButton("Planner", t, "", ButtonSize, OpenPlanner);
            // Cancel stands apart, at the foot of the column.
            Area("Spacer", t).gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;
            cancelButton = UiBuilder.CreateButton("Cancel", t, "Cancel", ButtonSize, () => _ = client?.CancelAsync());

            // Right: the selected solution in a line, and the stages under it.
            RectTransform stages = Area("Stages", frame);
            UiBuilder.Stretch(stages);
            stages.offsetMin = new Vector2(ButtonSize.x + ColumnGap, 0f);
            stages.offsetMax = new Vector2(0f, -(HeaderHeight + Gap));
            summaryLabel = UiBuilder.CreateLabel("Summary", stages, "", 18f);
            summaryLabel.alignment = TMPro.TextAlignmentOptions.Left;
            summaryLabel.color = QuietTextColor;
            summaryLabel.rectTransform.anchorMin = new Vector2(0f, 1f);
            summaryLabel.rectTransform.anchorMax = Vector2.one;
            summaryLabel.rectTransform.pivot = new Vector2(0.5f, 1f);
            summaryLabel.rectTransform.sizeDelta = new Vector2(0f, SummaryHeight);
            UiBuilder.FitText(summaryLabel);

            var list = UiBuilder.CreateColumn("List", stages, RowSpacing);
            list.childAlignment = TextAnchor.UpperLeft;
            // The lines share the list's height: drawn smaller when there are many, never over its edge.
            list.childControlWidth = list.childControlHeight = true;
            list.gameObject.AddComponent<RectMask2D>();
            var listRect = list.GetComponent<RectTransform>();
            UiBuilder.Stretch(listRect);
            listRect.offsetMax = new Vector2(0f, -(SummaryHeight + 4f));
            listRect.GetComponent<Image>().raycastTarget = false;
            stageList = list.transform;

            hintLabel = UiBuilder.CreateLabel("Hint", stages, HintText, 20f);
            hintLabel.alignment = TMPro.TextAlignmentOptions.TopLeft;
            hintLabel.enableWordWrapping = true;
            hintLabel.color = QuietTextColor;
            UiBuilder.Stretch(hintLabel.rectTransform);

            controlsArea = controls.gameObject;
            stagesArea = stages.gameObject;
            Erupt.Robot.RobotInstance robot = plugin.Context?.Robots?.Active;
            if (robot != null && robot.Ros != null) planners = new PlannerParamsClient(robot);
            RectTransform pageArea = Area("PlannerPage", frame);
            UiBuilder.Stretch(pageArea);
            pageArea.offsetMax = new Vector2(0f, -(HeaderHeight + Gap));
            page = PlannerParametersPage.Create(pageArea, BuildPlannerChoice, OnParameterChanged, ResetParameters, ClosePlanner);

            Subscribe();
            RefreshAll();
        }

        // --- the next task's planner -------------------------------------------------------

        // The pick-and-place server plans with OMPL.
        private const string Pipeline = "ompl";
        /// <summary>Shown for "default": there is no name to set parameters under.</summary>
        public const string PickPlannerText = "Pick a planner to change its parameters. Approach, lift, lower and retreat move in straight lines and do not use it.";

        private readonly GameObject controlsArea, stagesArea;
        private readonly PlannerParamsClient planners;
        private readonly PlannerParametersPage page;
        private string[] plannerIds = Array.Empty<string>();
        private bool disposed;

        /// <summary>The page with the next task's planner and its parameters.</summary>
        public PlannerParametersPage PlannerPage => page;
        public Button PlannerButton => plannerButton;

        private void BuildPlannerChoice(Transform parent) =>
            UiBuilder.CreateButton("PlannerChoice", parent, PlannerText, ButtonSize, NextPlanner);

        private string PlannerText => $"Planner: {(string.IsNullOrEmpty(client?.PlannerId) ? "default" : client.PlannerId)}";

        private void OpenPlanner()
        {
            controlsArea.SetActive(false);
            stagesArea.SetActive(false);
            page.Open();
            ReadParameters();
            planners.ListPlanners(Pipeline, ids => { if (!disposed) plannerIds = ids; });
        }

        private void ClosePlanner()
        {
            page.Close();
            controlsArea.SetActive(true);
            stagesArea.SetActive(true);
            RefreshPlanner();
        }

        // default -> each listed planner -> default
        private void NextPlanner()
        {
            int next = Array.IndexOf(plannerIds, client.PlannerId) + 1;
            client.SetPlanner(next < plannerIds.Length ? plannerIds[next] : "");
            ReadParameters();
        }

        private void ReadParameters()
        {
            string planner = client.PlannerId;
            if (planner.Length == 0) { page.Show(Array.Empty<PlannerParamMsg>(), PickPlannerText); return; }
            page.Show(Array.Empty<PlannerParamMsg>(), $"Asking MoveIt about {planner}...");
            planners.Describe(Pipeline, planner, (list, why) =>
            {
                if (disposed || client == null || client.PlannerId != planner) return;
                // The MoveIt tab's changes are move_group's; a task starts from the configured values.
                foreach (PlannerParamMsg p in list)
                    p.value = client.PlannerParams.TryGetValue(p.name, out string chosen) ? chosen : p.default_value;
                page.Show(list, why);
            });
        }

        private void OnParameterChanged(string name, string value) => client.PlannerParams[name] = value;

        private void ResetParameters()
        {
            client.PlannerParams.Clear();
            ReadParameters();
        }

        private void RefreshPlanner()
        {
            bool attemptHasThePlace = solutionButtons.Count > 0 && plugin.PreviewStageId != null;
            attemptButton.gameObject.SetActive(solutionButtons.Count == 0 || attemptHasThePlace);
            plannerButton.gameObject.SetActive(!attemptHasThePlace);
            UiBuilder.SetButtonText(plannerButton, PlannerText);
            UiBuilder.SetInteractable(plannerButton, planners != null && client != null && Available && !Busy);
        }

        private static RectTransform Area(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go.GetComponent<RectTransform>();
        }

        // Fill the parent's height between two fractions of its width.
        private static void Span(RectTransform rect, float from, float to)
        {
            rect.anchorMin = new Vector2(from, 0f);
            rect.anchorMax = new Vector2(to, 1f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        /// <summary>The texts of the preview button, and of the scope button while the scope is the whole solution.</summary>
        public const string PreviewText = "Preview", StopPreviewText = "Stop preview", WholeSolutionText = "Plays: whole solution";

        public RectTransform Root => root;
        /// <summary>
        /// The buttons the user can press right now, which is what Part 8 counts: a greyed-out
        /// button offers nothing (the tier 2 menu counts the same way).
        /// </summary>
        public int InteractiveElementCount =>
            root == null ? 0 : root.GetComponentsInChildren<Selectable>(false).Count(s => s.interactable);
        public IReadOnlyList<Button> SolutionButtons => solutionButtons;
        /// <summary>Plays the selected solution, or the stage of it the scope names; stops the preview while one plays.</summary>
        public Button PreviewButton => previewButton;
        public Button ScopeButton => scopeButton;
        public Button AttemptButton => attemptButton;
        public string StatusText => statusLabel.text;
        /// <summary>The line above the stage list: the selected solution, or that there is none.</summary>
        public string SummaryText => summaryLabel.text;
        /// <summary>The stage list as it is drawn, top to bottom.</summary>
        public IReadOnlyList<StageLine> StageLines => lines;
        /// <summary>Whether the tab says how to get a task, in the place of the stage list.</summary>
        public bool HintShown => hintLabel.gameObject.activeSelf;

        public void Dispose()
        {
            disposed = true;
            var c = client;
            if (c != null)
            {
                c.OnDescriptionChanged -= RefreshTaskAndStages;
                c.OnStatisticsChanged -= OnStatistics;
                c.OnSolutionIdsChanged -= RefreshSolutions;
                c.OnTaskReset -= RefreshAll;
                c.OnStatus -= OnStatus;
                c.OnPhaseChanged -= RefreshBusy;
                c.OnExecutionFeedback -= OnExecutionFeedback;
            }
            plugin.SelectedSolutionChanged -= RefreshSelection;
            plugin.PreviewScopeChanged -= RefreshScope;
            plugin.PreviewStatusChanged -= OnPreviewStatus;
            plugin.PreviewPlayingChanged -= RefreshPreview;
            if (recorder != null) recorder.OnRecordingComplete -= OnRecorded;
        }

        private void Subscribe()
        {
            var c = client;
            if (c != null)
            {
                c.OnDescriptionChanged += RefreshTaskAndStages;
                c.OnStatisticsChanged += OnStatistics;
                c.OnSolutionIdsChanged += RefreshSolutions;
                c.OnTaskReset += RefreshAll;
                c.OnStatus += OnStatus;
                c.OnPhaseChanged += RefreshBusy;
                c.OnExecutionFeedback += OnExecutionFeedback;
            }
            plugin.SelectedSolutionChanged += RefreshSelection;
            plugin.PreviewScopeChanged += RefreshScope;
            plugin.PreviewStatusChanged += OnPreviewStatus;
            plugin.PreviewPlayingChanged += RefreshPreview;
            if (recorder != null) recorder.OnRecordingComplete += OnRecorded;
        }

        // --- record = plan ---------------------------------------------------------------

        private void OnRecord()
        {
            if (recorder == null) return;
            if (!Available && !recorder.IsRecording) { statusLabel.text = UnavailableText; return; }
            if (!recorder.IsRecording) { recorder.StartRecording(); statusLabel.text = "Grab and place the object..."; }
            else { recorder.StopRecording(); if (!Busy) statusLabel.text = "Idle"; }
            RefreshRecord();
        }

        private void OnRecorded(string objectId)
        {
            if (!Busy) statusLabel.text = $"Sent: {objectId}";
            RefreshRecord();
        }

        private bool Busy => client != null && client.Busy;

        // False while this robot's ROS side offers no pick-and-place action.
        private bool Available => client != null && client.Available;

        private void RefreshRecord()
        {
            bool recording = recorder != null && recorder.IsRecording;
            // One task at a time: a goal sent while the server is busy is rejected, so no new plan until this one ends.
            // A recording in progress can always be stopped, even if the server has gone away meanwhile.
            UiBuilder.SetInteractable(recordButton, recorder != null && !Busy && (Available || recording));
            UiBuilder.SetButtonText(recordButton,
                recorder == null ? "No recorder" :
                Busy ? "Busy..." :
                recording ? "Stop recording" :
                !Available ? "Record (not available)" : "Record pick & place");
            if (!Available && !Busy && !recording) statusLabel.text = UnavailableText;
            RefreshPlanner();
            // The server may come and go after the tab was built.
            RefreshHint();
        }

        private void RefreshBusy()
        {
            RefreshRecord();
            UiBuilder.SetInteractable(cancelButton, Busy);
            UiBuilder.SetButtonText(cancelButton,
                client?.Phase == PickPlacePhase.Planning ? "Cancel planning" :
                client?.Phase == PickPlacePhase.Executing ? "Cancel execution" : "Cancel");
            RefreshStages();
            RefreshAttempts();
            RefreshPreview();
        }

        // --- task / stages ------------------------------------------------------------

        // The client's status line, except that a robot without a pick-and-place action says so
        // in plain words instead of the transport's state.
        private void OnStatus(string status)
        {
            statusLabel.text = !Available && !Busy ? UnavailableText : status;
            RefreshRecord();
        }

        private void OnStatistics() { RefreshStages(); RefreshAttempts(); }

        private void OnExecutionFeedback(RosMessageTypes.EruptInterfaces.ExecuteSolutionFeedback _)
        {
            RefreshStages();
        }

        private void RefreshAll()
        {
            RefreshTask(); RefreshStages(); RefreshSolutions(); RefreshScope(); RefreshBusy();
        }

        // What a preview says takes the status line; when it has no more to say (the preview
        // is over), the line goes back to the task's own status.
        private void OnPreviewStatus()
        {
            if (!string.IsNullOrEmpty(plugin.PreviewStatus)) statusLabel.text = plugin.PreviewStatus;
            else if (recorder == null || !recorder.IsRecording)
                statusLabel.text = !Available && !Busy ? UnavailableText :
                                   string.IsNullOrEmpty(client?.LastStatus) ? "Idle" : client.LastStatus;
        }

        private void RefreshTaskAndStages() { RefreshTask(); RefreshStages(); }

        private void RefreshTask()
        {
            string id = client?.TaskId;
            string name = client?.Description?.stages?.FirstOrDefault(s => s.id == PickPlaceClient.RootStageId)?.name;
            taskLabel.text = string.IsNullOrEmpty(id) ? "No task" : string.IsNullOrEmpty(name) ? $"Task {id}" : name;
        }

        // Feedback reports the step that just finished, so the running one is the next.
        private static int ActiveStep(PickPlaceClient c, int stepCount) =>
            c.LastExecutionFeedback == null ? 0 : (int)Math.Min(c.LastExecutionFeedback.sub_id + 1, (uint)stepCount);

        private void RefreshStages()
        {
            lines.Clear();
            BuildLines();

            int shown = Math.Min(lines.Count, MaxStageRows);
            for (int i = 0; i < shown; i++)
            {
                // A list longer than the tab has room for says how much of it is not drawn.
                bool rest = lines.Count > MaxStageRows && i == shown - 1;
                Draw(RowAt(i), rest ? new StageLine(0, $"+ {lines.Count - shown + 1} more", 0, StageState.Idle) : lines[i], rest);
            }
            for (int i = shown; i < rows.Count; i++)
                if (rows[i].Root.activeSelf) rows[i].Root.SetActive(false);

            summaryLabel.text = Summary(out bool failed);
            summaryLabel.color = failed ? FailedColor : QuietTextColor;
            RefreshHint();
        }

        // With nothing to list, the place of the list says how a task is given; not to a robot
        // that cannot be given one, and not while one is on its way.
        private void RefreshHint()
        {
            bool hint = lines.Count == 0 && summaryLabel.text.Length == 0 && Available && !Busy && string.IsNullOrEmpty(client?.TaskId);
            if (hintLabel.gameObject.activeSelf != hint) hintLabel.gameObject.SetActive(hint);
        }

        // The line above the list. With a solution: which one, how long, what it costs.
        // Without one, that there is none, which is what the counts under it are about.
        private string Summary(out bool failed)
        {
            failed = false;
            var c = client;
            var selected = plugin.SelectedSolution;
            if (selected != null)
            {
                var steps = selected.sub_trajectory ?? Array.Empty<SubTrajectoryMsg>();
                return $"Solution {plugin.SelectedSolutionId}  ·  {steps.Length} {(steps.Length == 1 ? "step" : "steps")}" +
                       $"  ·  cost {steps.Sum(s => s.info.cost):F2}";
            }
            if (plugin.SelectedSolutionId != null) return $"Fetching solution {plugin.SelectedSolutionId}...";
            if (c == null || lines.Count == 0) return "";
            if (c.SolutionIds.Count > 0) return "No solution selected";
            if (c.Phase == PickPlacePhase.Planning) return "No solution yet";
            failed = true;
            return "No solution found";
        }

        // The list, top to bottom. What is on it depends on what there is to say:
        //  - With a solution: the stages it goes through, in order. A container stage is one
        //    line, and its own stages are listed under it only while the robot is in one of
        //    them or the preview is scoped to it. No counts: the solution is there.
        //  - Without one (planning, or planning found nothing): every stage of the task, with
        //    what it solved and what failed, and a container that got nowhere opened down to
        //    the stage that failed.
        // Without a description the steps of the solution stand in for the stages.
        private void BuildLines()
        {
            var c = client;
            var steps = plugin.SelectedSolution?.sub_trajectory;
            bool solved = steps != null && steps.Length > 0;
            StageDescriptionMsg[] stages = c?.Description?.stages;
            if (stages == null || stages.Length == 0)
            {
                if (!solved) return;
                stages = steps.Select(s => s.info.stage_id).Distinct()
                              .Select(id => new StageDescriptionMsg { id = id, parent_id = id, name = $"Stage {id}" }).ToArray();
            }

            var ids = new HashSet<uint>(stages.Select(s => s.id));
            var parentOf = new Dictionary<uint, uint>();
            var children = new Dictionary<uint, List<StageDescriptionMsg>>();
            var roots = new List<StageDescriptionMsg>();
            foreach (var stage in stages)
            {
                // Stage 0 (the Task wrapper) is never published, so the root container's parent is absent.
                if (stage.id == stage.parent_id || !ids.Contains(stage.parent_id)) { roots.Add(stage); continue; }
                parentOf[stage.id] = stage.parent_id;
                if (!children.TryGetValue(stage.parent_id, out var list)) children[stage.parent_id] = list = new List<StageDescriptionMsg>();
                list.Add(stage);
            }
            // The task itself is named at the top of the tab; the list starts with its stages.
            List<StageDescriptionMsg> top = roots.Count == 1 && children.TryGetValue(roots[0].id, out var under) ? under : roots;

            // Whether a stage is another one or is nested under it, however deep.
            bool Within(uint stage, uint ancestor)
            {
                for (int guard = 0; guard <= stages.Length; guard++)
                {
                    if (stage == ancestor) return true;
                    if (!parentOf.TryGetValue(stage, out stage)) return false;
                }
                return false;
            }

            // First and last step of each stage; a container covers the steps of its stages.
            var span = new Dictionary<uint, (int first, int last)>();
            if (solved)
                for (int i = 0; i < steps.Length; i++)
                    for (uint stage = steps[i].info.stage_id, guard = 0; guard <= stages.Length; guard++)
                    {
                        span[stage] = span.TryGetValue(stage, out var known) ? (Math.Min(known.first, i), Math.Max(known.last, i)) : (i, i);
                        if (!parentOf.TryGetValue(stage, out stage)) break;
                    }

            // Execution, as far as the feedback has told: sub_id indexes the solution's steps.
            bool executing = c != null && c.Phase == PickPlacePhase.Executing;
            bool tracking = solved && c != null && c.ExecutingSolutionId == plugin.SelectedSolutionId &&
                            (executing || c.LastExecutionFeedback != null);
            int done = !tracking || c.LastExecutionFeedback == null ? 0 : ActiveStep(c, steps.Length);
            uint? running = !executing ? null :
                            !tracking ? c.LastExecutionFeedback?.stage_id :
                            done < steps.Length ? steps[done].info.stage_id : (uint?)null;
            // The scope is the preview's, and nothing is previewed while the robot moves.
            uint? scope = solved && !executing ? plugin.PreviewStageId : null;

            var statsById = new Dictionary<uint, StageStatisticsMsg>();
            if (!solved && c?.Statistics?.stages != null) foreach (var s in c.Statistics.stages) statsById[s.id] = s;
            int Solved(uint id) => statsById.TryGetValue(id, out var s) ? s.solved?.Length ?? 0 : 0;
            // num_failed counts the failures when the ids themselves are not sent.
            int Failed(uint id) => statsById.TryGetValue(id, out var s) ? (int)Math.Max(s.num_failed, (uint)(s.failed?.Length ?? 0)) : 0;
            bool FailedBelow(uint id) => children.TryGetValue(id, out var kids) && kids.Any(k => Failed(k.id) > 0 || FailedBelow(k.id));

            bool Open(StageDescriptionMsg stage)
            {
                if (!children.TryGetValue(stage.id, out var kids)) return false;
                if (!solved) return Solved(stage.id) == 0 && FailedBelow(stage.id);
                if (!kids.Any(k => span.ContainsKey(k.id))) return false;
                if (running is uint r) return r != stage.id && Within(r, stage.id);
                return scope is uint p && Within(p, stage.id);
            }

            void Add(StageDescriptionMsg stage, int depth)
            {
                if (solved && !span.ContainsKey(stage.id)) return;      // no part of this solution
                bool open = Open(stage);
                if (!solved)
                {
                    int found = Solved(stage.id), failed = Failed(stage.id);
                    lines.Add(new StageLine(stage.id, stage.name, depth,
                        found == 0 && failed > 0 ? StageState.Blocked : StageState.Idle, found, failed));
                }
                else
                {
                    StageState state =
                        running is uint r && Within(r, stage.id) ? (open ? StageState.RunningInside : StageState.Running) :
                        tracking && span[stage.id].last < done ? StageState.Done :
                        scope is uint p && Within(stage.id, p) ? StageState.InScope : StageState.Idle;
                    // A container that stays closed stands for several steps, and says how many.
                    int inside = !open && children.ContainsKey(stage.id) ? span[stage.id].last - span[stage.id].first + 1 : 0;
                    lines.Add(new StageLine(stage.id, stage.name, depth, state, steps: inside > 1 ? inside : 0));
                }
                if (open) foreach (var child in children[stage.id]) Add(child, depth + 1);
            }

            foreach (var stage in top) Add(stage, 0);
        }

        private Row RowAt(int index)
        {
            while (rows.Count <= index)
            {
                var row = new Row();
                RectTransform rect = UiBuilder.CreatePanel("Stage", stageList, Color.clear);
                row.Root = rect.gameObject;
                row.Plate = rect.GetComponent<Image>();
                row.Plate.raycastTarget = false;
                var element = rect.gameObject.AddComponent<LayoutElement>();
                element.minHeight = SmallestRowHeight;
                element.preferredHeight = RowHeight;

                RectTransform rail = UiBuilder.CreatePanel("Rail", rect, IdleRailColor);
                rail.anchorMin = Vector2.zero;
                rail.anchorMax = new Vector2(0f, 1f);
                rail.pivot = new Vector2(0f, 0.5f);
                rail.sizeDelta = new Vector2(RailWidth, 0f);
                row.Rail = rail.GetComponent<Image>();
                row.Rail.raycastTarget = false;

                row.Name = UiBuilder.CreateLabel("Name", rect, "", 20f);
                row.Name.alignment = TMPro.TextAlignmentOptions.Left;
                row.Name.raycastTarget = false;
                row.Name.richText = false;                       // a stage's name is the server's, shown as it is
                UiBuilder.Stretch(row.Name.rectTransform);
                UiBuilder.FitText(row.Name);

                row.Note = UiBuilder.CreateLabel("Note", rect, "", 16f);
                row.Note.alignment = TMPro.TextAlignmentOptions.Right;
                row.Note.raycastTarget = false;
                row.Note.color = QuietTextColor;
                row.Note.rectTransform.anchorMin = new Vector2(1f, 0f);
                row.Note.rectTransform.anchorMax = Vector2.one;
                row.Note.rectTransform.pivot = new Vector2(1f, 0.5f);
                row.Note.rectTransform.sizeDelta = new Vector2(NoteWidth, 0f);
                row.Note.rectTransform.anchoredPosition = new Vector2(-8f, 0f);
                UiBuilder.FitText(row.Note);
                rows.Add(row);
            }
            return rows[index];
        }

        private static void Draw(Row row, StageLine line, bool quiet = false)
        {
            if (!row.Root.activeSelf) row.Root.SetActive(true);
            bool running = line.State == StageState.Running;
            row.Plate.color = running ? SelectedColor : line.State == StageState.InScope ? ScopePlateColor : Color.clear;
            row.Rail.color =
                running || line.State == StageState.RunningInside ? RunningColor :
                line.State == StageState.Done ? DoneColor :
                line.State == StageState.InScope ? ScopeColor :
                line.State == StageState.Blocked ? FailedColor : IdleRailColor;
            row.Rail.enabled = !quiet;

            row.Name.text = line.Name;
            row.Name.fontStyle = running ? TMPro.FontStyles.Bold : TMPro.FontStyles.Normal;
            row.Name.color =
                quiet || line.State == StageState.Done ? QuietTextColor :
                line.State == StageState.Blocked ? FailedColor : TextColor;

            // The failures stand out, because that is the number looked for when no solution comes.
            string note = line.Failed > 0
                ? (line.Solved > 0 ? $"{line.Solved} solved  " : "") + $"{FailedMark}{line.Failed} failed{MarkEnd}"
                : line.Note;
            row.Note.text = note;
            var offsetMin = new Vector2(NameInset + line.Depth * IndentStep, 0f);
            var offsetMax = new Vector2(note.Length == 0 ? -8f : -(NoteWidth + 16f), 0f);
            if (row.Name.rectTransform.offsetMin != offsetMin) row.Name.rectTransform.offsetMin = offsetMin;
            if (row.Name.rectTransform.offsetMax != offsetMax) row.Name.rectTransform.offsetMax = offsetMax;
        }

        // --- solutions ----------------------------------------------------------------

        private void RefreshSolutions()
        {
            foreach (var b in solutionButtons) if (b != null) UnityEngine.Object.Destroy(b.gameObject);
            solutionButtons.Clear();
            idByButton.Clear();

            var ids = client?.SolutionIds ?? Array.Empty<uint>();
            int rank = 1;
            foreach (uint id in ids.Take(MaxSolutionButtons))
            {
                uint captured = id;
                var button = UiBuilder.CreateButton($"Solution{rank}", solutionsRow, $"#{rank}  solution {id}", ButtonSize,
                    () => plugin.SelectSolution(captured));
                solutionButtons.Add(button);
                idByButton[button] = id;
                rank++;
            }
            RefreshSelection();
            RefreshPlanner();
        }

        private void RefreshSelection()
        {
            uint? selected = plugin.SelectedSolutionId;
            foreach (var (button, id) in idByButton.Select(kv => (kv.Key, kv.Value)))
            {
                var image = button.GetComponent<Image>();
                if (image != null) image.color = id == selected ? SelectedColor : IdleColor;
            }
            RefreshStages();
            RefreshPreview();
        }

        // --- preview ------------------------------------------------------------------

        // The same button starts the preview and, while one plays, stops it.
        private void OnPreview()
        {
            if (plugin.IsPreviewing) plugin.StopPreview(plugin.ActiveSession?.Robot);
            else plugin.PreviewSelected();
        }

        private void RefreshPreview()
        {
            // A preview is also stopped when the scene goes, after the panel has gone.
            if (previewButton == null) return;
            bool playing = plugin.IsPreviewing;
            UiBuilder.SetButtonText(previewButton, playing ? StopPreviewText : PreviewText);
            UiBuilder.SetInteractable(previewButton, playing || plugin.CanPreviewSelected);
            var image = previewButton.GetComponent<Image>();
            if (image != null) image.color = playing ? SelectedColor : IdleColor;
        }

        // --- preview scope and stage attempts ---------------------------------------------

        /// <summary>Cycle what the preview plays: the whole solution, then each stage with steps in it.</summary>
        private void NextScope()
        {
            List<uint> stages = ScopeChoices();
            if (stages.Count == 0) { plugin.SetPreviewStage(null); return; }
            int index = plugin.PreviewStageId is uint current ? stages.IndexOf(current) : -1;
            index = index + 1 >= stages.Count ? -1 : index + 1;
            plugin.SetPreviewStage(index < 0 ? null : stages[index]);
        }

        // The stages the scope goes through. One that holds every step (the task's own
        // container) is the whole solution under another name, and would only cost a press.
        private List<uint> ScopeChoices()
        {
            int count = plugin.SelectedSolution?.sub_trajectory?.Length ?? 0;
            return plugin.PreviewableStages
                .Where(id => !(plugin.TryGetStageSteps(id, out int first, out int last) && first == 0 && last == count - 1))
                .ToList();
        }

        private void RefreshScope()
        {
            var c = client;
            // Which steps that is, the list shows: the stages the preview plays are marked there.
            string text = plugin.PreviewStageId is uint stage
                ? $"Plays: {c?.StageName(stage) ?? $"stage {stage}"}"
                : WholeSolutionText;
            UiBuilder.SetButtonText(scopeButton, text);
            UiBuilder.SetInteractable(scopeButton, plugin.PreviewStageId != null || ScopeChoices().Count > 0);
            RefreshStages();
            RefreshAttempts();
        }

        /// <summary>Cycle through the scoped stage's partial / failed attempts; each one is previewed as it comes up.</summary>
        private void NextAttempt()
        {
            if (attempts.Count == 0) return;
            attemptIndex = (attemptIndex + 1) % attempts.Count;
            var attempt = attempts[attemptIndex];
            RefreshAttemptText();
            plugin.PreviewStageSolution(attempt.Id, attempt.Failed);
        }

        // The attempts of the scoped stage (the task's root stage when the scope is the whole
        // solution, so its failed complete attempts can be read). Reset when the list changes.
        private void RefreshAttempts()
        {
            var fresh = plugin.AttemptsOf(plugin.PreviewStageId ?? PickPlaceClient.RootStageId);
            if (fresh.Count != attempts.Count || fresh.Where((a, i) => a.Id != attempts[i].Id || a.Failed != attempts[i].Failed).Any())
            {
                attempts.Clear();
                attempts.AddRange(fresh);
                attemptIndex = -1;
            }
            RefreshAttemptText();
            UiBuilder.SetInteractable(attemptButton, attempts.Count > 0 && client?.Phase != PickPlacePhase.Executing);
            RefreshPlanner();
        }

        private void RefreshAttemptText()
        {
            string text = attempts.Count == 0 ? "Attempt: —" :
                attemptIndex < 0 ? $"Attempt: {attempts.Count} to preview" :
                attempts[attemptIndex].Failed ? $"Attempt: #{attempts[attemptIndex].Id} failed ({attemptIndex + 1}/{attempts.Count})"
                                              : $"Attempt: #{attempts[attemptIndex].Id} partial ({attemptIndex + 1}/{attempts.Count})";
            UiBuilder.SetButtonText(attemptButton, text);
        }
    }
}
