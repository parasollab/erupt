using System;
using System.Collections.Generic;
using UnityEngine;
using RosMessageTypes.EruptInterfaces;
using Erupt.Environment;
using Erupt.Interaction;
using Erupt.Robot;
using Erupt.Ui;

namespace Erupt.Plugins.Grasp
{
    /// <summary>
    /// Grasps for the objects in the scene. With an object selected, <b>Grasps</b> on its menu
    /// asks the active robot's ROS side for candidate grasps of it with the robot's gripper
    /// (made by GraspGenX there, see the package's documentation). The grasps are shown around
    /// the object; the slider on the menu, or pointing at one, chooses a grasp, and
    /// <b>Reach Grasp</b> puts the robot in the scene in the joint pose that reaches it.
    /// </summary>
    /// <remarks>
    /// A generated grasp is a proposal (Guidelines P4): it is shown, and nothing moves until the
    /// user chooses one and asks. Reaching a grasp poses the robot in the scene, as a drag of
    /// its end effector does, and is undoable; nothing is planned and nothing is sent to the
    /// real robot. Set Goal, Plan and Execute are what they were.
    ///
    /// Which grasps the arm can reach, and the joint pose for each, are the ROS side's answer
    /// (MoveIt's inverse kinematics and collision check): the app keeps no model of its own.
    ///
    /// The grasps hold for the object and the robot's base where they were when the grasps
    /// were made. They go away when the selection is cleared or another object is selected,
    /// when the object is moved, resized or removed, when the robot's base is moved, and when
    /// new ones are asked for. They stay while a part of a robot or a plan is selected, so that
    /// a grasp can be made the goal and planned to, and another tried. There is no mode to leave.
    ///
    /// Any number of robots: one session per robot, on the robot's own bus. The verb is on an
    /// object's menu while the active robot's ROS side runs a grasp generator, so a scene
    /// without one shows no button that cannot work.
    /// </remarks>
    public class GraspPlugin : EruptPluginBehaviour
    {
        public const string PluginId = "grasp";
        public const string TabId = "grasps";
        public const string GraspsVerb = "grasps";
        public const string ReachVerb = "reach-grasp";
        public const string IndexVerb = "grasp-index";
        public const int FewestGrasps = 1, MostGrasps = 100;
        public const float HighestMinimumScore = 0.9f;

        [Tooltip("How many grasps are asked for. Set on the Grasps tab while the app runs.")]
        [SerializeField, Range(FewestGrasps, MostGrasps)] private int numberOfGrasps = 20;
        [Tooltip("Grasps the generator scores below this (0 to 1) are left out. 0 keeps the best, whatever their score.")]
        [SerializeField, Range(0f, HighestMinimumScore)] private float minimumScore;
        [Tooltip("Show the grasps the arm cannot reach as well, in grey.")]
        [SerializeField] private bool showUnreachable = true;
        [Tooltip("How long an answer is waited for (seconds). Generating and checking 100 grasps can take a while.")]
        [SerializeField, Min(1f)] private float requestTimeoutSeconds = 60f;
        [Tooltip("A robot's grasp generator counts as running for this long after its last status message (seconds).")]
        [SerializeField, Min(1.5f)] private float statusTimeoutSeconds = 5f;

        private RobotSessions<GraspSession> sessions;
        private ActiveRobotTab tab;
        private GraspsTab tabContent;
        private GraspSet current;
        private GraspSetWidget widget;
        private GraspSession generatingFor;
        private string result = "";

        /// <summary>The clock the plugin times answers and status messages by. Tests put their own in.</summary>
        public Func<float> Clock = () => Time.unscaledTime;
        internal float Now => Clock();

        public override string Id => PluginId;
        public override string DisplayName => "Grasps";

        /// <summary>Raised when something the tab shows has changed.</summary>
        public event Action StateChanged;

        /// <summary>Every robot's session, in registration order; null before registration.</summary>
        public RobotSessions<GraspSession> Sessions => sessions;
        public GraspSession SessionFor(RobotInstance robot) => sessions?.For(robot);

        /// <summary>The grasps on show; null when there are none.</summary>
        public GraspSet Current => current;
        /// <summary>What shows them; null when there are none.</summary>
        public GraspSetWidget Widget => widget;
        /// <summary>The tab's content, once built by a real tier UI.</summary>
        public GraspsTab Tab => tabContent;

