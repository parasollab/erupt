using System;
using System.Collections.Generic;
using System.IO;
using RosMessageTypes.Std;
using UnityEngine;
using Erupt.Environment;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Robot;
using Erupt.Ros;

namespace Erupt.Plugins.Correction
{
    /// <summary>
    /// Replays recorded rollouts on a robot of the scene and records the user's corrections of
    /// them (Guidelines Part 5: correcting an existing motion is the first way to teach).
    /// </summary>
    /// <remarks>
    /// <para>The rollouts are the files of the scene's <see cref="RolloutLibrary"/>. One is shown
    /// at a time on the active robot: the arm, the gripper and the objects go where they were
    /// in the recording, and the tool's path is drawn. The "Rollouts" tab steps through them,
    /// plays, pauses and seeks.</para>
    /// <para>A correction is made in the scene with the interactions that are already there.
    /// While the rollout plays, holding the end effector pushes the path: the tool is off its
    /// path by as far as the user has moved their hand since taking hold, with its tilt held,
    /// and eases back to the path when they let go. While it stands still, dragging the end
    /// effector moves the tool and dragging one of the rings around it turns the tool, and the
    /// path blends into that pose and out of it around that moment. Moving an object the robot
    /// leaves alone in the rollout keeps it there for the whole replay; picking it up stops a
    /// playing replay.</para>
    /// <para><b>Save correction</b> writes the recorded and the corrected rollout to a file on
    /// this device and publishes the same text as <c>std_msgs/String</c> on <c>correction</c>
    /// in the robot's ROS namespace.</para>
    /// </remarks>
    // After RobotInteractionController, whose LateUpdate solves the drag: a push replaces that posture.
    [DefaultExecutionOrder(1000)]
    public class CorrectionPlugin : EruptPluginBehaviour
    {
        public const string PluginId = "correction";
        public const string TabId = "rollouts";
        public const float ShortestRecovery = 0.25f;
        public const float LongestRecovery = 4f;

        [Header("Rollouts")]
        [Tooltip("The rollouts this scene offers for correction.")]
        [SerializeField] private RolloutLibrary library;
        [Tooltip("Show the first rollout on the active robot when the scene starts.")]
        [SerializeField] private bool loadFirstRollout = true;
        [Tooltip("Draw the tool's path of the loaded rollout in the scene.")]
        [SerializeField] private bool showPath = true;
        [Tooltip("Show rings around the tool while the replay stands still; dragging one turns the tool.")]
        [SerializeField] private bool showTiltRings = true;
        [Tooltip("Radius of the rings in metres: wide enough to clear the gripper and what it carries.")]
        [SerializeField, Min(0.05f)] private float tiltRingRadius = 0.14f;

        [Header("Corrections")]
        [Tooltip("How long the arm takes to come back to its path after a push, and how long the path takes to reach and leave a pose adjusted while paused, in seconds.")]
        [SerializeField, Range(ShortestRecovery, LongestRecovery)] private float recoverySeconds = CorrectionSession.DefaultRecoverySeconds;
        [Tooltip("A saved correction is published here as std_msgs/String, in the robot's namespace.")]
        [SerializeField] private string correctionTopic = "correction";
        [Tooltip("Folder for saved corrections. Empty = 'corrections' in the app's persistent data folder.")]
        [SerializeField] private string saveFolder = "";

        private RobotSessions<CorrectionSession> sessions;
        private readonly Dictionary<CorrectionSession, RolloutPathWidget> widgets = new();
        private readonly Dictionary<CorrectionSession, PushDrag> drags = new();
        private readonly Dictionary<CorrectionSession, int> pushCounts = new();
        private readonly Dictionary<CorrectionSession, TiltRings> rings = new();
        private readonly Dictionary<CorrectionSession, bool> wasPlaying = new();
        private readonly Dictionary<string, RingDrag> turns = new();
        private InteractionRouter router;
        private readonly Dictionary<int, Rollout> parsed = new();
        private ActiveRobotTab tabHost;
        private RolloutsTab tab;
        private int firstLoadFrame = -1;

