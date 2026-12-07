using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Erupt.Interaction;
using Erupt.Robot;

namespace Erupt.Plugins.Correction
{
    /// <summary>One push of the path: where in the rollout the user held the tool off its path, how far, and how long the arm took to come back.</summary>
    public readonly struct Push
    {
        /// <summary>The first step the push changed: where the user took hold.</summary>
        public readonly int Step;
        /// <summary>The step at which the user let go.</summary>
        public readonly int ReleaseStep;
        /// <summary>The last step the push changed: where the arm was back on its path, or the end of the rollout.</summary>
        public readonly int LastStep;
        /// <summary>The furthest the tool was held from its path. Local to the planning frame, in Unity's axes.</summary>
        public readonly Vector3 Displacement;
        public readonly float RecoverySeconds;

        public Push(int step, int releaseStep, int lastStep, Vector3 displacement, float recoverySeconds)
        {
            Step = step;
            ReleaseStep = releaseStep;
            LastStep = lastStep;
            Displacement = displacement;
            RecoverySeconds = recoverySeconds;
        }
    }

    /// <summary>One play-through: when the user started the replay, and which stretch of the rollout it covered.</summary>
    public readonly struct Take
    {
        public readonly DateTime StartedAt;
        /// <summary>Seconds into the rollout at which the replay started and stopped.</summary>
        public readonly float FromTime, ToTime;

        public Take(DateTime startedAt, float fromTime, float toTime)
        {
            StartedAt = startedAt;
            FromTime = fromTime;
            ToTime = toTime;
        }
    }

    /// <summary>One adjustment made while the replay stood still: at which step the tool was moved or turned, by how much, and how far along the path it blends.</summary>
    public readonly struct Adjustment
    {
        public readonly int Step;
        /// <summary>Where the tool point was put, relative to where the path had it. Local to the planning frame, in Unity's axes.</summary>
        public readonly Vector3 Displacement;
        /// <summary>How the tool was turned about its tool point, as a rotation in the planning frame (Unity's axes).</summary>
        public readonly Quaternion Rotation;
        /// <summary>The path reaches the adjusted pose over this long before the step and leaves it over this long after.</summary>
        public readonly float BlendSeconds;
        public readonly DateTime MadeAt;

        public Adjustment(int step, Vector3 displacement, Quaternion rotation, float blendSeconds, DateTime madeAt)
        {
            Step = step;
            Displacement = displacement;
            Rotation = rotation;
            BlendSeconds = blendSeconds;
            MadeAt = madeAt;
        }
    }

    /// <summary>
    /// What the correction plugin keeps for one robot: the rollout it shows, its player, and
    /// the corrections made to it. Two kinds of correction:
    /// <list type="bullet">
    /// <item>A push. The rollout keeps playing while the user holds the end effector: the tool
    /// is off its path by as far as the user has moved their hand since taking hold (like a
    /// force on a compliant arm), with its rotation held. When they let go, the arm eases back
    /// to the path. What the arm did is the corrected path.</item>
    /// <item>An adjustment. While the replay stands still the user moves the tool, or turns it
    /// about its tool point, to the pose it should have had at that moment. The path blends
    /// into that pose before the moment and out of it after.</item>
    /// <item>A moved object. An object the rollout leaves where it is can be put somewhere
    /// else; it stays there for the whole replay.</item>
    /// </list>
    /// Picking up an object stops a playing replay.
    /// </summary>
    public sealed class CorrectionSession : IDisposable
    {
        public const float DefaultRecoverySeconds = 1f;
        /// <summary>A push that never took the tool this far from its path is a touch, not a push.</summary>
        public const float SmallestPush = 0.005f;
        /// <summary>An adjustment that turns the tool by less than this (and moves it less than <see cref="SmallestPush"/>) is a touch.</summary>
        public const float SmallestTurnDegrees = 1f;

        // An object counts as moved by the user when it rests this far from where the rollout has it.
        private const float ObjectMovedMetres = 0.002f;
        private const float ObjectMovedDegrees = 1f;
        private const float ObjectSettleSeconds = 0.3f;
        // A push that could not be followed this closely is reported.
        private const float ReportedShortfall = 0.01f;
        // Solver steps for the pose shown each frame, and for a step of the path that is kept.
        private const int ShownIterations = 6;
        private const int KeptIterations = 12;
        // A step of an adjustment may turn the tool a long way from where its neighbour left the arm.
        private const int AdjustedIterations = 24;
        // A replay that stops and starts again at the same place within this time is one take.
        private const double SameTakeSeconds = 0.25;

        private readonly IRobotModel model;
        private readonly Transform planningFrame;
        private readonly UndoStack undo;
        private readonly List<Push> pushes = new();
        private readonly List<Take> takes = new();
        private readonly List<Adjustment> adjustments = new();
        private readonly Dictionary<ObjectTrack, (Pose pose, float since)> disturbed = new();

