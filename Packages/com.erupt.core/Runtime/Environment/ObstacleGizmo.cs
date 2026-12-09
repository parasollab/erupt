using System.Collections.Generic;
using UnityEngine;
using Erupt.Ui;

namespace Erupt.Environment
{
    /// <summary>What a handle of the <see cref="ObstacleGizmo"/> does.</summary>
    public enum GizmoHandleKind
    {
        /// <summary>An arrow: moves the object along the arrow's axis.</summary>
        Move,
        /// <summary>A ring: turns the object about the axis the ring goes round.</summary>
        Turn
    }

    /// <summary>One handle of the <see cref="ObstacleGizmo"/>: what it does, and about which of the object's own axes (0 = x, 1 = y, 2 = z).</summary>
    public readonly struct GizmoHandle : System.IEquatable<GizmoHandle>
    {
        public readonly GizmoHandleKind Kind;
        public readonly int Axis;

        public GizmoHandle(GizmoHandleKind kind, int axis)
        {
            Kind = kind;
            Axis = axis;
        }

        public bool Equals(GizmoHandle other) => Kind == other.Kind && Axis == other.Axis;
        public override bool Equals(object obj) => obj is GizmoHandle other && Equals(other);
        public override int GetHashCode() => ((int)Kind * 3) + Axis;
        public override string ToString() => $"{Kind} {"xyz"[Mathf.Clamp(Axis, 0, 2)]}";
    }

    /// <summary>
    /// Arrows and rings round an obstacle, as RViz draws them on an interactive marker: an
    /// arrow at both ends of each of the object's own axes, which moves the object along that
    /// axis, and a ring across each axis, which turns the object about it. An in-world widget
    /// (Guidelines Part 2): a spatial control on spatial data, where the data is.
    /// </summary>
    /// <remarks>
    /// This class is what is seen and what a pointer can catch; <see cref="ObstacleGizmoBinding"/>
    /// shows it on the selected obstacle and turns a drag of a handle into a move.
    ///
    /// The handles are trigger colliders on the UI layer. Triggers, because a solid collider
    /// would push whatever it touches. On the UI layer, because the interaction router never
    /// returns a UI surface as a world target: a press on a handle then selects nothing and
    /// deselects nothing, and a drag that starts on one is nobody else's. The binding asks the
    /// router what the ray met (<see cref="Erupt.Interaction.InteractionRouter.RaycastIncludingUi"/>).
    ///
    /// The colours are RViz's, by ROS axis: red for x, green for y, blue for z. In a planning
    /// frame ROS (x, y, z) is Unity (x, z, y), so the blue axis is the one that points up on
    /// an object that stands upright.
    /// </remarks>
    public sealed class ObstacleGizmo : IWorldWidget
    {
        public const string WidgetId = "obstacle-gizmo";

        private static readonly Vector3[] Axes = { Vector3.right, Vector3.up, Vector3.forward };
        private static readonly string[] AxisNames = { "x", "y", "z" };
        private static readonly Color[] Colors =
        {
            new(0.90f, 0.22f, 0.20f, 1f),   // Unity x = ROS x: red
            new(0.25f, 0.50f, 0.98f, 1f),   // Unity y = ROS z: blue
            new(0.25f, 0.78f, 0.32f, 1f)    // Unity z = ROS y: green
        };
        private static readonly Color HighlightTowards = new(1f, 1f, 1f, 1f);

        /// <summary>The ring is never smaller than this, so that a small object's handles can still be told apart.</summary>
        public const float SmallestRadius = 0.08f;
        // How far the ring stands off the object's corners.
        private const float RingMargin = 0.02f;
        private const float RingTube = 0.005f;
        private const int RingSegments = 64, RingSides = 8;
        // The spheres a pointer catches a ring by: how large, and how many at most.
        private const float RingCatch = 0.016f;
        private const int MostCatchers = 72;

        private const float ArrowGap = 0.015f, ShaftLength = 0.07f, HeadLength = 0.035f;
        private const float ShaftRadius = 0.006f, HeadRadius = 0.016f, ArrowCatch = 0.02f;
        private const int ArrowSides = 12;