        // A drag of the end effector that is being read as a push.
        private sealed class PushDrag
        {
            public Vector3 Origin;
            public DragKind Kind;
        }

        // What a drag of the end effector is: a push of a playing rollout, an adjustment of one
        // that stands still, or neither (it could not be either, and the reason was given once).
        private enum DragKind { None, Push, Adjust }

        // A drag of one of the tilt rings: which way it turns, and the ray it started with.
        private sealed class RingDrag
        {
            public CorrectionSession Session;
            public Vector3 Axis, Center;
            public Ray Start;
            public float Degrees;
        }

        public override string Id => PluginId;
        public override string DisplayName => "Corrections";

        public RolloutLibrary Library
        {
            get => library;
            set
            {
                library = value;
                parsed.Clear();
            }
        }

        public int RolloutCount => library != null ? library.Count : 0;
        public RobotSessions<CorrectionSession> Sessions => sessions;
        /// <summary>The session of the robot the user is working with (the one the tab shows).</summary>
        public CorrectionSession ActiveSession => sessions?.Active;
        public CorrectionSession SessionFor(RobotInstance robot) => sessions?.For(robot);
        public RolloutsTab Tab => tab;
        /// <summary>Seconds the active robot's rollout lasts; 0 when it has none.</summary>
        public float Duration => ActiveSession != null && ActiveSession.HasRollout ? ActiveSession.Tracks.Duration : 0f;
        /// <summary>One line on what the plugin last did or is doing, for the tab.</summary>
        public string Status { get; private set; } = "";
        /// <summary>The file the last correction was saved to; null before the first.</summary>
        public string LastSavedFile { get; private set; }

        /// <summary>Where corrections are saved on this device.</summary>
        public string SaveFolder
        {
            get => string.IsNullOrEmpty(saveFolder) ? Path.Combine(Application.persistentDataPath, "corrections") : saveFolder;
            set => saveFolder = value;
        }

        public float RecoverySeconds
        {
            get => recoverySeconds;
            set
            {
                recoverySeconds = Mathf.Clamp(value, ShortestRecovery, LongestRecovery);
                if (sessions != null)
                    foreach (CorrectionSession session in sessions) session.RecoverySeconds = recoverySeconds;
            }
        }

        /// <summary>A rollout was loaded, the replay moved, a correction was made or saved.</summary>
        public event Action StateChanged;

        // --- registration --------------------------------------------------------------

        protected override void OnRegister(IEruptContext context)
        {
            sessions = new RobotSessions<CorrectionSession>(context.Robots, CreateSession, DisposeSession);
            if (context.Robots != null) context.Robots.ActiveChanged += OnActiveRobotChanged;

            if (context.Ui != null)
            {
                tabHost = new ActiveRobotTab(context.Ui, context.Robots, TabId, "Rollouts", BuildTab);
                if (tabHost.Tab != null) tabHost.Tab.Order = 35;
            }

            router = context.Router;
            if (router != null)
            {
                router.BeginDrag += BeginTurn;
                router.Drag += Turn;
                router.EndDrag += EndTurn;
            }

            Status = RolloutCount > 0 ? "" : "This scene has no rollouts.";
            // The first rollout waits a frame: the scene's objects are registered in their own Start.
            firstLoadFrame = loadFirstRollout ? Time.frameCount + 1 : -1;
        }

        protected override void OnUnregister(IEruptContext context)
        {
            if (context.Robots != null) context.Robots.ActiveChanged -= OnActiveRobotChanged;
            if (router != null)
            {
                router.BeginDrag -= BeginTurn;
                router.Drag -= Turn;
                router.EndDrag -= EndTurn;
                router = null;
            }
            sessions?.Dispose();
            sessions = null;
            drags.Clear();
            turns.Clear();
            tab?.Dispose();
            tab = null;
            tabHost?.Dispose();
            tabHost = null;
            context.Ui?.RemoveTab(TabId);
            firstLoadFrame = -1;
        }

