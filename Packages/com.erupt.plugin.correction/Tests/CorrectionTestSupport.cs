using System;
using System.Collections.Generic;
using UnityEngine;
using Erupt.Interaction;
using Erupt.Robot;

namespace Erupt.Plugins.Correction.Tests
{
    /// <summary>
    /// A robot model with real kinematics and no physics: seven revolute joints as nested
    /// transforms, joint limits, and a finger joint that only holds a value. What the fake
    /// model of the core's test support lacks for these tests is somewhere the end effector
    /// actually is.
    /// </summary>
    public sealed class ChainModel : IRobotModel
    {
        public const float Limit = 2.8f;

        private static readonly Vector3[] Axes =
        {
            Vector3.up, Vector3.right, Vector3.up, Vector3.right, Vector3.up, Vector3.right, Vector3.up
        };
        private static readonly float[] Lengths = { 0.30f, 0.05f, 0.30f, 0.05f, 0.25f, 0.05f, 0.10f };

        private readonly string[] armNames, stateNames;
        private readonly Transform[] joints;
        private readonly float[] positions;

        public Transform Root { get; }
        public Transform EndEffector { get; }
        public IReadOnlyList<string> JointNames => armNames;
        public IJointLimits Limits { get; }
        public string FingerName { get; }
        public int ControlTakenCount { get; private set; }
        /// <summary>How often the joints were written.</summary>
        public int Writes { get; private set; }

        public event Action ControlTaken;

        /// <param name="prefix">Before every joint name, as the joints of several robots in one scene have.</param>
        public ChainModel(string prefix = "")
        {
            Root = new GameObject(prefix + "chain").transform;
            armNames = new string[Axes.Length];
            joints = new Transform[Axes.Length];
            var limits = new List<JointLimit>();

            Transform parent = Root;
            for (int j = 0; j < Axes.Length; j++)
            {
                armNames[j] = $"{prefix}j{j + 1}";
                joints[j] = new GameObject(armNames[j]).transform;
                joints[j].SetParent(parent, false);
                joints[j].localPosition = j == 0 ? Vector3.zero : Vector3.up * Lengths[j - 1];
                limits.Add(new JointLimit(armNames[j], JointKind.Revolute, -Limit, Limit));
                parent = joints[j];
            }
            EndEffector = new GameObject(prefix + "tool link").transform;
            EndEffector.SetParent(parent, false);
            EndEffector.localPosition = Vector3.up * Lengths[^1];

            FingerName = prefix + "finger";
            limits.Add(new JointLimit(FingerName, JointKind.Prismatic, 0f, 0.04f));
            Limits = new JointLimitModel(limits);

            stateNames = new string[armNames.Length + 1];
            armNames.CopyTo(stateNames, 0);
            stateNames[^1] = FingerName;
            positions = new float[stateNames.Length];
        }

        public void Destroy()
        {
            if (Root != null) UnityEngine.Object.DestroyImmediate(Root.gameObject);
        }

        public bool TryGetJointAngle(string jointName, out float positionRadians)
        {
            int at = Array.IndexOf(stateNames, jointName);
            positionRadians = at >= 0 ? positions[at] : 0f;
            return at >= 0;
        }

        public string[] GetJointStateNames() => (string[])stateNames.Clone();
        public float[] GetJointStatePositions() => (float[])positions.Clone();

        public JointWriteReport ApplyJointState(string[] names, double[] values)
        {
            Writes++;
            var report = new JointWriteReport.Builder();
            for (int i = 0; i < Math.Min(names.Length, values.Length); i++)
            {
                int at = Array.IndexOf(stateNames, names[i]);
                if (at < 0)
                {
                    report.Unknown(names[i]);
                    continue;
                }
                positions[at] = Limits.Clamp(names[i], (float)values[i]);
                report.Wrote(names[i], (float)values[i], positions[at]);
                if (at < joints.Length)
                    joints[at].localRotation = Quaternion.AngleAxis(positions[at] * Mathf.Rad2Deg, Axes[at]);
            }
            return report.Build();
        }

        public JointWriteReport ApplyJointState(IList<string> names, IList<float> values)
        {
            var n = new string[names.Count];
            var v = new double[values.Count];
            names.CopyTo(n, 0);
            for (int i = 0; i < v.Length; i++) v[i] = values[i];
            return ApplyJointState(n, v);
        }

        public bool TryGetJointLink(string jointName, out Transform link)
        {
            int at = Array.IndexOf(armNames, jointName);
            link = at >= 0 ? joints[at] : null;
            return at >= 0;
        }

        public InteractionRefusal TrySolveToTarget(Vector3 targetPosition) => InteractionRefusal.None;
        public InteractionRefusal TryNudgeJoint(ArticulationBody joint, float deltaRadians) => InteractionRefusal.None;
        public Transform FindLinkTransform(string linkName) => EndEffector;

        public bool TryFindLinkTransform(string linkName, out Transform link)
        {
            link = EndEffector;
            return true;
        }

        public void BeginInteraction() => TakeControl();
        public void EndInteraction() { }

