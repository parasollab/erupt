using UnityEngine;
using RosMessageTypes.Geometry;

namespace Erupt.Ros
{
    /// <summary>
    /// The scene's ROS ↔ Unity convention: in a planning frame, ROS (x, y, z) is Unity (x, z, y)
    /// (Unity's Y is up, ROS's z is up; x is shared).
    /// </summary>
    /// <remarks>
    /// Swapping two axes mirrors space, so an orientation is not converted by swapping its
    /// components alone: a rotation by θ about an axis becomes a rotation by −θ about the swapped
    /// axis. For a quaternion (x, y, z, w) that is (−x, −z, −y, w), and the same formula goes
    /// both ways. (This used to go through Euler angles and three rotation matrices, which gave
    /// the same rotation but lost up to a few hundredths of a degree near a 90° pitch.)
    /// Robot links are a different matter: the URDF importer lays them out in the connector's
    /// FLU convention; <see cref="LinkToWorldConvention"/> and <see cref="WorldConventionToLink"/>
    /// are the bridge.
    /// </remarks>
    public static class RosUnityConversion
    {
        // Link transforms come from the URDF importer and are FLU; poses converted here are in
        // the world convention (ROS x,y,z -> Unity x,z,y). The two differ by a fixed quarter
        // turn about Unity Y.
        private static readonly Quaternion WorldConventionFromLink = Quaternion.Euler(0f, -90f, 0f);
        private static readonly Quaternion LinkFromWorldConvention = Quaternion.Euler(0f, 90f, 0f);

        /// <summary>
        /// The rotation of the Unity frame that stands for a robot link's ROS frame in the world
        /// convention, from the rotation of the link's transform: a ROS pose relative to the
        /// link, converted with this class, is a Unity pose relative to (the link's position,
        /// this rotation).
        /// </summary>
        public static Quaternion LinkToWorldConvention(Quaternion linkRotation) => linkRotation * WorldConventionFromLink;

        /// <summary>
        /// The rotation a robot link's transform has when the link's ROS frame has the
        /// orientation <paramref name="rotation"/> (a ROS orientation converted with
        /// <see cref="RosToUnityQuaternion"/>, in Unity world or planning-frame terms).
        /// The inverse of <see cref="LinkToWorldConvention"/>.
        /// </summary>
        public static Quaternion WorldConventionToLink(Quaternion rotation) => rotation * LinkFromWorldConvention;

        public static PointMsg UnityToRosPosition(Vector3 pos)
        {
            return new PointMsg(pos.x, pos.z, pos.y); // Unity Y → ROS Z
        }

        public static QuaternionMsg UnityToRosQuaternion(Quaternion q)
        {
            return new QuaternionMsg(-q.x, -q.z, -q.y, q.w);
        }

        // ROS → Unity Position
        public static Vector3 RosToUnityPosition(PointMsg pos)
        {
            // Undo UnityToRosPosition: (x, z, y) → (x, y, z)
            return new Vector3((float)pos.x, (float)pos.z, (float)pos.y);
        }

        // ROS → Unity Quaternion
        public static Quaternion RosToUnityQuaternion(QuaternionMsg qMsg)
        {
            // An all-zero quaternion is an unset orientation: identity.
            if (qMsg == null || (qMsg.x == 0 && qMsg.y == 0 && qMsg.z == 0 && qMsg.w == 0)) return Quaternion.identity;
            var q = new Quaternion(-(float)qMsg.x, -(float)qMsg.z, -(float)qMsg.y, (float)qMsg.w);
            // ROS senders are not always exactly normalised; Unity wants unit quaternions.
            float magnitude = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return magnitude > 1e-6f ? new Quaternion(q.x / magnitude, q.y / magnitude, q.z / magnitude, q.w / magnitude) : Quaternion.identity;
        }
    }
}