        // A robot without a model gets no session; it is reported once, here.
        private CorrectionSession CreateSession(RobotInstance robot)
        {
            if (robot.Model == null)
            {
                Debug.LogError($"[correction] Robot '{robot.Id}' has no robot model; rollouts cannot be replayed on it.", this);
                return null;
            }

            var session = new CorrectionSession(robot, Context.Undo) { RecoverySeconds = recoverySeconds };
            session.Changed += () => OnSessionChanged(session);
            session.Player.Changed += () => OnPlayerChanged(session);
            session.Refused += ReportRefusal;
            pushCounts[session] = 0;
            if (robot.Ros != null && !string.IsNullOrEmpty(correctionTopic))
                robot.Ros.RegisterPublisher<StringMsg>(correctionTopic);

            if (showTiltRings)
            {
                var tilt = new TiltRings($"tilt-rings-{robot.Id}", robot, tiltRingRadius);
                rings[session] = tilt;
                Context.Ui?.RegisterWidget(tilt);
            }
            if (showPath)
            {
                var widget = new RolloutPathWidget($"rollout-path-{robot.Id}", robot.PlanningFrame);
                widgets[session] = widget;
                Context.Ui?.RegisterWidget(widget);
            }
            return session;
        }

        private void DisposeSession(CorrectionSession session)
        {
            session.Dispose();
            drags.Remove(session);
            pushCounts.Remove(session);
            wasPlaying.Remove(session);
            foreach (string source in new List<string>(turns.Keys))
                if (ReferenceEquals(turns[source].Session, session)) turns.Remove(source);
            if (rings.TryGetValue(session, out TiltRings tilt))
            {
                Context?.Ui?.UnregisterWidget(tilt);
                tilt.Destroy();
                rings.Remove(session);
            }
            if (widgets.TryGetValue(session, out RolloutPathWidget widget))
            {
                Context?.Ui?.UnregisterWidget(widget);
                widget.Destroy();
                widgets.Remove(session);
            }
        }

        private void BuildTab(RectTransform content)
        {
            tab?.Dispose();
            tab = null;
            if (content == null) return;   // headless UI host (tests)
            tab = new RolloutsTab(this, content);
        }

        // --- per frame -----------------------------------------------------------------

        private void Update()
        {
            if (!IsRegistered || sessions == null) return;

            if (firstLoadFrame >= 0 && Time.frameCount >= firstLoadFrame)
            {
                firstLoadFrame = -1;
                if (RolloutCount > 0 && ActiveSession != null && !ActiveSession.HasRollout) Load(0);
            }

            foreach (CorrectionSession session in sessions)
            {
                // The user picking an object up stops the replay before it would take the object back.
                session.PauseIfAnObjectIsTaken();
                session.Player.Tick(Time.deltaTime);
                session.ObserveObjects(Time.unscaledTime);
            }
        }

        // A drag of the end effector of a robot that shows a rollout is a correction of its
        // path. It is read after the interaction controller has moved the arm for the drag (this
        // component runs late), so that the correction has the last word on where the arm is.
        private void LateUpdate()
        {
            if (!IsRegistered || sessions == null) return;

            foreach (CorrectionSession session in sessions)
            {
                RobotInteractionController interaction = session.Robot.Interaction;
                string turning = TurnSourceOf(session);
                if (turning != null)
                {
                    // The ray that holds a ring may pass the end-effector handle too: the ring has it.
                    if (interaction != null) interaction.EndHandleDragBySource(turning);
                    drags.Remove(session);
                }
                else
                {
                    bool dragging = interaction != null && interaction.IsDragging && interaction.Handle != null;
                    if (drags.ContainsKey(session) || (dragging && EndEffectorIsSelected(interaction)))
                        TrackPush(session, dragging, dragging ? interaction.Handle.position : Vector3.zero);
                }

                session.StepLivePush();
                // The corrected path grows under the hand while a push lasts.
                if (session.HasLivePush && widgets.TryGetValue(session, out RolloutPathWidget widget)) widget.Show(session.Tracks);
                PlaceRings(session);
                wasPlaying[session] = session.Player.IsPlaying;
            }
        }

