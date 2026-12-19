using UnityEngine;
using RosMessageTypes.Geometry;
using Erupt.Ros;

namespace Erupt.Plugins.Grasp
{
    /// <summary>
    /// Where a grasp from the ROS side is in the scene. A grasp arrives as two poses in the
    /// robot's planning frame: the gripper's grasp frame (origin at the gripper's base, ROS +Z
    /// the approach direction, ROS +X the direction the fingers close along), and the pose of
    /// one of the robot's links.
    /// </summary>
    public static class GraspPoses
    {
        /// <summary>
        /// A ROS pose in a planning frame as a Unity world pose, in the world convention
        /// (<see cref="RosUnityConversion"/>): ROS x, y, z of the posed frame are the Unity
        /// directions right, forward, up of the result.
        /// </summary>
        public static Pose ToWorld(PoseMsg pose, Transform planningFrame)
        {
            Vector3 position = pose != null ? RosUnityConversion.RosToUnityPosition(pose.position) : Vector3.zero;
            Quaternion rotation = pose != null ? RosUnityConversion.RosToUnityQuaternion(pose.orientation) : Quaternion.identity;
            if (planningFrame == null) return new Pose(position, rotation);
            return new Pose(planningFrame.TransformPoint(position), planningFrame.rotation * rotation);
        }

        /// <summary>
        /// The pose a robot link's transform has when the link's ROS frame is at
        /// <paramref name="linkPose"/> in the planning frame. Link transforms are laid out
        /// differently from other poses (<see cref="RosUnityConversion.WorldConventionToLink"/>).
        /// </summary>
        public static Pose LinkToWorld(PoseMsg linkPose, Transform planningFrame)
        {
            Pose world = ToWorld(linkPose, planningFrame);
            return new Pose(world.position, RosUnityConversion.WorldConventionToLink(world.rotation));
        }

        /// <summary>The direction the gripper approaches along (ROS +Z of the grasp frame), for a grasp from <see cref="ToWorld"/>.</summary>
        public static Vector3 Approach(Pose grasp) => grasp.rotation * Vector3.up;

        /// <summary>The direction the fingers close along (ROS +X of the grasp frame).</summary>
        public static Vector3 Closing(Pose grasp) => grasp.rotation * Vector3.right;

        /// <summary>The point midway between the fingertips: <paramref name="depth"/> along the approach.</summary>
        public static Vector3 Fingertips(Pose grasp, float depth) => grasp.position + depth * Approach(grasp);
    }
}