        private readonly GameObject root, content;
        private readonly Material[] moveMaterials = new Material[3], turnMaterials = new Material[3];
        private readonly Transform[] rings = new Transform[3];
        private readonly Transform[,] arrows = new Transform[3, 2];
        private readonly List<SphereCollider>[] catchers = { new(), new(), new() };
        private readonly Dictionary<Collider, GizmoHandle> handles = new();
        private readonly Mesh arrowMesh;
        private Mesh ringMesh;
        private float radius = -1f;
        private GizmoHandle? highlighted;

        public string Id => WidgetId;
        public GameObject GameObject => root;

        /// <summary>Whether the arrows and rings are on show.</summary>
        public bool Visible => content.activeSelf;

        /// <summary>The rings' radius, in metres.</summary>
        public float Radius => Mathf.Max(radius, SmallestRadius);

        /// <summary>How far from the centre the tips of the arrows are, in metres.</summary>
        public float Reach => ReachFor(Radius);

        /// <summary>How far from the centre the tips of the arrows are for rings of a given radius.</summary>
        public static float ReachFor(float ringRadius) => Mathf.Max(ringRadius, SmallestRadius) + ArrowGap + ShaftLength + HeadLength;

        /// <summary>Where the arrows and rings are centred.</summary>
        public Vector3 Center => content.transform.position;

        /// <summary>The handle that is drawn brighter (the one pointed at or being dragged); null for none.</summary>
        public GizmoHandle? Highlighted => highlighted;

        /// <param name="parent">Where the widget's object goes; it is placed in the world every frame, wherever that is.</param>
        public ObstacleGizmo(Transform parent)
        {
            root = new GameObject("Obstacle gizmo");
            if (parent != null) root.transform.SetParent(parent, false);
            // The tier UI switches the root on and off with the rest of the UI; what is on
            // show for the selection is the object under it.
            content = new GameObject("Handles");
            content.transform.SetParent(root.transform, false);

            int layer = LayerMask.NameToLayer("UI");
            Shader shader = Shader.Find("Sprites/Default");
            arrowMesh = BuildArrowMesh();

            for (int axis = 0; axis < 3; axis++)
            {
                moveMaterials[axis] = NewMaterial(shader, Colors[axis]);
                turnMaterials[axis] = NewMaterial(shader, Colors[axis]);

                var ring = NewPart($"Turn about {AxisNames[axis]}", layer, turnMaterials[axis], null);
                // The ring lies in the plane across its axis.
                ring.transform.localRotation = Quaternion.FromToRotation(Vector3.up, Axes[axis]);
                rings[axis] = ring.transform;

                for (int end = 0; end < 2; end++)
                {
                    Vector3 direction = end == 0 ? Axes[axis] : -Axes[axis];
                    var arrow = NewPart(end == 0 ? $"Move along {AxisNames[axis]}" : $"Move back along {AxisNames[axis]}",
                                        layer, moveMaterials[axis], arrowMesh);
                    // The arrow's mesh points along its own +Y.
                    arrow.transform.localRotation = end == 0
                        ? Quaternion.FromToRotation(Vector3.up, direction)
                        : Quaternion.FromToRotation(Vector3.up, Axes[axis]) * Quaternion.AngleAxis(180f, Vector3.right);
                    var capsule = arrow.AddComponent<CapsuleCollider>();
                    capsule.isTrigger = true;
                    capsule.direction = 1;
                    capsule.radius = ArrowCatch;
                    capsule.height = ShaftLength + HeadLength + ArrowCatch;
                    capsule.center = new Vector3(0f, (ShaftLength + HeadLength) * 0.5f, 0f);
                    handles[capsule] = new GizmoHandle(GizmoHandleKind.Move, axis);
                    arrows[axis, end] = arrow.transform;
                }
            }
            content.SetActive(false);
        }

        private GameObject NewPart(string name, int layer, Material material, Mesh mesh)
        {
            var go = new GameObject(name);
            go.transform.SetParent(content.transform, false);
            if (layer >= 0) go.layer = layer;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return go;
        }

