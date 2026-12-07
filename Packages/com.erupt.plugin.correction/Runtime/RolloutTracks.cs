using System;
using System.Collections.Generic;
using UnityEngine;
using Erupt.Robot;

namespace Erupt.Plugins.Correction
{
    /// <summary>Pose arithmetic on Unity poses of one frame.</summary>
    public static class Poses
    {
        /// <summary>The pose <paramref name="child"/>, given in the frame of <paramref name="parent"/>, in the parent's own frame.</summary>
        public static Pose Compose(Pose parent, Pose child) =>
            new Pose(parent.position + parent.rotation * child.position, parent.rotation * child.rotation);

        public static Pose Inverse(Pose pose)
        {
            Quaternion inverse = Quaternion.Inverse(pose.rotation);
            return new Pose(inverse * -pose.position, inverse);
        }

        /// <summary><paramref name="pose"/> as seen from <paramref name="frame"/> (both in one frame).</summary>
        public static Pose Relative(Pose frame, Pose pose) => Compose(Inverse(frame), pose);

        public static Pose Lerp(Pose a, Pose b, float t) =>
            new Pose(Vector3.LerpUnclamped(a.position, b.position, t), Quaternion.SlerpUnclamped(a.rotation, b.rotation, t));

        /// <summary>A world transform as a pose local to <paramref name="frame"/> (a frame without scale).</summary>
        public static Pose LocalTo(Transform frame, Transform world) => LocalTo(frame, new Pose(world.position, world.rotation));

        public static Pose LocalTo(Transform frame, Pose world) => frame == null
            ? world
            : new Pose(frame.InverseTransformPoint(world.position), Quaternion.Inverse(frame.rotation) * world.rotation);

        public static Pose ToWorld(Transform frame, Pose local) => frame == null
            ? local
            : new Pose(frame.TransformPoint(local.position), frame.rotation * local.rotation);
    }

    /// <summary>One object of a loaded rollout: its recorded path, its path after the corrections, and the object in the scene.</summary>
    public sealed class ObjectTrack
    {
        public RolloutObject Source { get; internal set; }
        /// <summary>The object in the scene; null when the scene has no object of that id.</summary>
        public GameObject Target { get; internal set; }
        /// <summary>The recorded poses, local to the planning frame.</summary>
        public Pose[] Planned { get; internal set; }
        /// <summary>The poses after the pushes: a carried object goes where the corrected tool takes it.</summary>
        public Pose[] Corrected { get; internal set; }
        /// <summary>Per step: the object moves with the tool (it is being carried).</summary>
        public bool[] Carried { get; internal set; }
        /// <summary>The object changes place during the rollout, so the user cannot put it somewhere else.</summary>
        public bool MovesInRollout { get; internal set; }
        /// <summary>The user moved this object: it stays at <see cref="UserPose"/> for the whole replay.</summary>
        public bool HasUserPose { get; internal set; }
        public Pose UserPose { get; internal set; }
    }

    /// <summary>
    /// A rollout made ready for one robot: joint names in the robot's own naming, the tool
    /// path and the object paths as Unity poses local to the robot's planning frame, and a
    /// second copy of everything that the corrections change.
    /// </summary>
    public sealed class RolloutTracks
    {
        // An object is carried over a stretch when it keeps its place relative to the tool
        // (within these, from one step to the next) while the tool travels at least this far.
        private const float CarriedSlipMetres = 0.003f;
        private const float CarriedSlipDegrees = 2f;
        private const float CarriedTravelMetres = 0.05f;
        private const float MovedMetres = 0.005f;
        private const float MovedDegrees = 3f;
        // The tool point has to keep its place in the end-effector link for the rollout to be of this robot.
        private const float ToolOffsetMetres = 0.01f;
        private const float ToolOffsetDegrees = 3f;
        private const int ToolOffsetSamples = 12;

        public Rollout Rollout { get; private set; }
        public int Steps => Rollout.steps;
        public int JointCount => Rollout.JointCount;
        public float RateHz => Rollout.rateHz;
        public float Duration => Rollout.Duration;

        /// <summary>The rollout's joints under the names the robot model knows them by.</summary>
        public string[] LocalJointNames { get; private set; }
        /// <summary>Which of the rollout's joints are joints of the arm (the ones a push may change).</summary>
        public int[] ArmColumns { get; private set; }
        public float[] PlannedJoints => Rollout.positions;
        public float[] CorrectedJoints { get; private set; }
        /// <summary>The tool point at every step, local to the planning frame.</summary>
        public Pose[] PlannedTool { get; private set; }
        public Pose[] CorrectedTool { get; private set; }
        /// <summary>The tool point in the end-effector link's frame; identity when the file has no tool poses.</summary>
        public Pose ToolInEndEffector { get; private set; }
        public ObjectTrack[] Objects { get; private set; }
        /// <summary>Ids of the rollout's objects that the scene does not have.</summary>
        public IReadOnlyList<string> MissingObjects => missingObjects;
        /// <summary>Joints the rollout takes past the robot's limits, and by how much at worst (the replay stays inside them).</summary>
        public IReadOnlyList<(string joint, float excess)> OutsideLimits => outsideLimits;

