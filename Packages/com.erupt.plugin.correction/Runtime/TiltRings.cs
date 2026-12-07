using UnityEngine;
using Erupt.Robot;
using Erupt.Ui;

namespace Erupt.Plugins.Correction
{
    /// <summary>
    /// Three rings around the tool point of a robot whose replay stands still, one for each
    /// axis of the robot's planning frame. Dragging a ring turns the tool about that axis: the
    /// way to correct the tilt of what the robot carries. An in-world widget (Guidelines
    /// Part 2): a spatial control on spatial data, where the data is.
    /// </summary>
    /// <remarks>
    /// A ring is drawn as a line and caught by the pointer through a chain of small trigger
    /// spheres. Triggers, because a solid collider around the gripper would push the arm.
    /// The rings are marked as the robot's own, so that a drag which starts on one is not taken
    /// for a drag of the end-effector handle behind it.
    /// </remarks>
    public sealed class TiltRings : IWorldWidget
    {
        // Not red and green: those are the recorded and the corrected path.
        private static readonly Color[] Colors =
        {
            new(0.92f, 0.32f, 0.86f, 1f), new(0.98f, 0.62f, 0.14f, 1f), new(0.25f, 0.55f, 0.98f, 1f)
        };
        private static readonly Vector3[] Axes = { Vector3.right, Vector3.up, Vector3.forward };
        private const int Segments = 64;
        private const int Catchers = 28;
        private const float LineWidth = 0.006f;
        // A drag seen nearly edge-on to the ring says nothing about the angle.
        private const float SmallestSlant = 0.15f;

        private readonly GameObject root;
        private readonly GameObject[] rings = new GameObject[3];

        public string Id { get; }
        public GameObject GameObject => root;
        public float Radius { get; }
        public bool Visible => root.activeSelf;
        public Vector3 Center => root.transform.position;

        /// <param name="owner">The robot the rings belong to.</param>
        /// <param name="radius">The rings' radius in metres: wide enough to clear the gripper and what it carries.</param>
        public TiltRings(string id, RobotInstance owner, float radius)
        {
            Id = id;
            Radius = radius;
            root = new GameObject($"Tilt rings ({id})");
            RobotOwned.Mark(root, owner);

            Shader shader = Shader.Find("Sprites/Default");
            for (int axis = 0; axis < 3; axis++) rings[axis] = Ring(axis, shader);
            root.SetActive(false);
        }

        private GameObject Ring(int axis, Shader shader)
        {
            var go = new GameObject(axis == 0 ? "Turn about x" : axis == 1 ? "Turn about y" : "Turn about z");
            go.transform.SetParent(root.transform, false);
            // The ring lies in the plane across its axis.
            go.transform.localRotation = Quaternion.FromToRotation(Vector3.up, Axes[axis]);

            var line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = false;
            line.loop = true;
            line.widthMultiplier = LineWidth;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            if (shader != null) line.material = new Material(shader);
            line.startColor = Colors[axis];
            line.endColor = Colors[axis];
            line.sortingOrder = 2;
            line.positionCount = Segments;
            for (int i = 0; i < Segments; i++)
            {
                float angle = i * 2f * Mathf.PI / Segments;
                line.SetPosition(i, new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * Radius);
            }

            float catcher = Mathf.Max(0.012f, Radius * Mathf.PI / Catchers);
            for (int i = 0; i < Catchers; i++)
            {
                float angle = i * 2f * Mathf.PI / Catchers;
                var sphere = go.AddComponent<SphereCollider>();
                sphere.isTrigger = true;
                sphere.radius = catcher;
                sphere.center = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * Radius;
            }
            return go;
        }

        /// <summary>Show the rings around a point, turned as the planning frame is; or hide them.</summary>
        public void Place(bool visible, Vector3 center, Quaternion frameRotation)
        {
            if (root.activeSelf != visible) root.SetActive(visible);
            if (visible) root.transform.SetPositionAndRotation(center, frameRotation);
        }

        /// <summary>The axis (in the world) of the ring a pointer hit; false for anything that is not one of these rings.</summary>
        public bool TryGetAxis(Collider hit, out Vector3 worldAxis)
        {
            worldAxis = Vector3.zero;
            if (hit == null) return false;
            for (int axis = 0; axis < 3; axis++)
            {
                if (hit.gameObject != rings[axis]) continue;
                worldAxis = root.transform.rotation * Axes[axis];
                return true;
            }
            return false;
        }

        /// <summary>
        /// How far a pointer has gone round an axis, in degrees: from where the ray it started
        /// with crosses the ring's plane to where the ray it has now does. False when either
        /// ray runs nearly along the plane, where a small move of the hand is any angle.
        /// </summary>
        public static bool TryAngle(Vector3 center, Vector3 axis, Ray from, Ray to, out float degrees)
        {
            degrees = 0f;
            if (!TryCross(center, axis, from, out Vector3 start) || !TryCross(center, axis, to, out Vector3 now)) return false;
            if (start.sqrMagnitude < 1e-8f || now.sqrMagnitude < 1e-8f) return false;
            degrees = Vector3.SignedAngle(start, now, axis);
            return true;
        }

        // Where a ray crosses the plane through the centre across the axis, seen from the centre.
        private static bool TryCross(Vector3 center, Vector3 axis, Ray ray, out Vector3 fromCenter)
        {
            fromCenter = Vector3.zero;
            float slant = Vector3.Dot(ray.direction, axis);
            if (Mathf.Abs(slant) < SmallestSlant) return false;
            float along = Vector3.Dot(center - ray.origin, axis) / slant;
            if (along <= 0f) return false;
            fromCenter = ray.GetPoint(along) - center;
            return true;
        }

        public void Destroy()
        {
            if (root != null) Object.Destroy(root);
        }
    }
}