        private ToolPoseSolver solver;
        private string[] savedNames;
        private float[] savedPositions;
        private Dictionary<GameObject, Pose> savedObjects;
        private int generation;
        private LivePush live;
        private PausedAdjust adjust;
        private bool takeOpen;
        private DateTime takeClosedAt;

        public RobotInstance Robot { get; }
        public RolloutPlayer Player { get; }
        public RolloutTracks Tracks { get; private set; }
        /// <summary>Which rollout of the library is loaded; -1 when none is.</summary>
        public int Index { get; private set; } = -1;
        /// <summary>How long the arm takes to come back to its path after a push is let go of.</summary>
        public float RecoverySeconds { get; set; } = DefaultRecoverySeconds;
        public IReadOnlyList<Push> Pushes => pushes;
        /// <summary>The adjustments made while the replay stood still, in the order they were made.</summary>
        public IReadOnlyList<Adjustment> Adjustments => adjustments;
        /// <summary>The user is moving or turning the tool of a replay that stands still.</summary>
        public bool IsAdjusting => adjust != null;
        /// <summary>The play-throughs of the loaded rollout so far.</summary>
        public IReadOnlyList<Take> Takes => takes;
        /// <summary>The user holds the end effector off its path.</summary>
        public bool IsPushing => live != null && live.Holding;
        /// <summary>A push is in progress: held, or let go of and still easing back.</summary>
        public bool HasLivePush => live != null;
        public bool HasRollout => Tracks != null;
        /// <summary>There is something to save: a push, an adjustment, or an object the user moved.</summary>
        public bool HasCorrection => pushes.Count > 0 || adjustments.Count > 0 || MovedObjectCount > 0;
        /// <summary>The time of day, for the start of a take. Tests set their own.</summary>
        public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

        public int MovedObjectCount
        {
            get
            {
                int count = 0;
                if (Tracks != null)
                    foreach (ObjectTrack track in Tracks.Objects)
                        if (track.HasUserPose) count++;
                return count;
            }
        }

        /// <summary>The loaded rollout or its corrections changed.</summary>
        public event Action Changed;
        /// <summary>Something could not be done; the reason is for the user, at the place it is about.</summary>
        public event Action<InteractionRefusal> Refused;

        public CorrectionSession(RobotInstance robot, UndoStack undo)
        {
            Robot = robot != null ? robot : throw new ArgumentNullException(nameof(robot));
            model = robot.Model ?? throw new ArgumentException("The robot has no model.", nameof(robot));
            planningFrame = robot.PlanningFrame;
            this.undo = undo;
            Player = new RolloutPlayer(model, planningFrame);
            Player.PlayingChanged += OnPlayingChanged;
        }

        public void Dispose()
        {
            Unload();
            Player.PlayingChanged -= OnPlayingChanged;
            Player.Dispose();
        }

        // --- loading -------------------------------------------------------------------

        /// <summary>
        /// Show a rollout on this robot from its start, paused. False, with a refusal raised,
        /// when it cannot be played on this robot; what was loaded before then stays.
        /// </summary>
        /// <param name="findObject">The object of the scene with a given id, or null.</param>
        public bool Load(Rollout rollout, int index, Func<string, GameObject> findObject)
        {
            CancelLivePush();
            CancelAdjust();
            Player.Pause();

            // What the scene looked like before the first rollout, to put back on unload.
            bool first = savedNames == null;
            if (first)
            {
                savedNames = model.GetJointStateNames();
                savedPositions = model.GetJointStatePositions();
            }
            string[] beforeNames = model.GetJointStateNames();
            float[] before = model.GetJointStatePositions();

            model.TakeControl();
            RolloutTracks built = RolloutTracks.Build(rollout, model, planningFrame, Robot.Names, findObject, out string problem);
            if (built == null)
            {
                model.ApplyJointState(beforeNames, before);
                if (first) savedNames = null;
                Refuse(RefusalCode.VerbUnavailable, problem, EndEffectorPoint(), model.EndEffector);
                return false;
            }

            RestoreObjects();
            savedObjects = new Dictionary<GameObject, Pose>();
            foreach (ObjectTrack track in built.Objects)
                if (track.Target != null)
                    savedObjects[track.Target] = new Pose(track.Target.transform.position, track.Target.transform.rotation);

            Tracks = built;
            Index = index;
            Forget();

            var arm = new string[built.ArmColumns.Length];
            for (int a = 0; a < arm.Length; a++) arm[a] = built.LocalJointNames[built.ArmColumns[a]];
            solver = new ToolPoseSolver(model, arm);

            Player.Show(built);
            ReportLoadWarnings(built);
            Changed?.Invoke();
            return true;
        }

        /// <summary>Take the rollout away and put the robot and the objects back where they were before the first one.</summary>
        public void Unload()
        {
            CancelLivePush();
            CancelAdjust();
            if (Tracks == null) return;
            Player.Show(null);
            Tracks = null;
            Index = -1;
            Forget();
            RestoreObjects();
            if (savedNames != null) model.ApplyJointState(savedNames, savedPositions);
            savedNames = null;
            savedPositions = null;
            Changed?.Invoke();
        }

