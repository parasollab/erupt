using UnityEngine;

namespace Erupt.Plugins.SimImport.Editor
{
    /// <summary>
    /// The simulator's frame (right-handed, Z up, metres, the frame of ROS and of the bundle) to
    /// Unity's (left-handed, Y up). ERUPT's world convention, the one
    /// <c>Erupt.Ros.RosUnityConversion</c> applies to collision objects: Unity (x, y, z) is the
    /// simulator's (x, z, y). An imported object therefore reaches MoveIt at the pose it had in
    /// the simulator, relative to wherever the robot's planning frame is.
    /// </summary>
    public static class SimConversion
    {
        public static Vector3 Position(float[] p) => new Vector3(p[0], p[2], p[1]);

        public static Quaternion Rotation(float[] q)
        {
            var rotation = new Quaternion(-q[0], -q[2], -q[1], q[3]);
            float magnitude = Mathf.Sqrt(Quaternion.Dot(rotation, rotation));
            if (magnitude < 1e-6f) return Quaternion.identity;
            return new Quaternion(rotation.x / magnitude, rotation.y / magnitude, rotation.z / magnitude, rotation.w / magnitude);
        }

        /// <summary>Extents along the simulator's x, y, z as extents along Unity's x, y, z.</summary>
        public static Vector3 Extents(float[] size) => new Vector3(size[0], size[2], size[1]);

        /// <summary>
        /// Local scale of the Unity primitive that is the bundle primitive <paramref name="shape"/>
        /// of <paramref name="size"/>: Unity's cube is 1 m wide, its sphere 1 m across, its
        /// cylinder 1 m across and 2 m tall along Y (the simulator's Z after the axis swap).
        /// </summary>
        public static Vector3 PrimitiveScale(string shape, float[] size)
        {
            switch (shape)
            {
                case "sphere": return Vector3.one * size[0];
                case "cylinder": return new Vector3(size[0], size[2] * 0.5f, size[0]);
                default: return Extents(size);
            }
        }
    }
}