        public float RequestTimeoutSeconds => requestTimeoutSeconds;
        public float StatusTimeoutSeconds => statusTimeoutSeconds;

        public int NumberOfGrasps
        {
            get => numberOfGrasps;
            set => numberOfGrasps = Mathf.Clamp(value, FewestGrasps, MostGrasps);
        }

        public float MinimumScore
        {
            get => minimumScore;
            set => minimumScore = Mathf.Clamp(value, 0f, HighestMinimumScore);
        }

        public bool ShowUnreachable
        {
            get => showUnreachable;
            set => showUnreachable = value;
        }

        // ------------------------------------------------------------------ registration

        protected override void OnRegister(IEruptContext context)
        {
            // A robot without a bus cannot ask its ROS side for anything: no session, and the verb says so.
            sessions = new RobotSessions<GraspSession>(context.Robots,
                robot => robot.Ros != null ? new GraspSession(this, robot) : null);
            sessions.Removing += OnSessionRemoving;

            if (context.Selection != null) context.Selection.SelectionChanged += OnSelectionChanged;
            if (context.Router != null) context.Router.Select += OnPointerSelect;

            IUiHost ui = context.Ui;
            if (ui == null) return;

            // In the order the user works: ask, choose, reach.
            ui.RegisterVerb(SelectionKind.Obstacle, GraspsVerb, "Grasps", GenerateFor, Id);
            // A share of the way through the set, because the set's size is not known here.
            ui.Verbs?.RegisterSlider(SelectionKind.Obstacle, IndexVerb, "Grasp",
                new VerbSlider(0f, 1f, () => ChosenShare, share => ChooseShare(share), 0f, DescribeShare), Id);
            ui.RegisterVerb(SelectionKind.Obstacle, ReachVerb, "Reach Grasp", ReachChosen, Id);
            if (ui.Verbs != null)
            {
                ui.Verbs.ShowWhen(SelectionKind.Obstacle, GraspsVerb, OffersGrasps);
                ui.Verbs.ShowWhen(SelectionKind.Obstacle, ReachVerb, HasGraspsOf);
                ui.Verbs.ShowWhen(SelectionKind.Obstacle, IndexVerb, target => HasGraspsOf(target) && current.Count > 1);
            }

            tab = new ActiveRobotTab(ui, context.Robots, TabId, DisplayName, BuildTab);
            if (tab.Tab != null) tab.Tab.Order = 25;   // after MoveIt (10) and MTC (20)
        }

        protected override void OnUnregister(IEruptContext context)
        {
            Clear();
            if (context?.Selection != null) context.Selection.SelectionChanged -= OnSelectionChanged;
            if (context?.Router != null) context.Router.Select -= OnPointerSelect;
            if (sessions != null) sessions.Removing -= OnSessionRemoving;
            sessions?.Dispose();
            sessions = null;
            generatingFor = null;
            tabContent?.Dispose();
            tabContent = null;
            tab?.Dispose();
            tab = null;
            context?.Ui?.RemoveTab(TabId);
        }

        private void BuildTab(RectTransform content)
        {
            tabContent?.Dispose();
            tabContent = content != null ? new GraspsTab(this, content) : null;
        }

        private void Update() => Tick();

        /// <summary>One step of the plugin's clockwork: answers that did not come, grasps that no longer hold.</summary>
        public void Tick()
        {
            if (sessions == null) return;
            foreach (GraspSession session in sessions) session.Tick();
            if (current != null && current.IsStale()) Clear();
            if (widget != null) widget.RobotIsThere = RobotIsAtChosenGrasp();
        }

        // The robot's end-effector link stands where the chosen grasp puts it (it was reached,
        // or dragged there).
        private bool RobotIsAtChosenGrasp()
        {
            GraspCandidate grasp = current?.Chosen;
            RobotInstance robot = current?.Robot;
            if (grasp == null || robot == null || robot.Model == null || robot.Profile == null) return false;
            if (!robot.Model.TryFindLinkTransform(robot.Profile.endEffectorLink, out Transform link) || link == null) return false;
            return (link.position - grasp.Link.position).sqrMagnitude < 0.003f * 0.003f
                && Quaternion.Angle(link.rotation, grasp.Link.rotation) < 1.5f;
        }

        // ------------------------------------------------------------------ what the menu asks

        private RobotInstance RobotFor(ISelectable target) => sessions?.RobotOf(target);

        internal string NameFor(RobotInstance robot)
        {
            if (robot == null) return "The robot";
            return Context?.Robots != null && Context.Robots.All.Count > 1 ? $"Robot '{robot.Id}'" : "The robot";
        }