        /// <summary>Forget the pushes and put moved objects back: the rollout as it was recorded.</summary>
        public void Reset()
        {
            if (Tracks == null) return;
            CancelLivePush();
            CancelAdjust();
            Tracks.ResetCorrections();
            Forget();
            Player.Seek(Player.Time);
            Changed?.Invoke();
        }

        // Nothing that was done to the rollout before counts any more; an undo from then changes nothing.
        private void Forget()
        {
            generation++;
            pushes.Clear();
            adjustments.Clear();
            takes.Clear();
            takeOpen = false;
            disturbed.Clear();
        }

        private void RestoreObjects()
        {
            if (savedObjects == null) return;
            foreach (var saved in savedObjects)
                if (saved.Key != null) saved.Key.transform.SetPositionAndRotation(saved.Value.position, saved.Value.rotation);
            savedObjects = null;
        }

        private void ReportLoadWarnings(RolloutTracks built)
        {
            if (built.MissingObjects.Count > 0)
                Refuse(RefusalCode.Unspecified,
                    $"This scene has no {string.Join(", ", built.MissingObjects)}; the rollout plays without " +
                    (built.MissingObjects.Count == 1 ? "it." : "them."),
                    EndEffectorPoint(), null);

            if (built.OutsideLimits.Count > 0)
            {
                (string joint, float excess) worst = built.OutsideLimits[0];
                foreach (var entry in built.OutsideLimits)
                    if (entry.excess > worst.excess) worst = entry;
                model.TryGetJointLink(worst.joint, out Transform link);
                Refuse(RefusalCode.PlanOutsideLimits,
                    $"This rollout takes {worst.joint} {worst.excess:0.###} past its limit; the replay stays inside the limits.",
                    link != null ? link.position : EndEffectorPoint(), link);
            }
        }

        // --- takes ---------------------------------------------------------------------

        private void OnPlayingChanged(bool playing)
        {
            if (Tracks == null) return;
            DateTime now = Clock();
            if (playing)
            {
                // Taking hold of the robot stops the replay and the push starts it again at
                // once: the same play-through, not a new one.
                bool resumed = takes.Count > 0 && !takeOpen && Mathf.Approximately(takes[^1].ToTime, Player.Time) &&
                               (now - takeClosedAt).TotalSeconds <= SameTakeSeconds;
                if (!resumed) takes.Add(new Take(now, Player.Time, Player.Time));
                takeOpen = true;
            }
            else if (takeOpen)
            {
                takes[^1] = new Take(takes[^1].StartedAt, takes[^1].FromTime, Player.Time);
                takeOpen = false;
                takeClosedAt = now;
            }
        }

        // --- pushing -------------------------------------------------------------------

        // A push in progress. It keeps the path as it was before the push (what the push is
        // measured against, and what an undo puts back) and changes the tracks step by step
        // as the replay passes them.
        private sealed class LivePush
        {
            public int Generation;
            public int FirstStep, LastWritten, ReleaseStep;
            // The last step the push actually moved (the steps after it were passed on the path).
            public int LastChanged = -1;
            public float[] BaseJoints;
            public Pose[] BaseTool;
            public Pose[][] BaseObjects;
            public bool Holding;
            // The offset of the tool from its path, local to the planning frame: what it was
            // when the user took hold plus how far their hand has moved since; after they let
            // go, what it was then, fading.
            public Vector3 GrabOffset, Hand, ReleaseOffset;
            public float ReleaseTime, RecoverySeconds;
            public float PreviousTime;
            public Vector3 PreviousOffset;
            public double[] SeedDelta;
            public Vector3 Peak;
            public float Shortfall;

            public Vector3 OffsetAt(float time) => Holding
                ? GrabOffset + Hand
                : ReleaseOffset * PathDeformation.Remaining(time - ReleaseTime, RecoverySeconds);
        }

        /// <summary>
        /// The user took hold of the end effector. A paused replay starts playing from where it
        /// stands; a push that was still easing back is taken up again. False when there is
        /// nothing to push (no rollout, or the rollout is at its end).
        /// </summary>
        public bool BeginPush()
        {
            if (Tracks == null || IsPushing || IsAdjusting || solver == null || model.EndEffector == null) return false;
            if (Tracks.ArmColumns.Length == 0) return false;
            if (Player.Time >= Tracks.Duration)
            {
                Refuse(RefusalCode.VerbUnavailable,
                    "The rollout is at its end. Move back in time to push its path.", EndEffectorPoint(), model.EndEffector);
                return false;
            }

            if (live == null) live = StartLivePush();
            live.GrabOffset = live.OffsetAt(Player.Time);
            live.Hand = Vector3.zero;
            live.Holding = true;
            if (!Player.IsPlaying) Player.Play();
            return true;
        }