        private readonly List<string> missingObjects = new();
        private readonly List<(string joint, float excess)> outsideLimits = new();

        private RolloutTracks() { }

        public float TimeOf(int step) => step / RateHz;
        public int StepAt(float time) => Mathf.Clamp(Mathf.RoundToInt(time * RateHz), 0, Steps - 1);

        /// <summary>The corrected joint values of one step, in the order of <see cref="LocalJointNames"/>.</summary>
        public void CorrectedRow(int step, double[] into)
        {
            int at = step * JointCount;
            for (int j = 0; j < JointCount; j++) into[j] = CorrectedJoints[at + j];
        }

        /// <summary>The end-effector link's pose (local to the planning frame) that puts the tool point at <paramref name="tool"/>.</summary>
        public Pose EndEffectorFor(Pose tool) => Poses.Compose(tool, Poses.Inverse(ToolInEndEffector));

        /// <summary>
        /// Make a rollout ready for a robot. Null, with the reason in <paramref name="problem"/>,
        /// when the rollout moves joints the robot does not have or was recorded with a
        /// different robot model. Moves the robot (it works the tool point out by posing the
        /// arm); the caller puts the arm where it wants it afterwards.
        /// </summary>
        /// <param name="names">The robot's name map, for a robot whose joints are prefixed in Unity.</param>
        /// <param name="findObject">The object of the scene with a given id, or null.</param>
        public static RolloutTracks Build(Rollout rollout, IRobotModel model, Transform planningFrame, RobotNameMap names,
                                          Func<string, GameObject> findObject, out string problem)
        {
            problem = null;
            if (rollout == null || model == null)
            {
                problem = "There is no rollout or no robot to play it on.";
                return null;
            }

            var tracks = new RolloutTracks { Rollout = rollout };
            names ??= RobotNameMap.Identity;
            tracks.LocalJointNames = names.ToLocal(rollout.jointNames);

            var known = new HashSet<string>(model.GetJointStateNames() ?? Array.Empty<string>());
            var unknown = new List<string>();
            foreach (string joint in tracks.LocalJointNames)
                if (!known.Contains(joint)) unknown.Add(joint);
            if (unknown.Count > 0)
            {
                problem = $"This rollout moves joints this robot does not have: {string.Join(", ", unknown)}.";
                return null;
            }

            var arm = new List<int>();
            var armJoints = new HashSet<string>(model.JointNames);
            for (int j = 0; j < tracks.JointCount; j++)
                if (armJoints.Contains(tracks.LocalJointNames[j])) arm.Add(j);
            tracks.ArmColumns = arm.ToArray();

            tracks.CorrectedJoints = (float[])rollout.positions.Clone();
            tracks.FindOutsideLimits(model);

            if (!tracks.BuildToolPath(model, planningFrame, out problem)) return null;
            tracks.BuildObjects(findObject);
            return tracks;
        }

        private void FindOutsideLimits(IRobotModel model)
        {
            IJointLimits limits = model.Limits;
            if (limits == null) return;
            for (int j = 0; j < JointCount; j++)
            {
                if (!limits.TryGet(LocalJointNames[j], out JointLimit limit)) continue;
                float tolerance = JointLimitTolerance.Default.For(limit.Kind);
                float worst = 0f;
                for (int step = 0; step < Steps; step++)
                    worst = Mathf.Max(worst, (float)limit.Excess(PlannedJoints[step * JointCount + j]));
                if (worst > tolerance) outsideLimits.Add((LocalJointNames[j], worst));
            }
        }