        // The verb is offered while the robot it would ask has a gripper and a grasp generator.
        private bool OffersGrasps(ISelectable target)
        {
            GraspSession session = sessions?.For(target);
            return session != null && session.HasGripper && session.GeneratorPresent;
        }

        private bool HasGraspsOf(ISelectable target) =>
            current != null && target != null && target.GameObject == current.Object;

        /// <summary>Ask for grasps of an object, for the robot that owns it or else the active robot.</summary>
        public void GenerateFor(ISelectable target)
        {
            GameObject go = target?.GameObject;
            if (go == null)
            {
                Refuse(RefusalCode.NothingSelected, "Select an object to grasp first.", null);
                return;
            }
            RobotInstance robot = RobotFor(target);
            GraspSession session = sessions?.For(robot);
            if (session == null)
            {
                Refuse(RefusalCode.PlannerUnavailable,
                       robot == null ? "There is no robot to grasp with." : $"{NameFor(robot)} is not connected to ROS.", go.transform);
                return;
            }
            string notReady = session.WhyNotReady();
            if (notReady != null)
            {
                Refuse(RefusalCode.PlannerUnavailable, notReady, go.transform);
                return;
            }
            EnvironmentObject known = go.GetComponentInParent<EnvironmentObject>();
            if (known == null || string.IsNullOrEmpty(known.Id))
            {
                Refuse(RefusalCode.VerbUnavailable, $"'{target.DisplayName}' is not an object of the planning scene.", go.transform);
                return;
            }

            // New grasps replace the ones on show, and an answer still on its way for another robot.
            Clear();
            if (generatingFor != null && generatingFor != session) generatingFor.Cancel();
            generatingFor = session;
            result = $"Asking for {numberOfGrasps} grasps of '{target.DisplayName}'…";
            string displayName = target.DisplayName;
            session.Request(known.Id, numberOfGrasps, minimumScore,
                            response => OnAnswer(session, go, known.Id, displayName, response));
            NotifyChanged();
        }

        private void OnAnswer(GraspSession session, GameObject target, string objectId, string displayName,
                              GenerateGraspsResponse response)
        {
            if (generatingFor == session) generatingFor = null;
            // The object the grasps are for went away, or the user turned to something else meanwhile.
            if (target == null || (Context?.Selection != null && TurnedAwayFrom(target, Context.Selection.Current)))
            {
                result = "";
                NotifyChanged();
                return;
            }

            if (response == null)
            {
                Fail(RefusalCode.PlanFailed, $"The grasp generator of {LowerFirst(NameFor(session.Robot))} did not answer.", target);
                return;
            }
            if (!response.success)
            {
                Fail(RefusalCode.PlanFailed, Sentence(string.IsNullOrEmpty(response.message) ? "No grasps could be generated" : response.message), target);
                return;
            }
            GraspMsg[] received = response.grasps ?? Array.Empty<GraspMsg>();
            if (received.Length == 0)
            {
                Fail(RefusalCode.PlanFailed, $"No grasps were found for '{displayName}'.", target);
                return;
            }

            RobotInstance robot = session.Robot;
            var set = new GraspSet
            {
                Robot = robot, Object = target, ObjectId = objectId, Gripper = response.gripper ?? "",
                Width = response.gripper_width, Depth = response.gripper_depth,
                ObjectPosition = target.transform.position, ObjectRotation = target.transform.rotation,
                ObjectScale = target.transform.lossyScale
            };
            string firstReason = null;
            foreach (GraspMsg grasp in received)
            {
                if (grasp == null) continue;
                if (!grasp.reachable)
                {
                    firstReason ??= grasp.reason;
                    if (!showUnreachable) continue;
                }
                set.Grasps.Add(Candidate(grasp, robot));
            }
            if (set.Count == 0)
            {
                Fail(RefusalCode.OutOfReach,
                     $"None of the {received.Length} grasps of '{displayName}' can be reached" +
                     (string.IsNullOrEmpty(firstReason) ? "." : $": {LowerFirst(firstReason)}."), target);
                return;
            }

            current = set;
            // The ROS side sends the reachable ones first, best first: the first is the one to offer.
            current.ChosenIndex = 0;
            widget = new GraspSetWidget(current);
            Context?.Ui?.RegisterWidget(widget);
            int reachable = set.ReachableCount;
            result = $"{received.Length} grasps of '{displayName}', {reachable} reachable";
            Context?.Ui?.Verbs?.Refresh();
            NotifyChanged();
        }

