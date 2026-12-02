using System.Collections.Generic;
using System.Text;
using Erupt.Obstacles;
using Erupt.Plugins.MoveIt;
using UnityEngine;

namespace Erupt.Plugins.SimImport.Editor
{
    /// <summary>What became of one body of the bundle.</summary>
    internal sealed class BuiltBody
    {
        public BundleBody Source;
        public string Role = "";
        /// <summary>Name of its object in the prefab.</summary>
        public string Name = "";
        /// <summary>The object while the hierarchy is being built; destroyed once the prefab is saved.</summary>
        public GameObject Object;
        /// <summary>Ids it is sent to the planning scene under; empty when it is not sent.</summary>
        public readonly List<string> PublishedIds = new List<string>();
    }

    /// <summary>
    /// Builds the environment's object hierarchy from a bundle: one object per body under one
    /// root, at unit scale, in the environment's own frame (the simulator's world).
    /// </summary>
    /// <remarks>
    /// A fixed body is an object with its collision shapes and a child that draws it. Its
    /// <see cref="CollisionObjectPublisher"/> sends the simulator's collision mesh
    /// (<see cref="CollisionObjectPublisher.collisionMesh"/>) or, for a body made of primitives,
    /// the built-in primitives under its <c>Collision</c> child as one compound object. The
    /// publisher's own object never holds a mesh filter: the publisher tells primitives from
    /// meshes by mesh name, and simulation assets are full of meshes called "Cube".
    ///
    /// A loose body draws itself, so that the selection highlight finds its renderer, has the
    /// grab stack every ERUPT obstacle has, and is published as a mesh.
    /// </remarks>
    internal static class EnvironmentPrefabBuilder
    {
        public const string SnapSurfaceTag = "SnapSurface";
        public const string SelectableTag = "Selectable";
        public const string VisualSuffix = " Visual";
        public const string CollisionSuffix = " Collision";
        public const string ShapesIdSuffix = "_shapes";
        /// <summary>More published objects than this and the report says so: the collision-object topic queues 512 messages.</summary>
        public const int ManyObjects = 200;

        public static GameObject Build(EnvironmentBundle bundle, EnvironmentImportSettings settings, EnvironmentAssetWriter assets,
            EnvironmentImportReport report, string name, List<BuiltBody> built)
        {
            var root = new GameObject(name);
            var names = new HashSet<string> { name };

            foreach (BundleBody body in bundle.bodies)
            {
                BodyChoice choice = settings.ChoiceFor(body.id);
                string role = choice != null && !string.IsNullOrEmpty(choice.role) ? choice.role : body.role;
                bool scenery = !string.IsNullOrEmpty(body.robot);
                if (role == "skip" || (scenery && !settings.keepRobotBases)) continue;
                if (role != "static" && role != "movable" && role != "ground")
                {
                    report.Warn($"'{body.id}' has the unknown role '{role}'; it is imported as fixed.");
                    role = "static";
                }
                if (scenery) role = "static";

                bool publish = choice != null && choice.publish != PublishChoice.Default
                    ? choice.publish == PublishChoice.Yes
                    : !scenery && (role != "ground" || settings.publishGround);

                string objectName = body.id;
                for (int n = 2; !names.Add(objectName); n++) objectName = $"{body.id} {n}";
                var go = new GameObject(objectName);
                go.transform.SetParent(root.transform, false);
                go.transform.localPosition = SimConversion.Position(body.position);
                go.transform.localRotation = SimConversion.Rotation(body.rotation);

                var entry = new BuiltBody { Source = body, Role = scenery ? "robot base" : role, Name = objectName, Object = go };
                if (role == "movable") BuildMovable(bundle, body, go, assets, publish, entry, report);
                else BuildFixed(bundle, body, go, assets, publish, snapSurface: !scenery, entry, report);
                built.Add(entry);
            }

            int published = 0;
            foreach (BuiltBody body in built) published += body.PublishedIds.Count;
            if (published > ManyObjects)
                report.Warn($"{published} objects go to the planning scene. The topic queues {CollisionObjectPublisher.QueueSize} messages and all of them are " +
                            "sent in the first second: leave bodies out (role skip, or planning scene: no), or convert again with fixtures merged (--body).");
            report.Sections.Add(BodyTable(bundle, built));
            return root;
        }