        private static Material NewMaterial(Shader shader, Color color) =>
            shader != null ? new Material(shader) { color = color } : null;

        /// <summary>
        /// Show the arrows and rings round a point, turned as the object is, with rings of the
        /// given radius. Called every frame while an object is selected: it only follows,
        /// unless the radius has changed.
        /// </summary>
        public void Show(Vector3 center, Quaternion rotation, float ringRadius)
        {
            ringRadius = Mathf.Max(ringRadius, SmallestRadius);
            if (Mathf.Abs(ringRadius - radius) > 0.001f) Resize(ringRadius);
            content.transform.SetPositionAndRotation(center, rotation);
            if (!content.activeSelf) content.SetActive(true);
        }

        /// <summary>Take the arrows and rings away.</summary>
        public void Hide()
        {
            if (content.activeSelf) content.SetActive(false);
            Highlight(null);
        }

        private void Resize(float ringRadius)
        {
            radius = ringRadius;

            if (ringMesh != null) Object.Destroy(ringMesh);
            ringMesh = BuildRingMesh(radius);

            // Enough spheres that they overlap all the way round.
            int count = Mathf.Clamp(Mathf.CeilToInt(2f * Mathf.PI * radius / (RingCatch * 1.4f)), 16, MostCatchers);
            float size = Mathf.Max(RingCatch, Mathf.PI * radius / count * 1.1f);
            for (int axis = 0; axis < 3; axis++)
            {
                rings[axis].GetComponent<MeshFilter>().sharedMesh = ringMesh;

                List<SphereCollider> spheres = catchers[axis];
                while (spheres.Count < count)
                {
                    var sphere = rings[axis].gameObject.AddComponent<SphereCollider>();
                    sphere.isTrigger = true;
                    handles[sphere] = new GizmoHandle(GizmoHandleKind.Turn, axis);
                    spheres.Add(sphere);
                }
                for (int i = 0; i < spheres.Count; i++)
                {
                    spheres[i].enabled = i < count;
                    if (i >= count) continue;
                    float angle = i * 2f * Mathf.PI / count;
                    spheres[i].radius = size;
                    spheres[i].center = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;
                }

                for (int end = 0; end < 2; end++)
                    arrows[axis, end].localPosition = (end == 0 ? Axes[axis] : -Axes[axis]) * (radius + ArrowGap);
            }
        }

        /// <summary>The handle a collider belongs to; false for anything that is not one of this widget's.</summary>
        public bool TryGetHandle(Collider collider, out GizmoHandle handle)
        {
            handle = default;
            return collider != null && handles.TryGetValue(collider, out handle);
        }

        /// <summary>One of the object's own axes as it lies in the world now.</summary>
        public Vector3 AxisInWorld(int axis) => content.transform.rotation * Axes[Mathf.Clamp(axis, 0, 2)];

        /// <summary>Draw one handle brighter (an arrow with the arrow at the other end of its axis); null for none.</summary>
        public void Highlight(GizmoHandle? handle)
        {
            if (highlighted.HasValue == handle.HasValue && (!handle.HasValue || highlighted.Value.Equals(handle.Value))) return;
            highlighted = handle;
            for (int axis = 0; axis < 3; axis++)
            {
                Tint(moveMaterials[axis], axis, handle is GizmoHandle h && h.Kind == GizmoHandleKind.Move && h.Axis == axis);
                Tint(turnMaterials[axis], axis, handle is GizmoHandle t && t.Kind == GizmoHandleKind.Turn && t.Axis == axis);
            }
        }

        private static void Tint(Material material, int axis, bool bright)
        {
            if (material != null) material.color = bright ? Color.Lerp(Colors[axis], HighlightTowards, 0.65f) : Colors[axis];
        }

        public void Destroy()
        {
            if (root != null) Object.Destroy(root);
            if (ringMesh != null) Object.Destroy(ringMesh);
            if (arrowMesh != null) Object.Destroy(arrowMesh);
            for (int axis = 0; axis < 3; axis++)
            {
                if (moveMaterials[axis] != null) Object.Destroy(moveMaterials[axis]);
                if (turnMaterials[axis] != null) Object.Destroy(turnMaterials[axis]);
            }
            handles.Clear();
        }