        // The rings are there to turn the tool of a replay that stands still.
        private void PlaceRings(CorrectionSession session)
        {
            if (!rings.TryGetValue(session, out TiltRings tilt)) return;
            bool visible = session.HasRollout && !session.Player.IsPlaying && !session.HasLivePush;
            Transform frame = session.Robot.PlanningFrame;
            tilt.Place(visible, visible ? session.ToolPointWorld : Vector3.zero, frame != null ? frame.rotation : Quaternion.identity);
        }

        private string TurnSourceOf(CorrectionSession session)
        {
            foreach (var turn in turns)
                if (ReferenceEquals(turn.Value.Session, session)) return turn.Key;
            return null;
        }

        /// <summary>
        /// Follow a drag of a robot's end effector as a correction of its rollout: called every
        /// frame while the handle is held, with where the handle is, and once with
        /// <paramref name="dragging"/> false when it is let go. On a rollout that plays it is a
        /// push, carried on frame by frame in <see cref="CorrectionSession.StepLivePush"/>; on
        /// one that stands still it moves the tool in place. Either is measured from where the
        /// handle was taken hold of, so taking hold moves nothing.
        /// </summary>
        public void TrackPush(CorrectionSession session, bool dragging, Vector3 handlePosition)
        {
            if (session == null) return;
            if (!drags.TryGetValue(session, out PushDrag drag))
            {
                if (!dragging || !session.HasRollout) return;
                // Taking hold of the robot stops the replay before this is asked: what counts is
                // whether it was playing when the hand closed.
                bool playing = session.Player.IsPlaying || (wasPlaying.TryGetValue(session, out bool was) && was);
                drag = new PushDrag { Origin = handlePosition };
                if (playing) drag.Kind = session.BeginPush() ? DragKind.Push : DragKind.None;
                else drag.Kind = session.BeginAdjust() ? DragKind.Adjust : DragKind.None;
                drags[session] = drag;
                if (drag.Kind != DragKind.None)
                {
                    Status = drag.Kind == DragKind.Push
                        ? "Pushing the path. Let go and the arm returns to it."
                        : "Moving the tool. Let go to keep it there.";
                    RaiseStateChanged();
                }
            }

            if (dragging)
            {
                if (drag.Kind == DragKind.Push) session.UpdatePush(handlePosition - drag.Origin);
                else if (drag.Kind == DragKind.Adjust) session.UpdateAdjust(handlePosition - drag.Origin, Quaternion.identity);
                return;
            }

            drags.Remove(session);
            if (drag.Kind == DragKind.Push) session.EndPush();
            else if (drag.Kind == DragKind.Adjust) session.EndAdjust();
            else return;
            RaiseStateChanged();
        }

        // --- the tilt rings ------------------------------------------------------------

        /// <summary>A drag began. If it is on one of the tilt rings, it turns that robot's tool about the ring's axis.</summary>
        public void BeginTurn(InteractionIntent intent)
        {
            if (!intent.HasHit || intent.Hit.collider == null) return;
            string source = intent.Sample.SourceId ?? "default";
            if (turns.ContainsKey(source)) return;

            foreach (var entry in rings)
            {
                if (!entry.Value.Visible || !entry.Value.TryGetAxis(intent.Hit.collider, out Vector3 axis)) continue;
                CorrectionSession session = entry.Key;
                if (TurnSourceOf(session) != null || !session.BeginAdjust()) return;
                turns[source] = new RingDrag { Session = session, Axis = axis, Center = entry.Value.Center, Start = intent.Ray };
                Status = "Turning the tool. Let go to keep it there.";
                RaiseStateChanged();
                return;
            }
        }

        /// <summary>The drag of a tilt ring moved: the tool is turned by as far as the pointer has gone round the ring's axis.</summary>
        public void Turn(InteractionIntent intent)
        {
            if (!turns.TryGetValue(intent.Sample.SourceId ?? "default", out RingDrag turn)) return;
            // A ray nearly along the ring's plane says nothing; the tool stays as it was last turned.
            if (TiltRings.TryAngle(turn.Center, turn.Axis, turn.Start, intent.Ray, out float degrees)) turn.Degrees = degrees;
            turn.Session.UpdateAdjust(Vector3.zero, Quaternion.AngleAxis(turn.Degrees, turn.Axis));
        }