        private static void BuildFixed(EnvironmentBundle bundle, BundleBody body, GameObject go, EnvironmentAssetWriter assets,
            bool publish, bool snapSurface, BuiltBody entry, EnvironmentImportReport report)
        {
            Mesh visual = assets.WriteMesh(body.visualMesh, body.id + ".visual", readable: false);
            Mesh collision = assets.WriteMesh(body.collisionMesh, body.id + ".collision", readable: true);

            if (visual != null)
            {
                var drawn = new GameObject(go.name + VisualSuffix);
                drawn.transform.SetParent(go.transform, false);
                drawn.AddComponent<MeshFilter>().sharedMesh = visual;
                drawn.AddComponent<MeshRenderer>().sharedMaterials = Materials(bundle, body.visualMesh, assets);
            }

            if (collision != null)
            {
                go.AddComponent<MeshCollider>().sharedMesh = collision;
                if (snapSurface) go.tag = SnapSurfaceTag;
            }

            Transform shapes = null;
            if (body.primitives.Length > 0)
            {
                shapes = new GameObject(go.name + CollisionSuffix).transform;
                shapes.SetParent(go.transform, false);
                for (int i = 0; i < body.primitives.Length; i++)
                {
                    GameObject shape = Primitive(body.primitives[i], $"{go.name} {body.primitives[i].shape} {i + 1}", shapes, report);
                    if (shape == null) continue;
                    if (snapSurface) shape.tag = SnapSurfaceTag;
                }
            }

            if (!publish) return;
            if (collision != null)
            {
                Publisher(go, body.id, collision);
                entry.PublishedIds.Add(body.id);
                if (shapes != null)
                {
                    // One collision object carries a mesh or primitives, not both: the primitives
                    // go out under an id of their own.
                    CollisionObjectPublisher compound = Publisher(shapes.gameObject, body.id + ShapesIdSuffix, null);
                    compound.compoundRoots = new[] { shapes };
                    entry.PublishedIds.Add(body.id + ShapesIdSuffix);
                }
            }
            else if (shapes != null)
            {
                CollisionObjectPublisher compound = Publisher(go, body.id, null);
                compound.compoundRoots = new[] { shapes };
                entry.PublishedIds.Add(body.id);
            }
            else report.Warn($"'{body.id}' has nothing to collide with: it is drawn but not sent to the planning scene.");
        }

        private static void BuildMovable(EnvironmentBundle bundle, BundleBody body, GameObject go, EnvironmentAssetWriter assets,
            bool publish, BuiltBody entry, EnvironmentImportReport report)
        {
            Mesh visual = assets.WriteMesh(body.visualMesh, body.id + ".visual", readable: false);
            Mesh hull = assets.WriteMesh(body.hullMesh, body.id + ".hull", readable: true);
            // A body the simulator collides with as a mesh keeps that mesh in the planning scene;
            // one made of primitives is sent as its hull, which covers all of them.
            Mesh collision = body.primitives.Length == 0 ? assets.WriteMesh(body.collisionMesh, body.id + ".collision", readable: true) : null;
            Mesh sent = collision != null ? collision : hull;
            if (sent == null && visual == null)
            {
                report.Warn($"'{body.id}' has no geometry; left out.");
                return;
            }

            // Physics takes a convex shape for a body that moves; the hull is small enough for it.
            // The collider comes before the mesh filter: a mesh collider added to an object that
            // already draws a mesh takes that mesh for itself, which makes Unity keep the drawn
            // mesh readable.
            if (hull != null)
            {
                var collider = go.AddComponent<MeshCollider>();
                collider.sharedMesh = hull;
                collider.convex = true;
            }
            else
            {
                Bounds bounds = (sent != null ? sent : visual).bounds;
                var box = go.AddComponent<BoxCollider>();
                box.center = bounds.center;
                box.size = Vector3.Max(bounds.size, Vector3.one * 0.005f);
            }

            // The object draws itself: the selection highlight looks for a renderer on the
            // object that is selected.
            go.AddComponent<MeshFilter>().sharedMesh = visual != null ? visual : sent;
            if (visual != null) go.AddComponent<MeshRenderer>().sharedMaterials = Materials(bundle, body.visualMesh, assets);

            if (publish && sent != null)
            {
                // The mesh path of the grab stack: movable, not scalable, and its components
                // serialise as they are (the scalable path builds a list only at run time).
                CollisionObjectPublisher publisher = GrabbableCollisionObjectFactory.Configure(go, body.id, null, isMesh: true);
                publisher.collisionMesh = sent;
                publisher.autoDetectMeshType = false;
                entry.PublishedIds.Add(body.id);
            }
            else
            {
                GrabbableObjectSetup.Configure(go, scalable: false);
                if (publish) report.Warn($"'{body.id}' has nothing to collide with: it can be grabbed but is not sent to the planning scene.");
            }
        }