        private LivePush StartLivePush()
        {
            var push = new LivePush
            {
                Generation = generation,
                // The first step the replay has not shown yet.
                FirstStep = Mathf.FloorToInt(Player.Time * Tracks.RateHz + 1e-4f) + 1,
                BaseJoints = (float[])Tracks.CorrectedJoints.Clone(),
                BaseTool = (Pose[])Tracks.CorrectedTool.Clone(),
                BaseObjects = new Pose[Tracks.Objects.Length][],
                PreviousTime = Player.Time,
                SeedDelta = new double[Tracks.ArmColumns.Length]
            };
            push.LastWritten = push.FirstStep - 1;
            for (int o = 0; o < Tracks.Objects.Length; o++) push.BaseObjects[o] = (Pose[])Tracks.Objects[o].Corrected.Clone();
            return push;
        }

        /// <summary>
        /// How far the user has moved the end effector (in the world) since taking hold: the
        /// tool is held that far from its path while the replay goes on.
        /// </summary>
        public void UpdatePush(Vector3 worldDisplacement)
        {
            if (!IsPushing) return;
            live.Hand = planningFrame != null ? planningFrame.InverseTransformVector(worldDisplacement) : worldDisplacement;
        }

        /// <summary>The user let go: from here the arm eases back to its path over <see cref="RecoverySeconds"/>.</summary>
        public void EndPush()
        {
            if (!IsPushing) return;
            Release(Player.Time);
        }

        private void Release(float time)
        {
            live.ReleaseOffset = live.GrabOffset + live.Hand;
            live.ReleaseTime = time;
            live.ReleaseStep = Tracks.StepAt(time);
            live.RecoverySeconds = Mathf.Max(0f, RecoverySeconds);
            live.Holding = false;
        }

        /// <summary>
        /// Carry a push on by one frame, after the replay has advanced: the steps the replay
        /// has passed since the last frame get the tool's offset of their moment, and the robot
        /// is shown where the push has it now. The push is finished when the arm is back on its
        /// path, or when the replay stops (the rest of the way back is then worked out at once,
        /// so the path has no jump in it).
        /// </summary>
        public void StepLivePush()
        {
            if (live == null) return;
            float now = Player.Time;
            Vector3 offset = live.OffsetAt(now);
            WriteStepsUpTo(now, offset);
            live.PreviousTime = now;
            live.PreviousOffset = offset;

            bool back = !live.Holding && now >= live.ReleaseTime + live.RecoverySeconds;
            if (back || !Player.IsPlaying)
            {
                CompleteLivePush();
                return;
            }
            ShowLivePush(now, offset);
        }

        /// <summary>
        /// Finish a push now: the user's hold ends where the replay stands, and the way back
        /// to the path is worked out without playing it. The push is in the undo history from
        /// then on. Does nothing when no push is in progress.
        /// </summary>
        public void CompleteLivePush()
        {
            if (live == null) return;
            float now = Player.Time;
            WriteStepsUpTo(now, live.OffsetAt(now));
            if (live.Holding) Release(now);

            for (int step = live.LastWritten + 1; step < Tracks.Steps; step++)
            {
                float left = PathDeformation.Remaining(Tracks.TimeOf(step) - live.ReleaseTime, live.RecoverySeconds);
                if (left <= 0f) break;
                WriteStep(step, live.ReleaseOffset * left);
            }

            LivePush done = live;
            live = null;
            if (done.LastWritten < done.FirstStep || done.Peak.magnitude < SmallestPush)
            {
                Restore(done);
                if (!Player.IsPlaying) Player.Apply();
                return;
            }

            int lastChanged = Mathf.Clamp(done.LastChanged, done.FirstStep, done.LastWritten);
            var push = new Push(done.FirstStep, Mathf.Clamp(done.ReleaseStep, done.FirstStep, lastChanged), lastChanged, done.Peak, done.RecoverySeconds);
            pushes.Add(push);
            undo?.Record(new PathEdit(this, "Push Path", done.Generation, done.FirstStep, done.LastWritten,
                done.BaseJoints, done.BaseTool, done.BaseObjects, () => pushes.Add(push), () => Forget(pushes, push)));
            if (done.Shortfall > ReportedShortfall)
                Refuse(RefusalCode.OutOfReach,
                    "The arm cannot reach that far with the tool held at this tilt; the path was pushed as far as it reaches.",
                    EndEffectorPoint(), model.EndEffector);
            if (!Player.IsPlaying) Player.Apply();
            Changed?.Invoke();
        }

        // Drop a push in progress as if it had not been started.
        private void CancelLivePush()
        {
            if (live == null) return;
            Restore(live);
            live = null;
        }

        private void Restore(LivePush push)
        {
            if (Tracks == null || push.Generation != generation || push.LastWritten < push.FirstStep) return;
            int first = push.FirstStep, count = push.LastWritten - first + 1, width = Tracks.JointCount;
            Array.Copy(push.BaseJoints, first * width, Tracks.CorrectedJoints, first * width, count * width);
            Array.Copy(push.BaseTool, first, Tracks.CorrectedTool, first, count);
            for (int o = 0; o < Tracks.Objects.Length; o++)
                Array.Copy(push.BaseObjects[o], first, Tracks.Objects[o].Corrected, first, count);
        }