        // With tool poses in the file, the tool point's place in the end-effector link is read
        // off a few steps (and has to be the same at all of them); without, the tool point is
        // the end-effector link and its path is worked out by posing the arm at every step.
        private bool BuildToolPath(IRobotModel model, Transform planningFrame, out string problem)
        {
            problem = null;
            PlannedTool = new Pose[Steps];
            ToolInEndEffector = Pose.identity;
            Transform endEffector = model.EndEffector;
            var row = new double[JointCount];

            if (!Rollout.HasToolPoses)
            {
                for (int step = 0; step < Steps; step++)
                {
                    CorrectedRow(step, row);
                    model.ApplyJointState(LocalJointNames, row);
                    PlannedTool[step] = endEffector != null ? Poses.LocalTo(planningFrame, endEffector) : Pose.identity;
                }
            }
            else
            {
                for (int step = 0; step < Steps; step++) PlannedTool[step] = BaseFrame.ToUnity(Rollout.toolPoses, step);

                if (endEffector != null)
                {
                    int samples = Mathf.Min(ToolOffsetSamples, Steps);
                    for (int s = 0; s < samples; s++)
                    {
                        int step = samples > 1 ? Mathf.RoundToInt(s * (Steps - 1) / (float)(samples - 1)) : 0;
                        CorrectedRow(step, row);
                        model.ApplyJointState(LocalJointNames, row);
                        Pose offset = Poses.Relative(Poses.LocalTo(planningFrame, endEffector), PlannedTool[step]);
                        if (s == 0)
                        {
                            ToolInEndEffector = offset;
                            continue;
                        }
                        float apart = Vector3.Distance(offset.position, ToolInEndEffector.position);
                        float turned = Quaternion.Angle(offset.rotation, ToolInEndEffector.rotation);
                        if (apart > ToolOffsetMetres || turned > ToolOffsetDegrees)
                        {
                            problem = "This rollout was not recorded with this robot model: with its joint angles the tool " +
                                      $"is not where the rollout says it was (off by {apart * 100f:0.#} cm and {turned:0.#}° at {TimeOf(step):0.0} s).";
                            return false;
                        }
                    }
                }
            }

            CorrectedTool = (Pose[])PlannedTool.Clone();
            return true;
        }

        private void BuildObjects(Func<string, GameObject> findObject)
        {
            var sources = Rollout.objects ?? Array.Empty<RolloutObject>();
            Objects = new ObjectTrack[sources.Length];
            for (int o = 0; o < sources.Length; o++)
            {
                var planned = new Pose[Steps];
                for (int step = 0; step < Steps; step++) planned[step] = BaseFrame.ToUnity(sources[o].poses, step);

                var track = new ObjectTrack
                {
                    Source = sources[o],
                    Target = findObject?.Invoke(sources[o].id),
                    Planned = planned,
                    Corrected = (Pose[])planned.Clone(),
                    Carried = FindCarried(planned, PlannedTool),
                    MovesInRollout = Moves(planned)
                };
                if (track.Target == null) missingObjects.Add(sources[o].id);
                Objects[o] = track;
            }
        }

        private static bool Moves(Pose[] poses)
        {
            for (int step = 1; step < poses.Length; step++)
                if (Vector3.Distance(poses[step].position, poses[0].position) > MovedMetres ||
                    Quaternion.Angle(poses[step].rotation, poses[0].rotation) > MovedDegrees)
                    return true;
            return false;
        }

        /// <summary>
        /// The steps at which an object is carried: the stretches over which it keeps its place
        /// relative to the tool while the tool travels. An object that rests while the tool
        /// rests beside it is not carried, and neither is one the tool passes.
        /// </summary>
        public static bool[] FindCarried(Pose[] objectPoses, Pose[] toolPoses)
        {
            int steps = objectPoses.Length;
            var carried = new bool[steps];
            int runStart = -1;
            float travel = 0f;
            Pose previous = Poses.Relative(toolPoses[0], objectPoses[0]);

            for (int step = 1; step <= steps; step++)
            {
                bool attached = false;
                if (step < steps)
                {
                    Pose relative = Poses.Relative(toolPoses[step], objectPoses[step]);
                    attached = Vector3.Distance(relative.position, previous.position) <= CarriedSlipMetres &&
                               Quaternion.Angle(relative.rotation, previous.rotation) <= CarriedSlipDegrees;
                    previous = relative;
                }

                if (attached)
                {
                    if (runStart < 0)
                    {
                        runStart = step - 1;
                        travel = 0f;
                    }
                    travel += Vector3.Distance(toolPoses[step].position, toolPoses[step - 1].position);
                }
                else if (runStart >= 0)
                {
                    if (travel >= CarriedTravelMetres)
                        for (int i = runStart; i < step; i++) carried[i] = true;
                    runStart = -1;
                }
            }
            return carried;
        }

        /// <summary>Forget every push and every object the user moved.</summary>
        public void ResetCorrections()
        {
            Array.Copy(PlannedJoints, CorrectedJoints, PlannedJoints.Length);
            Array.Copy(PlannedTool, CorrectedTool, PlannedTool.Length);
            foreach (ObjectTrack track in Objects)
            {
                Array.Copy(track.Planned, track.Corrected, track.Planned.Length);
                track.HasUserPose = false;
            }
        }
    }
}