        // ---- measuring the object ------------------------------------------------------------

        /// <summary>
        /// Where the arrows and rings of an object are centred and how wide its rings are: the
        /// middle of the object's own box, and a radius that clears the box whichever of its
        /// axes a ring goes round. An object that draws itself is measured by its mesh, in its
        /// own axes; one that is drawn by its children by what they cover.
        /// </summary>
        public static void Measure(GameObject target, out Vector3 center, out float ringRadius)
        {
            center = target.transform.position;
            Vector3 half = Vector3.zero;

            var filter = target.GetComponent<MeshFilter>();
            if (filter != null && filter.sharedMesh != null)
            {
                Bounds local = filter.sharedMesh.bounds;
                Vector3 scale = target.transform.lossyScale;
                center = target.transform.TransformPoint(local.center);
                half = new Vector3(Mathf.Abs(local.extents.x * scale.x), Mathf.Abs(local.extents.y * scale.y), Mathf.Abs(local.extents.z * scale.z));
            }
            else
            {
                Renderer[] renderers = target.GetComponentsInChildren<Renderer>();
                if (renderers.Length > 0)
                {
                    Bounds world = renderers[0].bounds;
                    for (int i = 1; i < renderers.Length; i++) world.Encapsulate(renderers[i].bounds);
                    center = world.center;
                    half = world.extents;
                }
            }

            // A ring round one axis has to clear the box in the plane of the other two.
            float widest = Mathf.Max(
                Mathf.Sqrt(half.y * half.y + half.z * half.z),
                Mathf.Sqrt(half.x * half.x + half.z * half.z),
                Mathf.Sqrt(half.x * half.x + half.y * half.y));
            ringRadius = Mathf.Max(SmallestRadius, widest + RingMargin);
        }

        // ---- what a drag means ---------------------------------------------------------------

        // A pointer that looks nearly along a line says little about where on the line it points.
        private const float SmallestSineSquared = 0.03f;
        // A pointer that looks nearly along a ring's plane says little about the angle.
        private const float SmallestSlant = 0.25f;

        /// <summary>
        /// Where on a line a pointer points: the distance along <paramref name="direction"/>
        /// from <paramref name="point"/> of the place on the line that is nearest to the ray.
        /// False when the ray runs nearly along the line (within about ten degrees), where a
        /// small move of the hand is any distance, and when that place is behind the pointer.
        /// </summary>
        public static bool TryAlong(Vector3 point, Vector3 direction, Ray ray, out float along)
        {
            along = 0f;
            Vector3 a = direction.normalized, d = ray.direction.normalized;
            float b = Vector3.Dot(a, d);
            float denominator = 1f - b * b;
            if (denominator < SmallestSineSquared) return false;

            Vector3 w = point - ray.origin;
            float t = (b * Vector3.Dot(d, w) - Vector3.Dot(a, w)) / denominator;
            // The matching place on the ray has to lie in front of the pointer.
            if (Vector3.Dot(d, w) + t * b <= 0f) return false;
            along = t;
            return true;
        }

        /// <summary>Whether a pointer looks at a ring's plane steeply enough for <see cref="TryAngle"/> to mean something.</summary>
        public static bool FacesPlane(Vector3 axis, Ray ray) =>
            Mathf.Abs(Vector3.Dot(ray.direction.normalized, axis.normalized)) >= SmallestSlant;

        /// <summary>
        /// How far a pointer has gone round an axis, in degrees: from where the ray it started
        /// with crosses the plane through <paramref name="center"/> across the axis to where
        /// the ray it has now does. False when either ray runs nearly along the plane.
        /// </summary>
        public static bool TryAngle(Vector3 center, Vector3 axis, Ray from, Ray to, out float degrees)
        {
            degrees = 0f;
            axis = axis.normalized;
            if (!TryCross(center, axis, from, out Vector3 start) || !TryCross(center, axis, to, out Vector3 now)) return false;
            if (start.sqrMagnitude < 1e-8f || now.sqrMagnitude < 1e-8f) return false;
            degrees = Vector3.SignedAngle(start, now, axis);
            return true;
        }