        // The steps the replay has passed since the last frame. A step between two frames gets
        // the offset of its own moment: the hand's, read between the two frames, or the fading one.
        private void WriteStepsUpTo(float now, Vector3 offsetNow)
        {
            int upTo = Mathf.Min(Tracks.Steps - 1, Mathf.FloorToInt(now * Tracks.RateHz + 1e-4f));
            for (int step = live.LastWritten + 1; step <= upTo; step++)
            {
                float time = Tracks.TimeOf(step);
                Vector3 offset;
                if (!live.Holding && time >= live.ReleaseTime) offset = live.OffsetAt(time);
                else
                {
                    float span = now - live.PreviousTime;
                    offset = span > 1e-6f
                        ? Vector3.Lerp(live.PreviousOffset, offsetNow, Mathf.Clamp01((time - live.PreviousTime) / span))
                        : offsetNow;
                }
                WriteStep(step, offset);
            }
        }

        // One step of the path with the tool held off it: the joints that put it there with the
        // rotation it had, the tool pose they give, and a carried object taken along.
        private void WriteStep(int step, Vector3 offset)
        {
            live.LastWritten = step;
            if (offset.sqrMagnitude < 1e-10f)
            {
                Array.Clear(live.SeedDelta, 0, live.SeedDelta.Length);
                return;   // on the path: the step stays as it was
            }

            int width = Tracks.JointCount;
            int[] arm = Tracks.ArmColumns;
            Pose wanted = new Pose(live.BaseTool[step].position + offset, live.BaseTool[step].rotation);
            Pose target = Poses.ToWorld(planningFrame, Tracks.EndEffectorFor(wanted));

            // Start from this step's joints, shifted the way the step before was.
            var joints = new double[arm.Length];
            for (int a = 0; a < arm.Length; a++) joints[a] = live.BaseJoints[step * width + arm[a]] + live.SeedDelta[a];
            solver.MaxIterations = KeptIterations;
            ToolPoseSolver.Result result = solver.Solve(joints, target, joints);
            for (int a = 0; a < arm.Length; a++)
            {
                live.SeedDelta[a] = joints[a] - live.BaseJoints[step * width + arm[a]];
                Tracks.CorrectedJoints[step * width + arm[a]] = (float)joints[a];
            }

            Pose tool = MeasuredTool();
            Tracks.CorrectedTool[step] = tool;
            for (int o = 0; o < Tracks.Objects.Length; o++)
                if (Tracks.Objects[o].Carried[step])
                    Tracks.Objects[o].Corrected[step] =
                        Poses.Compose(tool, Poses.Relative(live.BaseTool[step], live.BaseObjects[o][step]));

            live.LastChanged = step;
            if (offset.magnitude > live.Peak.magnitude) live.Peak = offset;
            live.Shortfall = Mathf.Max(live.Shortfall, result.PositionError);
        }

        // The robot and a carried object where the push has them at this moment, between steps.
        private void ShowLivePush(float now, Vector3 offset)
        {
            if (offset.sqrMagnitude < 1e-10f)
            {
                // On the path. The replay's own pose again: the drag that holds the end
                // effector has pulled the arm towards the hand since the replay showed it.
                Player.ApplyJoints();
                return;
            }

            float at = Mathf.Clamp(now * Tracks.RateHz, 0f, Tracks.Steps - 1);
            int a = Mathf.Min(Mathf.FloorToInt(at), Tracks.Steps - 1), b = Mathf.Min(a + 1, Tracks.Steps - 1);
            float t = at - a;
            int width = Tracks.JointCount;
            int[] arm = Tracks.ArmColumns;

            Pose baseTool = Poses.Lerp(live.BaseTool[a], live.BaseTool[b], t);
            Pose target = Poses.ToWorld(planningFrame, Tracks.EndEffectorFor(new Pose(baseTool.position + offset, baseTool.rotation)));
            var joints = new double[arm.Length];
            for (int j = 0; j < arm.Length; j++)
            {
                float from = live.BaseJoints[a * width + arm[j]], to = live.BaseJoints[b * width + arm[j]];
                joints[j] = from + (to - from) * t + live.SeedDelta[j];
            }
            solver.MaxIterations = ShownIterations;
            solver.Solve(joints, target, joints);

            Pose tool = MeasuredTool();
            for (int o = 0; o < Tracks.Objects.Length; o++)
            {
                ObjectTrack track = Tracks.Objects[o];
                if (track.Target == null || !track.Carried[a]) continue;
                Pose baseObject = Poses.Lerp(live.BaseObjects[o][a], live.BaseObjects[o][b], t);
                Pose world = Poses.ToWorld(planningFrame, Poses.Compose(tool, Poses.Relative(baseTool, baseObject)));
                track.Target.transform.SetPositionAndRotation(world.position, world.rotation);
            }
        }

