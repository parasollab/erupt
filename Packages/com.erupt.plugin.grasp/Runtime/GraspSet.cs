using System.Collections.Generic;
using UnityEngine;
using Erupt.Robot;

namespace Erupt.Plugins.Grasp
{
    /// <summary>One candidate grasp of an object, as the robot's ROS side proposed it.</summary>
    public sealed class GraspCandidate
    {
        /// <summary>The gripper's grasp frame in the scene (see <see cref="GraspPoses"/>).</summary>
        public Pose Grasp;
        /// <summary>The pose the transform of the robot's end-effector link has at this grasp.</summary>
        public Pose Link;
        /// <summary>How good the generator thinks the grasp is, 0 to 1.</summary>
        public float Score;
        /// <summary>The arm can put the gripper there.</summary>
        public bool Reachable;
        /// <summary>Why not, when it cannot.</summary>
        public string Reason = "";
        /// <summary>The arm's joints at this grasp, in the robot's own names; empty when not reachable.</summary>
        public string[] Joints = System.Array.Empty<string>();
        public double[] Positions = System.Array.Empty<double>();
    }

    /// <summary>
    /// The grasps on show for one object, for one robot's gripper, and which of them is chosen.
    /// They hold for the object and the robot's base where they were when the grasps were made.
    /// </summary>
    public sealed class GraspSet
    {
        public RobotInstance Robot;
        public GameObject Object;
        public string ObjectId = "";
        /// <summary>The name the grasp model knows the gripper by.</summary>
        public string Gripper = "";
        /// <summary>Gap between the open fingers, and distance from the gripper's base to its fingertips (metres).</summary>
        public float Width, Depth;
        /// <summary>Reachable grasps first, each group best first.</summary>
        public readonly List<GraspCandidate> Grasps = new();
        public int ChosenIndex;

        // Where the object was when the grasps were made.
        internal Vector3 ObjectPosition;
        internal Quaternion ObjectRotation = Quaternion.identity;
        internal Vector3 ObjectScale = Vector3.one;

        public int Count => Grasps.Count;
        public GraspCandidate Chosen => ChosenIndex >= 0 && ChosenIndex < Grasps.Count ? Grasps[ChosenIndex] : null;

        public int ReachableCount
        {
            get
            {
                int count = 0;
                foreach (GraspCandidate grasp in Grasps) if (grasp.Reachable) count++;
                return count;
            }
        }

        /// <summary>The object is gone, or is no longer where the grasps were made for it.</summary>
        public bool IsStale(float metres = 0.002f, float degrees = 1f)
        {
            if (Object == null) return true;
            Transform t = Object.transform;
            return (t.position - ObjectPosition).sqrMagnitude > metres * metres
                || Quaternion.Angle(t.rotation, ObjectRotation) > degrees
                || (t.lossyScale - ObjectScale).sqrMagnitude > 1e-6f;
        }
    }
}