        private static CollisionObjectPublisher Publisher(GameObject go, string id, Mesh collisionMesh)
        {
            var publisher = go.AddComponent<CollisionObjectPublisher>();
            publisher.objectId = id;
            publisher.isMesh = collisionMesh != null;
            publisher.collisionMesh = collisionMesh;
            publisher.autoDetectMeshType = false;
            return publisher;
        }

        private static Material[] Materials(EnvironmentBundle bundle, int meshIndex, EnvironmentAssetWriter assets)
        {
            BundleSubmesh[] submeshes = bundle.meshes[meshIndex].submeshes;
            var materials = new Material[Mathf.Max(1, submeshes.Length)];
            for (int i = 0; i < materials.Length; i++)
                materials[i] = assets.MaterialFor(i < submeshes.Length ? submeshes[i].material : -1);
            return materials;
        }

        // A built-in primitive with its collider and no renderer: what the publisher reads as a
        // box, a sphere or a cylinder, and what rays and snapping hit.
        private static GameObject Primitive(BundlePrimitive primitive, string name, Transform parent, EnvironmentImportReport report)
        {
            PrimitiveType type;
            switch (primitive.shape)
            {
                case "box": type = PrimitiveType.Cube; break;
                case "sphere": type = PrimitiveType.Sphere; break;
                case "cylinder": type = PrimitiveType.Cylinder; break;
                default:
                    report.Warn($"'{name}': the primitive shape '{primitive.shape}' is not known; left out.");
                    return null;
            }
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = SimConversion.Position(primitive.position);
            go.transform.localRotation = SimConversion.Rotation(primitive.rotation);
            go.transform.localScale = SimConversion.PrimitiveScale(primitive.shape, primitive.size);
            Mesh mesh = BuiltinMesh(type);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            switch (primitive.shape)
            {
                case "box": go.AddComponent<BoxCollider>(); break;
                case "sphere": go.AddComponent<SphereCollider>(); break;
                default:
                    var collider = go.AddComponent<MeshCollider>();
                    collider.sharedMesh = mesh;
                    collider.convex = true;
                    break;
            }
            return go;
        }

        // The mesh of a Unity primitive: the one the publisher recognises by its name ("Cube",
        // "Sphere", "Cylinder") and sizes by the object's scale.
        private static Mesh BuiltinMesh(PrimitiveType type)
        {
            GameObject sample = GameObject.CreatePrimitive(type);
            Mesh mesh = sample.GetComponent<MeshFilter>().sharedMesh;
            Object.DestroyImmediate(sample);
            return mesh;
        }

        private static string BodyTable(EnvironmentBundle bundle, List<BuiltBody> built)
        {
            var text = new StringBuilder();
            text.Append("## Bodies\n\n");
            text.Append("| Object | Role | In the planning scene as | Triangles drawn | Collision | From |\n|---|---|---|---|---|---|\n");
            foreach (BuiltBody body in built)
            {
                BundleBody source = body.Source;
                var shapes = new List<string>();
                if (source.collisionMesh >= 0) shapes.Add($"mesh, {bundle.TriangleCount(source.collisionMesh)} triangles");
                if (source.primitives.Length > 0) shapes.Add($"{source.primitives.Length} primitive{(source.primitives.Length == 1 ? "" : "s")}");
                text.Append($"| `{body.Name}` | {body.Role} | {(body.PublishedIds.Count > 0 ? "`" + string.Join("`, `", body.PublishedIds) + "`" : "not sent")} | ")
                    .Append($"{bundle.TriangleCount(source.visualMesh)} | {(shapes.Count > 0 ? string.Join(" + ", shapes) : "none")} | `{source.sourcePath}` |\n");
            }
            return text.ToString();
        }
    }
}