        /// <summary>Where the robot's tool point is now, in the world.</summary>
        public Vector3 ToolPointWorld =>
            Tracks != null && model.EndEffector != null ? Poses.ToWorld(planningFrame, MeasuredTool()).position : Vector3.zero;

        // Where the tool point is now, local to the planning frame.
        private Pose MeasuredTool() =>
            Poses.Compose(Poses.LocalTo(planningFrame, model.EndEffector), Tracks.ToolInEndEffector);

        // A finished change of a stretch of the path (a push, an adjustment), as something the
        // undo history can take back and bring back.
        private sealed class PathEdit : IUndoableCommand
        {
            private readonly CorrectionSession session;
            private readonly RolloutTracks tracks;
            private readonly int generation;
            private readonly int first, count;
            private readonly float[] oldJoints, newJoints;
            private readonly Pose[] oldTool, newTool;
            private readonly Pose[][] oldObjects, newObjects;
            private readonly Action noted, forgotten;

            public string Label { get; }

            /// <summary>
            /// Made when the change is finished: the tracks hold the changed path, the arguments
            /// the path before it (whole arrays; the stretch is cut out of them).
            /// </summary>
            /// <param name="noted">Adds the change's record to the session's lists; <paramref name="forgotten"/> takes it out.</param>
            public PathEdit(CorrectionSession session, string label, int generation, int first, int last,
                            float[] jointsBefore, Pose[] toolBefore, Pose[][] objectsBefore, Action noted, Action forgotten)
            {
                this.session = session;
                tracks = session.Tracks;
                Label = label;
                this.generation = generation;
                this.first = first;
                count = last - first + 1;
                this.noted = noted;
                this.forgotten = forgotten;

                int width = tracks.JointCount;
                oldJoints = Slice(jointsBefore, first * width, count * width);
                newJoints = Slice(tracks.CorrectedJoints, first * width, count * width);
                oldTool = Slice(toolBefore, first, count);
                newTool = Slice(tracks.CorrectedTool, first, count);
                oldObjects = new Pose[tracks.Objects.Length][];
                newObjects = new Pose[tracks.Objects.Length][];
                for (int o = 0; o < tracks.Objects.Length; o++)
                {
                    oldObjects[o] = Slice(objectsBefore[o], first, count);
                    newObjects[o] = Slice(tracks.Objects[o].Corrected, first, count);
                }
            }

            private static T[] Slice<T>(T[] source, int from, int length)
            {
                var slice = new T[length];
                Array.Copy(source, from, slice, 0, length);
                return slice;
            }

            public void Execute()
            {
                if (!Current) return;
                Write(newJoints, newTool, newObjects);
                noted();
                session.Refresh();
            }

            public void Undo()
            {
                if (!Current) return;
                Write(oldJoints, oldTool, oldObjects);
                forgotten();
                session.Refresh();
            }

            // A change of a rollout that has been reset or replaced since has nothing left to
            // change, and neither has one while the user is in the middle of another.
            private bool Current =>
                ReferenceEquals(session.Tracks, tracks) && session.generation == generation &&
                session.live == null && session.adjust == null;

            private void Write(float[] joints, Pose[] tool, Pose[][] objects)
            {
                Array.Copy(joints, 0, tracks.CorrectedJoints, first * tracks.JointCount, joints.Length);
                Array.Copy(tool, 0, tracks.CorrectedTool, first, count);
                for (int o = 0; o < objects.Length; o++)
                    Array.Copy(objects[o], 0, tracks.Objects[o].Corrected, first, count);
            }
        }

        private static void Forget<T>(List<T> records, T record)
        {
            int at = records.LastIndexOf(record);
            if (at >= 0) records.RemoveAt(at);
        }

        // The corrected path changed under the replay: show it where the replay stands.
        private void Refresh()
        {
            if (!Player.IsPlaying) Player.Apply();
            Changed?.Invoke();
        }

        // --- adjusting while paused ---------------------------------------------------

        // An adjustment in progress: the step the replay stands at, and how far the user has
        // taken the tool from the pose the path has there.
        private sealed class PausedAdjust
        {
            public int Step;
            public double[] Joints;
            public Vector3 Offset;
            public Quaternion Turn = Quaternion.identity;
            public float Shortfall;
        }

        /// <summary>
        /// The user starts to move or turn the tool of a replay that stands still (a playing one
        /// is stopped). The adjustment is made at the step nearest to where the replay stands.
        /// False when there is nothing to adjust, or a push is still in progress.
        /// </summary>
        public bool BeginAdjust()
        {
            if (Tracks == null || live != null || adjust != null || solver == null || model.EndEffector == null) return false;
            if (Tracks.ArmColumns.Length == 0) return false;

            int step = Player.Step;
            Player.SeekStep(step);
            adjust = new PausedAdjust { Step = step, Joints = ArmRow(Tracks.CorrectedJoints, step) };
            return true;
        }

