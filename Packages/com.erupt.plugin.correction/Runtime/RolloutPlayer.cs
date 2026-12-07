using System;
using UnityEngine;
using Erupt.Robot;

namespace Erupt.Plugins.Correction
{
    /// <summary>
    /// Shows a loaded rollout at a time the user chooses: plays, pauses and seeks. At that time
    /// it puts the robot's joints (through <see cref="IRobotModel"/>, which keeps the joint
    /// limits) and the rollout's objects where the corrected rollout has them.
    /// </summary>
    /// <remarks>
    /// Objects are written only when the time changes, so that a paused scene can be edited by
    /// hand. The robot is taken from whatever drove it (a mirror of the real robot lets go) when
    /// a rollout is shown, and the replay pauses when something else takes the robot: the user
    /// grabbing it, a plan preview.
    /// </remarks>
    public sealed class RolloutPlayer : IDisposable
    {
        private readonly IRobotModel model;
        private readonly Transform planningFrame;
        private double[] row;
        private bool takingControl;

        public RolloutTracks Tracks { get; private set; }
        /// <summary>Seconds from the start of the rollout.</summary>
        public float Time { get; private set; }
        public bool IsPlaying { get; private set; }
        /// <summary>The step nearest to <see cref="Time"/>.</summary>
        public int Step => Tracks != null ? Tracks.StepAt(Time) : 0;

        /// <summary>The time, the play state or the shown rollout changed.</summary>
        public event Action Changed;
        /// <summary>The replay started playing (true) or stopped (false): paused, sought, at its end, or taken away.</summary>
        public event Action<bool> PlayingChanged;

        public RolloutPlayer(IRobotModel model, Transform planningFrame)
        {
            this.model = model ?? throw new ArgumentNullException(nameof(model));
            this.planningFrame = planningFrame;
            model.ControlTaken += OnControlTaken;
        }

        public void Dispose() => model.ControlTaken -= OnControlTaken;

        /// <summary>Show a rollout from its start, paused. Null shows none.</summary>
        public void Show(RolloutTracks tracks)
        {
            SetPlaying(false);
            Tracks = tracks;
            Time = 0f;
            row = tracks != null ? new double[tracks.JointCount] : null;
            if (tracks != null)
            {
                TakeControl();
                Apply();
            }
            Changed?.Invoke();
        }

        /// <summary>Play from the current time, or from the start when the rollout is at its end.</summary>
        public void Play()
        {
            if (Tracks == null || IsPlaying) return;
            if (Time >= Tracks.Duration) Time = 0f;
            TakeControl();
            Apply();
            SetPlaying(true);
            Changed?.Invoke();
        }

        public void Pause()
        {
            if (!IsPlaying) return;
            SetPlaying(false);
            Changed?.Invoke();
        }

        /// <summary>Go to a time and stay there.</summary>
        public void Seek(float time)
        {
            if (Tracks == null) return;
            SetPlaying(false);
            Time = Mathf.Clamp(time, 0f, Tracks.Duration);
            Apply();
            Changed?.Invoke();
        }

        /// <summary>Go to a step exactly and stay there.</summary>
        public void SeekStep(int step)
        {
            if (Tracks != null) Seek(Tracks.TimeOf(Mathf.Clamp(step, 0, Tracks.Steps - 1)));
        }

        /// <summary>Advance a playing rollout; it stops at its end.</summary>
        public void Tick(float deltaTime)
        {
            if (Tracks == null || !IsPlaying) return;
            Time += Mathf.Max(0f, deltaTime);
            bool ended = Time >= Tracks.Duration;
            if (ended) Time = Tracks.Duration;
            Apply();
            if (ended) SetPlaying(false);
            Changed?.Invoke();
        }

        /// <summary>Put the robot and the objects where the corrected rollout has them at the current time.</summary>
        public void Apply()
        {
            if (Tracks == null) return;
            ApplyJoints();
            ApplyObjects();
        }

        /// <summary>The robot only: the objects stay as they are (the user may be holding one).</summary>
        public void ApplyJoints()
        {
            if (Tracks == null) return;
            Sample(out int a, out int b, out float t);
            int count = Tracks.JointCount;
            float[] joints = Tracks.CorrectedJoints;
            for (int j = 0; j < count; j++)
                row[j] = joints[a * count + j] + (joints[b * count + j] - joints[a * count + j]) * t;
            model.ApplyJointState(Tracks.LocalJointNames, row);
        }

        public void ApplyObjects()
        {
            if (Tracks == null) return;
            Sample(out int a, out int b, out float t);
            foreach (ObjectTrack track in Tracks.Objects)
            {
                if (track.Target == null) continue;
                Pose world = Poses.ToWorld(planningFrame, PoseOf(track, a, b, t));
                track.Target.transform.SetPositionAndRotation(world.position, world.rotation);
            }
        }

        /// <summary>Where the corrected rollout has an object at the current time, local to the planning frame.</summary>
        public Pose ExpectedPose(ObjectTrack track)
        {
            Sample(out int a, out int b, out float t);
            return PoseOf(track, a, b, t);
        }

        /// <summary>Where the corrected rollout has the tool point at the current time, local to the planning frame.</summary>
        public Pose ToolPose()
        {
            Sample(out int a, out int b, out float t);
            return Poses.Lerp(Tracks.CorrectedTool[a], Tracks.CorrectedTool[b], t);
        }

        private static Pose PoseOf(ObjectTrack track, int a, int b, float t) =>
            track.HasUserPose ? track.UserPose : Poses.Lerp(track.Corrected[a], track.Corrected[b], t);

        private void Sample(out int a, out int b, out float t)
        {
            float at = Mathf.Clamp(Time * Tracks.RateHz, 0f, Tracks.Steps - 1);
            a = Mathf.Min(Mathf.FloorToInt(at), Tracks.Steps - 1);
            b = Mathf.Min(a + 1, Tracks.Steps - 1);
            t = at - a;
        }

        private void SetPlaying(bool playing)
        {
            if (IsPlaying == playing) return;
            IsPlaying = playing;
            PlayingChanged?.Invoke(playing);
        }

        private void TakeControl()
        {
            takingControl = true;
            try { model.TakeControl(); }
            finally { takingControl = false; }
        }

        // Something else drives the robot now; the replay must not write over it.
        private void OnControlTaken()
        {
            if (!takingControl) Pause();
        }
    }
}