        // Where a ray crosses the plane through the centre across the axis, seen from the centre.
        private static bool TryCross(Vector3 center, Vector3 axis, Ray ray, out Vector3 fromCenter)
        {
            fromCenter = Vector3.zero;
            Vector3 d = ray.direction.normalized;
            float slant = Vector3.Dot(d, axis);
            if (Mathf.Abs(slant) < SmallestSlant) return false;
            float along = Vector3.Dot(center - ray.origin, axis) / slant;
            if (along <= 0f) return false;
            fromCenter = ray.origin + d * along - center;
            return true;
        }

        // ---- meshes --------------------------------------------------------------------------

        // A ring in the plane across +Y.
        private static Mesh BuildRingMesh(float ringRadius)
        {
            var vertices = new Vector3[RingSegments * RingSides];
            var triangles = new int[RingSegments * RingSides * 6];
            int t = 0;
            for (int i = 0; i < RingSegments; i++)
            {
                float u = i * 2f * Mathf.PI / RingSegments;
                var outward = new Vector3(Mathf.Cos(u), 0f, Mathf.Sin(u));
                for (int j = 0; j < RingSides; j++)
                {
                    float v = j * 2f * Mathf.PI / RingSides;
                    vertices[i * RingSides + j] = outward * (ringRadius + RingTube * Mathf.Cos(v)) + Vector3.up * (RingTube * Mathf.Sin(v));

                    int a = i * RingSides + j;
                    int b = ((i + 1) % RingSegments) * RingSides + j;
                    int c = ((i + 1) % RingSegments) * RingSides + (j + 1) % RingSides;
                    int d = i * RingSides + (j + 1) % RingSides;
                    triangles[t++] = a; triangles[t++] = b; triangles[t++] = c;
                    triangles[t++] = a; triangles[t++] = c; triangles[t++] = d;
                }
            }
            var mesh = new Mesh { name = "Gizmo ring", vertices = vertices, triangles = triangles };
            mesh.RecalculateBounds();
            return mesh;
        }

        // An arrow along +Y from the origin: a shaft, then a head.
        private static Mesh BuildArrowMesh()
        {
            // Two circles of the shaft, the rim of the head, the tip.
            var vertices = new Vector3[ArrowSides * 3 + 1];
            var triangles = new List<int>(ArrowSides * 15);
            int tip = ArrowSides * 3;
            vertices[tip] = new Vector3(0f, ShaftLength + HeadLength, 0f);
            for (int i = 0; i < ArrowSides; i++)
            {
                float u = i * 2f * Mathf.PI / ArrowSides;
                var outward = new Vector3(Mathf.Cos(u), 0f, Mathf.Sin(u));
                vertices[i] = outward * ShaftRadius;
                vertices[ArrowSides + i] = outward * ShaftRadius + Vector3.up * ShaftLength;
                vertices[ArrowSides * 2 + i] = outward * HeadRadius + Vector3.up * ShaftLength;

                int next = (i + 1) % ArrowSides;
                // The shaft's side.
                triangles.Add(i); triangles.Add(ArrowSides + i); triangles.Add(ArrowSides + next);
                triangles.Add(i); triangles.Add(ArrowSides + next); triangles.Add(next);
                // The underside of the head, from the shaft out to the rim.
                triangles.Add(ArrowSides + i); triangles.Add(ArrowSides * 2 + i); triangles.Add(ArrowSides * 2 + next);
                triangles.Add(ArrowSides + i); triangles.Add(ArrowSides * 2 + next); triangles.Add(ArrowSides + next);
                // The head's side.
                triangles.Add(ArrowSides * 2 + i); triangles.Add(tip); triangles.Add(ArrowSides * 2 + next);
            }
            var mesh = new Mesh { name = "Gizmo arrow", vertices = vertices, triangles = triangles.ToArray() };
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