        /// <summary>
        /// Where the user has the tool now, relative to the pose the path has at this step:
        /// moved by <paramref name="worldDisplacement"/> and turned by
        /// <paramref name="worldTurn"/> about its tool point (both in the world). The arm goes
        /// there, and a carried object goes along.
        /// </summary>
        public void UpdateAdjust(Vector3 worldDisplacement, Quaternion worldTurn)
        {
            if (adjust == null) return;
            if (planningFrame != null)
            {
                adjust.Offset = planningFrame.InverseTransformVector(worldDisplacement);
                adjust.Turn = Quaternion.Inverse(planningFrame.rotation) * worldTurn * planningFrame.rotation;
            }
            else
            {
                adjust.Offset = worldDisplacement;
                adjust.Turn = worldTurn;
            }

            Pose path = Tracks.CorrectedTool[adjust.Step];
            Pose wanted = new Pose(path.position + adjust.Offset, adjust.Turn * path.rotation);
            solver.MaxIterations = ShownIterations;
            ToolPoseSolver.Result result = solver.Solve(adjust.Joints,
                Poses.ToWorld(planningFrame, Tracks.EndEffectorFor(wanted)), adjust.Joints);
            adjust.Shortfall = result.PositionError;

            Pose tool = MeasuredTool();
            foreach (ObjectTrack track in Tracks.Objects)
            {
                if (track.Target == null || !track.Carried[adjust.Step]) continue;
                Pose world = Poses.ToWorld(planningFrame, Poses.Compose(tool, Poses.Relative(path, track.Corrected[adjust.Step])));
                track.Target.transform.SetPositionAndRotation(world.position, world.rotation);
            }
        }

        /// <summary>
        /// The user let go. A touch is dropped. Otherwise the path takes the adjusted pose at
        /// this step and blends into it before and out of it after, over
        /// <see cref="RecoverySeconds"/> each way, and the joints of that stretch are solved
        /// again. The adjustment is in the undo history from then on.
        /// </summary>
        public void EndAdjust()
        {
            if (adjust == null) return;
            PausedAdjust done = adjust;
            adjust = null;

            if (done.Offset.magnitude < SmallestPush && Quaternion.Angle(Quaternion.identity, done.Turn) < SmallestTurnDegrees)
            {
                Player.SeekStep(done.Step);
                return;
            }

            float blend = Mathf.Max(0f, RecoverySeconds);
            float at = Tracks.TimeOf(done.Step);
            int first = done.Step, last = done.Step;
            while (first > 0 && PathDeformation.Remaining(at - Tracks.TimeOf(first - 1), blend) > 0f) first--;
            while (last < Tracks.Steps - 1 && PathDeformation.Remaining(Tracks.TimeOf(last + 1) - at, blend) > 0f) last++;

            var jointsBefore = (float[])Tracks.CorrectedJoints.Clone();
            var toolBefore = (Pose[])Tracks.CorrectedTool.Clone();
            var objectsBefore = new Pose[Tracks.Objects.Length][];
            for (int o = 0; o < objectsBefore.Length; o++) objectsBefore[o] = (Pose[])Tracks.Objects[o].Corrected.Clone();

            // Outwards from the adjusted step, each step starting from its neighbour's solution.
            int width = Tracks.JointCount;
            int[] arm = Tracks.ArmColumns;
            float shortfall = done.Shortfall;
            double[] atStep = null;
            for (int side = 0; side < 2; side++)
            {
                // The second pass, back from the adjusted step, starts from that step's solution too.
                double[] delta = side == 0 ? new double[arm.Length] : (double[])atStep.Clone();
                for (int step = side == 0 ? done.Step : done.Step - 1; side == 0 ? step <= last : step >= first; step += side == 0 ? 1 : -1)
                {
                    float share = PathDeformation.Remaining(Mathf.Abs(Tracks.TimeOf(step) - at), blend);
                    Pose path = toolBefore[step];
                    Pose wanted = new Pose(path.position + share * done.Offset,
                        Quaternion.Slerp(Quaternion.identity, done.Turn, share) * path.rotation);

                    var joints = new double[arm.Length];
                    for (int a = 0; a < arm.Length; a++) joints[a] = jointsBefore[step * width + arm[a]] + delta[a];
                    if (step == done.Step) joints = (double[])done.Joints.Clone();
                    solver.MaxIterations = AdjustedIterations;
                    ToolPoseSolver.Result result = solver.Solve(joints,
                        Poses.ToWorld(planningFrame, Tracks.EndEffectorFor(wanted)), joints);
                    if (step == done.Step) shortfall = Mathf.Max(shortfall, result.PositionError);

                    for (int a = 0; a < arm.Length; a++)
                    {
                        delta[a] = joints[a] - jointsBefore[step * width + arm[a]];
                        Tracks.CorrectedJoints[step * width + arm[a]] = (float)joints[a];
                    }
                    if (step == done.Step) atStep = (double[])delta.Clone();
                    Pose tool = MeasuredTool();
                    Tracks.CorrectedTool[step] = tool;
                    for (int o = 0; o < Tracks.Objects.Length; o++)
                        if (Tracks.Objects[o].Carried[step])
                            Tracks.Objects[o].Corrected[step] = Poses.Compose(tool, Poses.Relative(path, objectsBefore[o][step]));
                }
            }

            var record = new Adjustment(done.Step, done.Offset, done.Turn, blend, Clock());
            adjustments.Add(record);
            undo?.Record(new PathEdit(this, "Adjust Pose", generation, first, last, jointsBefore, toolBefore, objectsBefore,
                () => adjustments.Add(record), () => Forget(adjustments, record)));
            if (shortfall > ReportedShortfall)
                Refuse(RefusalCode.OutOfReach,
                    "The arm cannot reach that pose; the path was adjusted as far as it reaches.",
                    EndEffectorPoint(), model.EndEffector);
            Player.SeekStep(done.Step);
            Changed?.Invoke();
        }

