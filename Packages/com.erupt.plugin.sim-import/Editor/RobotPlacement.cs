using UnityEngine;

namespace Erupt.Plugins.SimImport.Editor
{
    /// <summary>
    /// Where an ERUPT robot goes so that one of its links coincides with a link of the
    /// simulator's robot.
    /// </summary>
    /// <remarks>
    /// Two conventions meet here. The simulator gives the link's pose in its world (x forward,
    /// z up for a base link), which <see cref="SimConversion"/> turns into ERUPT's world
    /// convention: Unity (x, y, z) = simulator (x, z, y). A robot prefab's links, though, come
    /// from the URDF importer, whose link frames are Unity (x, y, z) = ROS (−y, z, x): the
    /// same physical frame turned a quarter about the vertical. Hence the 90°: a robot that
    /// stands at yaw ψ in the simulator has a Unity yaw of 90° − ψ.
    /// </remarks>
    public static class RobotPlacement
    {
        private static readonly Quaternion ImporterFromWorldConvention = Quaternion.Euler(0f, 90f, 0f);

        /// <summary>
        /// World pose of the ERUPT link that stands for a simulator link at
        /// (<paramref name="simPosition"/>, <paramref name="simRotation"/>), where
        /// <paramref name="origin"/> is the Unity transform of the simulator's world (null = Unity's).
        /// A positive <paramref name="yawOffsetDegrees"/> turns the robot anticlockwise seen
        /// from above, about its own vertical.
        /// </summary>
        public static void LinkPose(Transform origin, float[] simPosition, float[] simRotation, float yawOffsetDegrees,
            out Vector3 position, out Quaternion rotation)
        {
            Vector3 localPosition = SimConversion.Position(simPosition);
            // A yaw of +ψ about the simulator's z is a turn of −ψ about Unity's y.
            Quaternion localRotation = SimConversion.Rotation(simRotation) * Quaternion.Euler(0f, -yawOffsetDegrees, 0f) * ImporterFromWorldConvention;
            position = origin != null ? origin.TransformPoint(localPosition) : localPosition;
            rotation = origin != null ? origin.rotation * localRotation : localRotation;
        }

        /// <summary>
        /// World pose of a robot's root so that its link <paramref name="prefabLink"/> is at the
        /// given pose. Both transforms are read from the prefab (or any instance of it): only
        /// their pose relative to each other matters.
        /// </summary>
        public static void RootPose(Transform prefabRoot, Transform prefabLink, Vector3 linkPosition, Quaternion linkRotation,
            out Vector3 rootPosition, out Quaternion rootRotation)
        {
            Quaternion linkInRoot = Quaternion.Inverse(prefabRoot.rotation) * prefabLink.rotation;
            Vector3 linkOffset = Quaternion.Inverse(prefabRoot.rotation) * (prefabLink.position - prefabRoot.position);
            rootRotation = linkRotation * Quaternion.Inverse(linkInRoot);
            rootPosition = linkPosition - rootRotation * linkOffset;
        }

        /// <summary>The transform called <paramref name="name"/> under <paramref name="root"/> (or the root itself); null if there is none.</summary>
        public static Transform FindLink(Transform root, string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (root.name == name) return root;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }
    }
}