        private static GraspCandidate Candidate(GraspMsg grasp, RobotInstance robot)
        {
            string[] names = grasp.ik_solution?.name ?? Array.Empty<string>();
            double[] positions = grasp.ik_solution?.position ?? Array.Empty<double>();
            int count = Mathf.Min(names.Length, positions.Length);
            var joints = new string[count];
            var values = new double[count];
            for (int i = 0; i < count; i++)
            {
                joints[i] = robot.Names.ToLocal(names[i]);
                values[i] = positions[i];
            }
            return new GraspCandidate
            {
                Grasp = GraspPoses.ToWorld(grasp.pose, robot.PlanningFrame),
                Link = GraspPoses.LinkToWorld(grasp.link_pose, robot.PlanningFrame),
                Score = grasp.score,
                Reachable = grasp.reachable && count > 0,
                Reason = grasp.reason ?? "",
                Joints = joints,
                Positions = values
            };
        }

        // ------------------------------------------------------------------ choosing

        /// <summary>Choose one of the grasps on show. False when there is no such grasp.</summary>
        public bool Choose(int index)
        {
            if (current == null || index < 0 || index >= current.Count) return false;
            if (index == current.ChosenIndex) return true;
            current.ChosenIndex = index;
            widget?.ShowChosen();
            NotifyChanged();
            return true;
        }

        /// <summary>Choose the grasp a pointer hit, by the collider it hit. False for anything else.</summary>
        public bool ChooseAt(Collider hit)
        {
            if (widget == null || !widget.TryGetGrasp(hit, out int index)) return false;
            bool chosen = Choose(index);
            // The menu's slider is drawn when the menu is built: have it built again where the choice is now.
            if (chosen) Context?.Ui?.Verbs?.Refresh();
            return chosen;
        }

        private void OnPointerSelect(InteractionIntent intent)
        {
            if (intent.HasHit) ChooseAt(intent.Hit.collider);
        }

        private float ChosenShare => current == null || current.Count < 2 ? 0f : current.ChosenIndex / (float)(current.Count - 1);

        private int IndexAt(float share) =>
            current == null ? 0 : Mathf.Clamp(Mathf.RoundToInt(share * (current.Count - 1)), 0, current.Count - 1);

        // The slider's setter: it must not rebuild the menu under the user's pointer.
        private void ChooseShare(float share) => Choose(IndexAt(share));

        private string DescribeShare(float share)
        {
            if (current == null || current.Count == 0) return "";
            int index = IndexAt(share);
            GraspCandidate grasp = current.Grasps[index];
            return $"{index + 1} of {current.Count} · {grasp.Score:0.00}" + (grasp.Reachable ? "" : " · out of reach");
        }

        // ------------------------------------------------------------------ reaching

        /// <summary>Pose the robot at the chosen grasp of an object (undoable).</summary>
        public void ReachChosen(ISelectable target)
        {
            GameObject go = target?.GameObject;
            if (!HasGraspsOf(target))
            {
                Refuse(RefusalCode.VerbUnavailable, "Ask for grasps of the object first.", go != null ? go.transform : null);
                return;
            }
            GraspCandidate grasp = current.Chosen;
            RobotInstance robot = current.Robot;
            if (grasp == null || robot == null || robot.Model == null)
            {
                Refuse(RefusalCode.VerbUnavailable, "There is no grasp to reach.", go.transform);
                return;
            }
            if (!grasp.Reachable)
            {
                string why = string.IsNullOrEmpty(grasp.Reason) ? "The arm cannot reach this grasp" : grasp.Reason;
                Context?.Router?.ReportRefusal(InteractionRefusal.Refuse(RefusalCode.OutOfReach, Sentence(why), grasp.Grasp.position, go.transform));
                return;
            }

            var joints = new List<string>(grasp.Joints);
            var positions = new List<double>(grasp.Positions);
            // The gripper goes there open: that is how the grasp was checked.
            GripperSpec gripper = robot.Profile != null ? robot.Profile.gripper : null;
            if (gripper != null && gripper.IsSet && !joints.Contains(gripper.driverJoint))
            {
                joints.Add(gripper.driverJoint);
                positions.Add(gripper.open);
            }

            var command = new JointPoseCommand(robot, joints.ToArray(), positions.ToArray(), $"Reach grasp of {target.DisplayName}");
            if (Context?.Undo != null) Context.Undo.Do(command);
            else command.Execute();

            // The robot in the scene keeps its own limits (a margin, say): tell the user when they held it back.
            if (command.Report.AnyClamped)
            {
                ClampedJoint held = command.Report.Clamped[0];
                robot.Model.TryGetJointLink(held.Joint, out Transform link);
                Context?.Router?.ReportRefusal(InteractionRefusal.Refuse(
                    RefusalCode.JointLimit, $"The limits of joint '{held.Joint}' keep the robot short of this grasp.",
                    link != null ? link.position : grasp.Grasp.position, link));
            }
        }

