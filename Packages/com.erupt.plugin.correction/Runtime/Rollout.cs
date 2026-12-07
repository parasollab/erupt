using System;
using UnityEngine;

namespace Erupt.Plugins.Correction
{
    /// <summary>One object of a <see cref="Rollout"/>: which object of the scene it is and where it was at every step.</summary>
    [Serializable]
    public sealed class RolloutObject
    {
        /// <summary>The object's id in the scene (its environment id; for an imported environment, the name of its rigid body).</summary>
        public string id;
        /// <summary>What the recording called the object. Kept so a saved correction can be read beside the recording.</summary>
        public string name;
        /// <summary>Steps × 7: the object's pose in the robot base frame at every step.</summary>
        public float[] poses;
    }

    /// <summary>
    /// A recorded motion of a robot arm and of the objects around it, sampled at a fixed rate:
    /// the file the correction plugin replays. The layout is flat so that <c>JsonUtility</c>
    /// reads it (see <c>Documentation~/corrections.md</c>).
    /// </summary>
    /// <remarks>
    /// Units and frames are the recording's, not Unity's: metres and radians; poses in the
    /// robot base frame, right-handed with z up, as <c>[x, y, z, qw, qx, qy, qz]</c>.
    /// <see cref="BaseFrame"/> converts.
    /// </remarks>
    [Serializable]
    public sealed class Rollout
    {
        public const string Format = "erupt-rollout";
        public const int Version = 1;
        public const int PoseWidth = 7;

        public string format;
        public int version;
        /// <summary>Names the rollout in the list and in the files of its corrections.</summary>
        public string id;
        public string task;
        /// <summary>What the robot was asked to do.</summary>
        public string prompt;
        /// <summary>Shown with the rollout: what the person correcting it should look for.</summary>
        public string note;
        /// <summary>Where the rollout comes from (policy, start scene, seed). Copied into its corrections.</summary>
        public string source;
        public float rateHz;
        public int steps;
        /// <summary>ROS names of the joints of <see cref="positions"/>: the arm, then any gripper joints.</summary>
        public string[] jointNames;
        /// <summary>Steps × joints: radians, or metres for a prismatic joint.</summary>
        public float[] positions;
        /// <summary>Steps × 7, optional: the pose of the tool point (the grasp point) in the robot base frame.</summary>
        public float[] toolPoses;
        public RolloutObject[] objects;

        public int JointCount => jointNames != null ? jointNames.Length : 0;
        public bool HasToolPoses => toolPoses != null && toolPoses.Length > 0;
        /// <summary>Seconds from the first step to the last.</summary>
        public float Duration => steps > 1 && rateHz > 0f ? (steps - 1) / rateHz : 0f;
        public string DisplayName => string.IsNullOrEmpty(id) ? "rollout" : id;

        /// <summary>
        /// Read a rollout file. False, with what is wrong with it in <paramref name="problem"/>,
        /// for text that is not a rollout or whose arrays do not have the sizes it states.
        /// </summary>
        public static bool TryParse(string json, out Rollout rollout, out string problem)
        {
            rollout = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                problem = "The rollout file is empty.";
                return false;
            }

            Rollout parsed;
            try
            {
                parsed = JsonUtility.FromJson<Rollout>(json);
            }
            catch (ArgumentException e)
            {
                problem = $"The rollout file is not valid JSON ({e.Message}).";
                return false;
            }

            problem = parsed?.Problem();
            if (problem != null) return false;
            parsed.objects ??= Array.Empty<RolloutObject>();
            rollout = parsed;
            return true;
        }

        private string Problem()
        {
            if (format != Format) return $"This is not a rollout file (format '{format}', expected '{Format}').";
            if (version != Version) return $"This rollout file is version {version}; this plugin reads version {Version}.";
            if (steps < 2) return "The rollout has fewer than two steps.";
            if (rateHz <= 0f) return "The rollout does not say how many steps it has per second.";
            if (JointCount == 0) return "The rollout names no joints.";
            if (positions == null || positions.Length != steps * JointCount)
                return $"The rollout has {positions?.Length ?? 0} joint values where {steps} steps of {JointCount} joints need {steps * JointCount}.";
            if (HasToolPoses && toolPoses.Length != steps * PoseWidth)
                return $"The rollout has {toolPoses.Length} tool pose values where {steps} steps need {steps * PoseWidth}.";
            if (objects != null)
                foreach (RolloutObject o in objects)
                {
                    if (o == null || string.IsNullOrEmpty(o.id)) return "The rollout has an object without an id.";
                    if (o.poses == null || o.poses.Length != steps * PoseWidth)
                        return $"Object '{o.id}' has {o.poses?.Length ?? 0} pose values where {steps} steps need {steps * PoseWidth}.";
                }
            return null;
        }
    }

    /// <summary>
    /// Between a pose of a recording (robot base frame, right-handed, z up,
    /// <c>[x, y, z, qw, qx, qy, qz]</c>) and the same pose in Unity, local to the robot's
    /// planning frame. The same change of axes as <c>Erupt.Ros.RosUnityConversion</c>.
    /// </summary>
    public static class BaseFrame
    {
        /// <summary>Row <paramref name="row"/> of a flat steps × 7 array, as a Unity pose local to the planning frame.</summary>
        public static Pose ToUnity(float[] poses, int row)
        {
            int at = row * Rollout.PoseWidth;
            var position = new Vector3(poses[at], poses[at + 2], poses[at + 1]);
            float w = poses[at + 3], x = poses[at + 4], y = poses[at + 5], z = poses[at + 6];
            var rotation = new Quaternion(-x, -z, -y, w);
            float magnitude = Mathf.Sqrt(x * x + y * y + z * z + w * w);
            // An all-zero quaternion is an unset orientation; recordings are not always exactly normalised.
            rotation = magnitude > 1e-6f
                ? new Quaternion(rotation.x / magnitude, rotation.y / magnitude, rotation.z / magnitude, rotation.w / magnitude)
                : Quaternion.identity;
            return new Pose(position, rotation);
        }

        /// <summary>A Unity pose local to the planning frame, written as seven values at <paramref name="at"/>.</summary>
        public static void FromUnity(Pose pose, float[] into, int at)
        {
            into[at] = pose.position.x;
            into[at + 1] = pose.position.z;
            into[at + 2] = pose.position.y;
            into[at + 3] = pose.rotation.w;
            into[at + 4] = -pose.rotation.x;
            into[at + 5] = -pose.rotation.z;
            into[at + 6] = -pose.rotation.y;
        }

        /// <summary>A rotation in the planning frame (Unity's axes), as qw, qx, qy, qz of the base frame.</summary>
        public static void RotationFromUnity(Quaternion rotation, float[] into, int at)
        {
            into[at] = rotation.w;
            into[at + 1] = -rotation.x;
            into[at + 2] = -rotation.z;
            into[at + 3] = -rotation.y;
        }

        /// <summary>A Unity vector local to the planning frame, as x, y, z of the base frame.</summary>
        public static Vector3 VectorFromUnity(Vector3 local) => new Vector3(local.x, local.z, local.y);
    }
}