        public void TakeControl()
        {
            ControlTakenCount++;
            ControlTaken?.Invoke();
        }
    }

    /// <summary>Rollouts made for a <see cref="ChainModel"/>, with objects to go with them.</summary>
    public static class TestRollouts
    {
        public const int Steps = 81;
        public const float Rate = 20f;
        /// <summary>The steps over which the tool carries the cup.</summary>
        public const int PickStep = 20, PlaceStep = 60;
        /// <summary>The tool point in the end-effector link.</summary>
        public static readonly Pose Tool = new Pose(new Vector3(0f, 0.08f, 0f), Quaternion.Euler(0f, 30f, 0f));

        public const string Cup = "TestCup", Vase = "TestVase";

        /// <summary>The arm's joints at a step: an arm bent and twisted at every joint (so it can move every way) that swings round and reaches out and back.</summary>
        public static double[] JointsAt(int step)
        {
            float t = step / (float)(Steps - 1);
            return new double[]
            {
                -0.6 + 1.2 * t, 0.7 + 0.2 * Mathf.Sin(Mathf.PI * t), 0.6 + 0.3 * t, 0.9 - 0.2 * Mathf.Sin(Mathf.PI * t),
                0.7, 0.6, 0.4 + 0.1 * t
            };
        }

        /// <summary>
        /// A rollout of the model: the arm swings, a cup is carried from <see cref="PickStep"/> to
        /// <see cref="PlaceStep"/> and stands still before and after, and a vase never moves.
        /// The joint names are the model's with <paramref name="rosPrefix"/> in place of
        /// <paramref name="localPrefix"/> (what a ROS side would call them).
        /// </summary>
        public static Rollout For(ChainModel model, Transform planningFrame, bool toolPoses = true,
                                  string localPrefix = "", string rosPrefix = "", string id = "swing")
        {
            int arm = model.JointNames.Count;
            var names = new string[arm + 1];
            for (int j = 0; j < arm; j++) names[j] = Renamed(model.JointNames[j], localPrefix, rosPrefix);
            names[arm] = Renamed(model.FingerName, localPrefix, rosPrefix);

            var rollout = new Rollout
            {
                format = Rollout.Format,
                version = Rollout.Version,
                id = id,
                task = "Swing",
                prompt = "Carry the cup across.",
                note = "Keep the cup away from the vase.",
                source = "test",
                rateHz = Rate,
                steps = Steps,
                jointNames = names,
                positions = new float[Steps * names.Length],
                toolPoses = toolPoses ? new float[Steps * Rollout.PoseWidth] : null
            };

            var localNames = new string[arm];
            for (int j = 0; j < arm; j++) localNames[j] = model.JointNames[j];
            var tool = new Pose[Steps];
            for (int step = 0; step < Steps; step++)
            {
                double[] q = JointsAt(step);
                for (int j = 0; j < arm; j++) rollout.positions[step * names.Length + j] = (float)q[j];
                bool closed = step >= PickStep && step <= PlaceStep;
                rollout.positions[step * names.Length + arm] = closed ? 0.01f : 0.04f;

                model.ApplyJointState(localNames, q);
                tool[step] = Poses.Compose(Poses.LocalTo(planningFrame, model.EndEffector), Tool);
                if (toolPoses) BaseFrame.FromUnity(tool[step], rollout.toolPoses, step * Rollout.PoseWidth);
            }

            // Without tool poses in the file the tool point is the end-effector link itself.
            var carrier = new Pose[Steps];
            for (int step = 0; step < Steps; step++)
                carrier[step] = toolPoses ? tool[step] : Poses.Compose(tool[step], Poses.Inverse(Tool));

            var cupInTool = new Pose(new Vector3(0.02f, 0.05f, 0f), Quaternion.Euler(10f, 0f, 0f));
            var cup = new RolloutObject { id = Cup, name = "cup", poses = new float[Steps * Rollout.PoseWidth] };
            var vase = new RolloutObject { id = Vase, name = "vase", poses = new float[Steps * Rollout.PoseWidth] };
            var vasePose = new Pose(new Vector3(0.4f, 0.1f, 0.3f), Quaternion.Euler(0f, 45f, 0f));
            for (int step = 0; step < Steps; step++)
            {
                int held = Mathf.Clamp(step, PickStep, PlaceStep);
                BaseFrame.FromUnity(Poses.Compose(carrier[held], cupInTool), cup.poses, step * Rollout.PoseWidth);
                BaseFrame.FromUnity(vasePose, vase.poses, step * Rollout.PoseWidth);
            }
            rollout.objects = new[] { cup, vase };
            return rollout;
        }

        private static string Renamed(string local, string localPrefix, string rosPrefix) =>
            !string.IsNullOrEmpty(localPrefix) && local.StartsWith(localPrefix, StringComparison.Ordinal)
                ? rosPrefix + local.Substring(localPrefix.Length)
                : local;

        public static string Json(Rollout rollout) => JsonUtility.ToJson(rollout);

        public static TextAsset Asset(Rollout rollout) => new TextAsset(Json(rollout)) { name = rollout.id };
    }
}