        // ------------------------------------------------------------------ when grasps stop holding

        /// <summary>Take the grasps on show away.</summary>
        public void Clear()
        {
            if (current == null && widget == null) return;
            if (widget != null)
            {
                Context?.Ui?.UnregisterWidget(widget);
                widget.Dispose();
                widget = null;
            }
            current = null;
            Context?.Ui?.Verbs?.Refresh();
            NotifyChanged();
        }

        private void OnSelectionChanged(ISelectable selected)
        {
            if (current != null && TurnedAwayFrom(current.Object, selected)) Clear();
        }

        // Whether a selection means the user is done with an object's grasps: nothing selected,
        // or another object. A part of a robot or a plan does not: reaching a grasp is followed
        // by Set Goal and Plan on the end effector, and when that grasp does not plan the user
        // comes back to the object for the next one.
        private static bool TurnedAwayFrom(GameObject target, ISelectable selected)
        {
            if (selected == null) return true;
            if (selected.GameObject == target) return false;
            return selected.Kind == SelectionKind.Obstacle || selected.Kind == SelectionKind.Manipulable;
        }

        internal void OnBaseMoved(GraspSession session)
        {
            // The joint poses and what was reachable were worked out for the base where it stood.
            if (current != null && current.Robot == session.Robot) Clear();
        }

        private void OnSessionRemoving(RobotInstance robot, GraspSession session)
        {
            if (generatingFor == session) generatingFor = null;
            if (current != null && current.Robot == robot) Clear();
        }

        internal void OnGeneratorChanged(GraspSession session)
        {
            // Whether the verb is on the menu depends on it.
            Context?.Ui?.Verbs?.Refresh();
            NotifyChanged();
        }

        // ------------------------------------------------------------------ what the tab shows

        /// <summary>The active robot's grasp generator, in a sentence.</summary>
        public string GeneratorSummary
        {
            get
            {
                RobotInstance robot = Context?.Robots?.Active;
                GraspSession session = sessions?.For(robot);
                if (robot == null) return "No robot";
                if (session == null) return $"{NameFor(robot)} is not connected to ROS.";
                string notReady = session.WhyNotReady();
                if (notReady != null) return notReady;
                string detail = string.IsNullOrEmpty(session.Status.message) ? "" : $" ({session.Status.message})";
                return $"Gripper: {session.Status.gripper}{detail}";
            }
        }

        /// <summary>What the last request came to.</summary>
        public string ResultSummary => result;

        /// <summary>A request is under way.</summary>
        public bool IsGenerating => generatingFor != null && generatingFor.IsGenerating;

        private void NotifyChanged() => StateChanged?.Invoke();

        // ------------------------------------------------------------------ refusals

        private void Fail(RefusalCode code, string reason, GameObject target)
        {
            result = reason;
            Refuse(code, reason, target != null ? target.transform : null);
            NotifyChanged();
        }

        private void Refuse(RefusalCode code, string reason, Transform subject)
        {
            Vector3 at = subject != null ? subject.position : transform.position;
            if (Context?.Router != null) Context.Router.ReportRefusal(InteractionRefusal.Refuse(code, reason, at, subject));
            else Debug.LogWarning($"[grasp] {reason}", this);
            LastRefusal = reason;
        }

        /// <summary>The reason of the last refusal, for the tab and for tests.</summary>
        public string LastRefusal { get; private set; } = "";

        private static string Sentence(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return text;
            text = char.ToUpperInvariant(text[0]) + text.Substring(1);
            return text.EndsWith(".") || text.EndsWith("!") || text.EndsWith("?") ? text : text + ".";
        }

        private static string LowerFirst(string text)
        {
            text = (text ?? "").Trim().TrimEnd('.');
            return text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text.Substring(1);
        }
    }
}