        /// <summary>The drag of a tilt ring was let go of: the turn is kept.</summary>
        public void EndTurn(InteractionIntent intent)
        {
            string source = intent.Sample.SourceId ?? "default";
            if (!turns.TryGetValue(source, out RingDrag turn)) return;
            turns.Remove(source);
            turn.Session.EndAdjust();
            RaiseStateChanged();
        }

        // The drag that selects the end-effector handle is the one that moves the tool; a drag
        // of a joint or a link changes the arm's posture and is not a push.
        private bool EndEffectorIsSelected(RobotInteractionController interaction)
        {
            ISelectable current = Context.Selection != null ? Context.Selection.Current : null;
            return current != null && !SelectionService.IsDestroyed(current) &&
                   current.Kind == SelectionKind.EndEffector && current.GameObject == interaction.Handle.gameObject;
        }

        // --- what the tab does ---------------------------------------------------------

        /// <summary>Show a rollout of the library on the active robot. False when it could not be shown.</summary>
        public bool Load(int index) => Load(Context?.Robots?.Active, index);

        /// <summary>Show a rollout of the library on a robot. False, with the reason reported, when it could not be shown.</summary>
        public bool Load(RobotInstance robot, int index)
        {
            CorrectionSession session = SessionFor(robot);
            if (session == null)
            {
                RefuseFor(robot, robot != null ? $"Robot '{robot.Id}' cannot replay a rollout (it has no robot model)."
                                               : "There is no robot to replay a rollout on.");
                return false;
            }
            if (index < 0 || index >= RolloutCount)
            {
                RefuseFor(robot, "This scene has no such rollout.");
                return false;
            }
            if (session.IsPushing || session.IsAdjusting)
            {
                RefuseFor(robot, "Let go of the robot before going to another rollout.");
                return false;
            }

            if (!parsed.TryGetValue(index, out Rollout rollout))
            {
                if (!Rollout.TryParse(library.TextOf(index), out rollout, out string problem))
                {
                    RefuseFor(robot, $"'{library.NameOf(index)}' cannot be replayed. {problem}");
                    return false;
                }
                parsed[index] = rollout;
            }

            bool hadCorrection = session.HasCorrection;
            if (!session.Load(rollout, index, FindObject)) return false;
            Status = hadCorrection ? "The correction of the rollout before was not saved." : "";
            RaiseStateChanged();
            return true;
        }

        /// <summary>The next rollout of the library on the active robot; after the last comes the first.</summary>
        public void Next() => Step(+1);

        public void Previous() => Step(-1);

        private void Step(int by)
        {
            CorrectionSession session = ActiveSession;
            if (session == null || RolloutCount == 0) return;
            int index = session.Index < 0 ? 0 : ((session.Index + by) % RolloutCount + RolloutCount) % RolloutCount;
            Load(session.Robot, index);
        }

        /// <summary>Play the active robot's rollout, or pause it. Pausing during a push ends the push there.</summary>
        public void TogglePlay()
        {
            CorrectionSession session = ActiveSession;
            if (session == null || !session.HasRollout || session.IsAdjusting) return;
            if (session.Player.IsPlaying)
            {
                session.Player.Pause();
                session.CompleteLivePush();
            }
            else session.Player.Play();
        }

        /// <summary>Go to a time of the active robot's rollout and stay there. During a push this ends the push first.</summary>
        public void Seek(float seconds)
        {
            CorrectionSession session = ActiveSession;
            if (session == null || !session.HasRollout || session.IsAdjusting) return;
            session.CompleteLivePush();
            session.Player.Seek(seconds);
        }

        /// <summary>Forget the active robot's corrections of the rollout it shows.</summary>
        public void ResetCorrection()
        {
            CorrectionSession session = ActiveSession;
            if (session == null || !session.HasRollout) return;
            session.Reset();
            Status = "Back to the rollout as it was recorded.";
            RaiseStateChanged();
        }

        /// <summary>Save the active robot's correction.</summary>
        public void Save() => Save(Context?.Robots?.Active);