        // Drop an adjustment in progress as if it had not been started.
        private void CancelAdjust()
        {
            if (adjust == null) return;
            adjust = null;
            if (Tracks != null && !Player.IsPlaying) Player.Apply();
        }

        private double[] ArmRow(float[] joints, int step)
        {
            int[] arm = Tracks.ArmColumns;
            var row = new double[arm.Length];
            for (int a = 0; a < arm.Length; a++) row[a] = joints[step * Tracks.JointCount + arm[a]];
            return row;
        }

        // --- moved objects -------------------------------------------------------------

        /// <summary>
        /// Notice objects the user has put somewhere else while the replay stands still. An
        /// object the rollout never moves stays where it was put; one the robot moves in the
        /// rollout goes back, with the reason.
        /// </summary>
        /// <param name="now">A clock in seconds; an object counts once it has rested for a moment.</param>
        public void ObserveObjects(float now)
        {
            if (Tracks == null || Player.IsPlaying || live != null || adjust != null) return;

            foreach (ObjectTrack track in Tracks.Objects)
            {
                if (track.Target == null) continue;
                Pose pose = Poses.LocalTo(planningFrame, track.Target.transform);
                if (Same(pose, Player.ExpectedPose(track)))
                {
                    disturbed.Remove(track);
                    continue;
                }

                // Still in the user's hand, or still moving: wait.
                var grab = track.Target.GetComponent<XRBaseInteractable>();
                bool held = grab != null && grab.isSelected;
                if (held || !disturbed.TryGetValue(track, out var seen) || !Same(pose, seen.pose))
                {
                    disturbed[track] = (pose, now);
                    continue;
                }
                if (now - seen.since < ObjectSettleSeconds) continue;
                disturbed.Remove(track);

                if (track.MovesInRollout)
                {
                    Player.ApplyObjects();
                    string name = string.IsNullOrEmpty(track.Source.name) ? track.Source.id : track.Source.name;
                    Refuse(RefusalCode.VerbUnavailable,
                        $"The robot moves {name} in this rollout, so it cannot be put somewhere else. Objects the robot leaves alone can be moved.",
                        track.Target.transform.position, track.Target.transform);
                    continue;
                }

                // Put back where the rollout has it: no longer a moved object.
                track.HasUserPose = !Same(pose, track.Corrected[0]);
                track.UserPose = pose;
                if (!track.HasUserPose) Player.ApplyObjects();
                Changed?.Invoke();
            }
        }

        /// <summary>
        /// Stop a playing replay the moment the user takes one of its objects: an object that is
        /// held, or that is no longer where the replay last put it. True when it stopped the
        /// replay. The object is then judged like any other moved object
        /// (<see cref="ObserveObjects"/>). Called before the replay advances.
        /// </summary>
        public bool PauseIfAnObjectIsTaken()
        {
            if (Tracks == null || !Player.IsPlaying) return false;

            foreach (ObjectTrack track in Tracks.Objects)
            {
                if (track.Target == null) continue;
                var grab = track.Target.GetComponent<XRBaseInteractable>();
                // During a push the carried object is off the path the replay knows, with the arm.
                bool taken = (grab != null && grab.isSelected) ||
                             (live == null && !Same(Poses.LocalTo(planningFrame, track.Target.transform), Player.ExpectedPose(track)));
                if (!taken) continue;
                Player.Pause();
                return true;
            }
            return false;
        }

        private static bool Same(Pose a, Pose b) =>
            Vector3.Distance(a.position, b.position) <= ObjectMovedMetres &&
            Quaternion.Angle(a.rotation, b.rotation) <= ObjectMovedDegrees;

        // --- helpers -------------------------------------------------------------------

        private Vector3 EndEffectorPoint() =>
            model.EndEffector != null ? model.EndEffector.position : (model.Root != null ? model.Root.position : Vector3.zero);

        private void Refuse(RefusalCode code, string reason, Vector3 point, Transform subject) =>
            Refused?.Invoke(InteractionRefusal.Refuse(code, reason, point, subject));
    }
}
