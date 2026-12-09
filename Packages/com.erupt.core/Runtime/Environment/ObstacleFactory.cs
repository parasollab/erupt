using UnityEngine;
using Erupt.Interaction;
using Erupt.Environment;

namespace Erupt.Obstacles
{
    /// <summary>
    /// Builds obstacles with their full component stack and registers them in the
    /// environment mirror. Planner registration is not done here: a planner's
    /// <see cref="IEnvironmentSync"/> reacts to <see cref="EnvironmentRegistry.Added"/>.
    /// </summary>
    /// <remarks>
    /// Lifted from WristMenuController.AddPrimitiveShape so that creation has one
    /// implementation shared by the Scene tab's Add buttons, the duplicate verb, and
    /// undo of a deletion. The grab stack itself is <see cref="GrabbableObjectSetup"/>,
    /// shared with the objects planner plugins mirror.
    ///
    /// WristMenuController still keeps its own copy until Phase 3 retires it; it adopts
    /// its shapes into the registry so both paths produce the same mirror entry.
    /// </remarks>
    public static class ObstacleFactory
    {
        public static GameObject Create(ObstacleSnapshot snapshot,
                                        EnvironmentRegistry registry = null)
        {
            GameObject shape = GameObject.CreatePrimitive(snapshot.PrimitiveType);
            if (!string.IsNullOrEmpty(snapshot.Name)) shape.name = snapshot.Name;

            shape.transform.SetPositionAndRotation(snapshot.Position, snapshot.Rotation);
            shape.transform.localScale = snapshot.Scale;

            // Rigidbody, collider, grab interactable and its transformers, selection gating.
            GrabbableObjectSetup.Configure(shape);

            // Typed selection, so tier 2 knows which verbs to offer.
            shape.AddComponent<SelectableMarker>().SetKind(SelectionKind.Obstacle);

            var renderer = shape.GetComponent<MeshRenderer>();
            if (renderer != null && snapshot.Material != null) renderer.sharedMaterial = snapshot.Material;

            // Identity first, then membership: a sync that reacts to Added sees a fully
            // initialised object and adds its own components (e.g. a planner publisher).
            var env = shape.AddComponent<EnvironmentObject>();
            env.Initialize(snapshot.ObjectId ?? NewObjectId(snapshot.PrimitiveType),
                           EnvironmentOwner.Unity, snapshot.PrimitiveType, mesh: false);
            env.AddedByUser = snapshot.AddedByUser;
            registry?.Register(env);

            return shape;
        }

        /// <summary>
        /// The primitive an obstacle is, when it is one. Objects built here record their
        /// primitive; legacy shapes are recognised by Unity's built-in mesh names. Anything
        /// else is a mesh, which is cloned and never rebuilt (a mug rebuilt as a cube is
        /// what "default to Cube" used to give).
        /// </summary>
        public static bool TryGetPrimitive(GameObject obstacle, out PrimitiveType primitive)
        {
            primitive = default;
            if (obstacle == null) return false;
            var env = obstacle.GetComponent<EnvironmentObject>();
            if (env != null && env.Primitive.HasValue) { primitive = env.Primitive.Value; return true; }

            var filter = obstacle.GetComponent<MeshFilter>();
            string mesh = filter != null && filter.sharedMesh != null ? filter.sharedMesh.name : "";
            switch (mesh)
            {
                case "Cube":     primitive = PrimitiveType.Cube;     return true;
                case "Sphere":   primitive = PrimitiveType.Sphere;   return true;
                case "Cylinder": primitive = PrimitiveType.Cylinder; return true;
                case "Capsule":  primitive = PrimitiveType.Capsule;  return true;
                case "Plane":    primitive = PrimitiveType.Plane;    return true;
            }
            return false;
        }

        /// <summary>Matches the id scheme WristMenuController has always used.</summary>
        public static string NewObjectId(PrimitiveType primitiveType) => NewObjectId(primitiveType.ToString().ToLower());

        public static string NewObjectId(string kind) => $"unity_{kind}_{System.DateTime.Now.Ticks}";

        /// <summary>Remove an obstacle from the mirror and the scene.</summary>
        /// <param name="publishRemoval">
        /// False when the removal was commanded by the remote scene, so a sync does not
        /// echo the removal back to it. Delivered to syncs as <see cref="RemovalOrigin"/>.
        /// </param>
        public static void Destroy(GameObject obstacle,
                                   EnvironmentRegistry registry = null,
                                   bool publishRemoval = true)
        {
            if (obstacle == null) return;

            var env = obstacle.GetComponent<EnvironmentObject>();
            if (env != null)
                registry?.Unregister(env.Id, publishRemoval ? RemovalOrigin.Local : RemovalOrigin.Remote);

            Object.Destroy(obstacle);
        }
    }
}