        /// <summary>
        /// Save a robot's correction: to a file on this device, and published on the robot's
        /// ROS bus. False, with the reason reported, when there is nothing to save or the file
        /// could not be written.
        /// </summary>
        public bool Save(RobotInstance robot)
        {
            CorrectionSession session = SessionFor(robot);
            if (session == null || !session.HasRollout)
            {
                RefuseFor(robot, "There is no rollout to save a correction of.");
                return false;
            }
            if (session.IsPushing || session.IsAdjusting)
            {
                RefuseFor(robot, "Let go of the robot before saving.");
                return false;
            }
            // A push that is still easing back is finished first: what is saved is the whole push.
            session.CompleteLivePush();
            if (!session.HasCorrection)
            {
                RefuseFor(robot, "Nothing has been corrected yet: push the path, adjust the tool while paused, or move an object first.");
                return false;
            }

            DateTime now = DateTime.UtcNow;
            string json = CorrectionRecord.ToJson(session, now);
            string file = Path.Combine(SaveFolder, CorrectionRecord.FileName(session.Tracks.Rollout, now));
            try
            {
                Directory.CreateDirectory(SaveFolder);
                File.WriteAllText(file, json);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogError($"[correction] Could not write {file}: {e.Message}", this);
                RefuseFor(robot, $"The correction could not be saved on this device ({e.Message}).");
                return false;
            }
            LastSavedFile = file;

            IRosBus ros = robot.Ros;
            bool published = ros != null && !string.IsNullOrEmpty(correctionTopic);
            if (published) ros.Publish(correctionTopic, new StringMsg(json));
            bool connected = published && ros.HasConnectionThread && !ros.HasConnectionError;
            Status = connected
                ? $"Saved and published: {Path.GetFileName(file)}"
                : $"Saved on this device only (no ROS connection): {Path.GetFileName(file)}";
            RaiseStateChanged();
            return true;
        }

        // --- helpers -------------------------------------------------------------------

        // The scene's object with an id: the environment registry knows the ones a planner
        // plugin publishes; an object nothing registered is found by its name.
        private GameObject FindObject(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            EnvironmentRegistry environment = Context?.Environment;
            if (environment != null && environment.TryGet(id, out GameObject registered)) return registered;
            return GameObject.Find(id);
        }

        private static string PushStatus(CorrectionSession session)
        {
            var parts = new List<string>();
            if (session.Pushes.Count > 0) parts.Add(session.Pushes.Count == 1 ? "1 push" : $"{session.Pushes.Count} pushes");
            if (session.Adjustments.Count > 0) parts.Add(session.Adjustments.Count == 1 ? "1 adjustment" : $"{session.Adjustments.Count} adjustments");
            return parts.Count == 0 ? "" : $"{string.Join(", ", parts)}. Save the correction when it is right.";
        }

        private void OnActiveRobotChanged(RobotInstance _) => RaiseStateChanged();

        private void OnSessionChanged(CorrectionSession session)
        {
            int corrections = session.Pushes.Count + session.Adjustments.Count;
            if (pushCounts.TryGetValue(session, out int before) && corrections > before) Status = PushStatus(session);
            pushCounts[session] = corrections;
            if (widgets.TryGetValue(session, out RolloutPathWidget widget))
            {
                widget.Show(session.Tracks);
                if (session.HasRollout) widget.SetCursor(session.Player.ToolPose());
            }
            RaiseStateChanged();
        }

        private void OnPlayerChanged(CorrectionSession session)
        {
            if (session.HasRollout && session.Player.Tracks != null && widgets.TryGetValue(session, out RolloutPathWidget widget))
                widget.SetCursor(session.Player.ToolPose());
            RaiseStateChanged();
        }

        private void RaiseStateChanged() => StateChanged?.Invoke();

        // A refusal at the robot it is about (its end effector), where the user is working.
        private void RefuseFor(RobotInstance robot, string reason)
        {
            Transform endEffector = robot != null && robot.Model != null ? robot.Model.EndEffector : null;
            ReportRefusal(InteractionRefusal.Refuse(RefusalCode.VerbUnavailable, reason,
                endEffector != null ? endEffector.position : transform.position));
        }

        private void ReportRefusal(InteractionRefusal refusal) => Context?.Router?.ReportRefusal(refusal);
    }
}
