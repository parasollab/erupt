using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Erupt.Environment;
using Erupt.Interaction;
using Erupt.Interaction.Tests;
using Erupt.Obstacles;
using Erupt.Ui;

namespace Erupt.Environment.Tests
{
    /// <summary>
    /// The arrows and rings round the selected obstacle: they are there for the selection and
    /// follow it, a drag of an arrow moves the obstacle along that axis and nowhere else, a
    /// drag of a ring turns it about that axis, a press on a handle keeps the selection, and
    /// each drag is one undo step.
    /// </summary>
    public class ObstacleGizmoTests
    {
        private GameObject eruptGo, routerGo, sourceGo, registryHost, cube;
        private InteractionRouter router;
        private TestInteractionSource source;
        private SelectionService selection;
        private TierUiRig rig;
        private ObstacleDragBinding dragBinding;
        private ObstacleGizmoBinding handles;
        private EnvironmentRegistry registry;
        private double time;

        // Far from whatever other tests left behind. The test source's ray points along +Z.
        private static readonly Vector3 Origin = new Vector3(-140f, 1f, 0f);
        private static readonly Vector3 CubeAt = Origin + Vector3.forward * 2f;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            sourceGo = new GameObject("source");
            source = sourceGo.AddComponent<TestInteractionSource>();
            routerGo = new GameObject("router");
            router = routerGo.AddComponent<InteractionRouter>();
            // As on the ERUPT root: the UI layer is never a world target.
            typeof(InteractionRouter).GetField("uiLayers", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(router, (LayerMask)(1 << LayerMask.NameToLayer("UI")));

            registryHost = new GameObject("environment");
            registry = registryHost.AddComponent<EnvironmentRegistry>();

            eruptGo = new GameObject("ERUPT");
            selection = eruptGo.AddComponent<SelectionService>();
            rig = eruptGo.AddComponent<TierUiRig>();
            eruptGo.AddComponent<SelectionRouterBinding>();
            eruptGo.AddComponent<Erupt.UiBindings.ObstacleVerbBindings>();
            dragBinding = eruptGo.AddComponent<ObstacleDragBinding>();

            cube = ObstacleFactory.Create(new ObstacleSnapshot
            {
                PrimitiveType = PrimitiveType.Cube,
                Name = "gizmo_cube",
                ObjectId = "gizmo_cube",
                Position = CubeAt,
                Rotation = Quaternion.identity,
                Scale = Vector3.one * 0.3f
            }, registry);
            yield return null;
            yield return null;   // the grab controller has looked at the selection
            handles = dragBinding.Handles;
            Physics.SyncTransforms();
            time = 1.0;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(cube);
            Object.DestroyImmediate(eruptGo);
            Object.DestroyImmediate(registryHost);
            Object.DestroyImmediate(routerGo);
            Object.DestroyImmediate(sourceGo);
        }

        // An intent whose ray starts at a point of the plane the test source stands in, given
        // relative to the point straight in front of the cube's middle.
        private void Emit(IntentKind kind, Vector2 at)
        {
            time += 0.02;
            source.EmitAt(kind, Origin + new Vector3(at.x, at.y, 0f), Modality.Mouse, time);
        }

        private void DragTo(Vector2 from, Vector2 to)
        {
            Emit(IntentKind.BeginDrag, from);
            for (int i = 0; i < 80; i++) Emit(IntentKind.Drag, to);   // the router smooths a drag
        }

        private IEnumerator SelectCube()
        {
            selection.Select(cube.GetComponent<ISelectable>());
            yield return null;
            yield return null;
            Assert.IsTrue(cube.GetComponent<XRGrabInteractable>().enabled, "The selected obstacle can be grabbed.");
            Physics.SyncTransforms();
        }

        [UnityTest]
        public IEnumerator TheHandles_AreRoundTheSelectedObstacle_AndGoWithTheSelection()
        {
            Assert.IsNotNull(handles, "The component that moves obstacles brings the handles with it.");
            ObstacleGizmo gizmo = handles.Gizmo;
            Assert.IsNotNull(gizmo);
            Assert.IsFalse(gizmo.Visible, "Nothing is selected.");
            CollectionAssert.Contains(rig.Widgets, gizmo, "Registered with the tier UI as a world widget.");

            yield return SelectCube();
            Assert.IsTrue(gizmo.Visible);
            Assert.AreSame(cube, handles.Target);
            Assert.Less(Vector3.Distance(CubeAt, gizmo.Center), 1e-4f);
            // A ring has to clear the cube's edges: half the diagonal of a face, and a margin.
            Assert.Greater(gizmo.Radius, 0.15f * Mathf.Sqrt(2f));
            Assert.Less(gizmo.Radius, 0.26f);
            Assert.AreEqual(Mathf.Max(0f, gizmo.Reach - 0.15f), rig.TierTwo.ExtraHeight, 1e-3f, "The menu stands above the arrows, not in them.");

            // Every handle is a trigger on the UI layer, so it pushes nothing and is no world target.
            Collider[] colliders = gizmo.GameObject.GetComponentsInChildren<Collider>();
            Assert.Greater(colliders.Length, 6 + 3 * 16 - 1);
            foreach (Collider collider in colliders)
            {
                Assert.IsTrue(collider.isTrigger, collider.name);
                Assert.AreEqual(LayerMask.NameToLayer("UI"), collider.gameObject.layer, collider.name);
                Assert.IsTrue(gizmo.TryGetHandle(collider, out _), collider.name);
            }

            // It follows the object, and turns with it.
            cube.transform.SetPositionAndRotation(CubeAt + new Vector3(0.2f, 0.1f, 0f), Quaternion.Euler(0f, 30f, 0f));
            yield return null;
            Assert.Less(Vector3.Distance(cube.transform.position, gizmo.Center), 1e-4f);
            Assert.Less(Vector3.Angle(cube.transform.right, gizmo.AxisInWorld(0)), 0.01f);

            // A larger object has wider rings.
            float small = gizmo.Radius;
            cube.transform.localScale = Vector3.one * 0.6f;
            yield return null;
            Assert.Greater(gizmo.Radius, small * 1.5f);

            selection.ClearSelection();
            yield return null;
            Assert.IsFalse(gizmo.Visible);
            Assert.IsNull(handles.Target);
            Assert.AreEqual(0f, rig.TierTwo.ExtraHeight, "The menu is back where it stands without the handles.");
        }

        [UnityTest]
        public IEnumerator WhileTheResizePanelIsOpen_TheHandlesArePutAway_AndTheMenuStaysWhereItIs()
        {
            yield return SelectCube();
            ObstacleGizmo gizmo = handles.Gizmo;
            float lift = rig.TierTwo.ExtraHeight;
            Assert.Greater(lift, 0.1f);

            Assert.IsFalse(rig.TierTwo.Model.Invoke("resize").IsRefused);
            yield return null;
            yield return null;
            Assert.IsFalse(gizmo.Visible, "The panel stands beside the obstacle, where the handles would cut through it.");
            Assert.AreEqual(lift, rig.TierTwo.ExtraHeight, 1e-3f, "The menu does not move under the pointer that pressed Resize.");
            Physics.SyncTransforms();
            Emit(IntentKind.BeginDrag, new Vector2(gizmo.Radius + 0.06f, 0f));
            Assert.IsFalse(handles.IsDragging, "Handles that are put away are not caught.");
            Emit(IntentKind.EndDrag, new Vector2(gizmo.Radius + 0.06f, 0f));

            Assert.IsFalse(rig.TierTwo.Model.Invoke("resize").IsRefused);   // pressed again, the panel closes
            yield return null;
            yield return null;
            Assert.IsTrue(gizmo.Visible);
            Assert.AreEqual(lift, rig.TierTwo.ExtraHeight, 1e-3f);
        }

        [UnityTest]
        public IEnumerator AnArrow_MovesTheObstacleAlongItsAxisOnly_AndTheMoveCanBeUndone()
        {
            yield return SelectCube();
            ObstacleGizmo gizmo = handles.Gizmo;
            var grab = cube.GetComponent<XRGrabInteractable>();

            // On the arrow at the +x end: beyond the rings, to the right of the cube.
            var onArrow = new Vector2(gizmo.Radius + 0.06f, 0f);
            Emit(IntentKind.BeginDrag, onArrow);
            Assert.IsTrue(handles.IsDragging);
            Assert.AreEqual(new GizmoHandle(GizmoHandleKind.Move, 0), handles.DraggedHandle);
            Assert.IsFalse(dragBinding.IsDragging(source.id), "The free drag is not also started.");
            Assert.IsFalse(grab.enabled, "The same squeeze must not also pick the obstacle up.");

            // The pointer goes right and up; only what is along the arrow counts.
            for (int i = 0; i < 80; i++) Emit(IntentKind.Drag, onArrow + new Vector2(0.3f, 0.2f));
            Emit(IntentKind.EndDrag, onArrow + new Vector2(0.3f, 0.2f));
            Assert.IsFalse(handles.IsDragging);
            Assert.IsTrue(grab.enabled, "It can be grabbed again.");

            Vector3 moved = cube.transform.position - CubeAt;
            Assert.AreEqual(0.3f, moved.x, 0.01f);
            Assert.AreEqual(0f, moved.y, 1e-4f, "Along the arrow's axis and nowhere else.");
            Assert.AreEqual(0f, moved.z, 1e-4f);
            Assert.AreEqual(Quaternion.identity, cube.transform.rotation);

            yield return null;
            Assert.Less(Vector3.Distance(cube.transform.position, gizmo.Center), 1e-4f, "The handles went with it.");

            Assert.AreEqual("Move gizmo_cube", rig.UndoStack.NextUndoLabel);
            rig.UndoStack.Undo();
            Assert.Less(Vector3.Distance(CubeAt, cube.transform.position), 1e-4f);
            rig.UndoStack.Redo();
            Assert.AreEqual(0.3f, (cube.transform.position - CubeAt).x, 0.01f);
        }

        [UnityTest]
        public IEnumerator ARing_TurnsTheObstacleAboutItsAxis_WhereItStands()
        {
            yield return SelectCube();
            ObstacleGizmo gizmo = handles.Gizmo;
            float r = gizmo.Radius, diagonal = r * Mathf.Sqrt(0.5f);

            // The ring across z faces the pointer. Caught at its upper right, taken to its upper left: a quarter turn.
            DragTo(new Vector2(diagonal, diagonal), new Vector2(-diagonal, diagonal));
            Assert.AreEqual(new GizmoHandle(GizmoHandleKind.Turn, 2), handles.DraggedHandle);
            Emit(IntentKind.EndDrag, new Vector2(-diagonal, diagonal));

            Assert.Less(Quaternion.Angle(Quaternion.AngleAxis(90f, Vector3.forward), cube.transform.rotation), 1f);
            Assert.Less(Vector3.Distance(CubeAt, cube.transform.position), 1e-4f, "Turned where it stands.");
            Assert.AreEqual(Vector3.one * 0.3f, cube.transform.localScale);

            Assert.AreEqual("Turn gizmo_cube", rig.UndoStack.NextUndoLabel);
            rig.UndoStack.Undo();
            Assert.Less(Quaternion.Angle(Quaternion.identity, cube.transform.rotation), 0.01f);
        }

        [UnityTest]
        public IEnumerator ARingSeenEdgeOn_IsTurnedByPullingAlongIt()
        {
            yield return SelectCube();
            ObstacleGizmo gizmo = handles.Gizmo;

            // The ring across x is seen edge-on from here: a line up and down through the middle.
            // Caught on its near side where it stands clear above the cube, and pulled up.
            float height = (0.15f + gizmo.Radius) * 0.5f;
            var onRing = new Vector2(0f, height);
            DragTo(onRing, onRing + new Vector2(0f, 0.05f));
            Assert.AreEqual(new GizmoHandle(GizmoHandleKind.Turn, 0), handles.DraggedHandle);
            Emit(IntentKind.EndDrag, onRing + new Vector2(0f, 0.05f));

            cube.transform.rotation.ToAngleAxis(out float angle, out Vector3 axis);
            Assert.Greater(angle, 10f, "The pull turned it.");
            Assert.Less(angle, 80f);
            Assert.Greater(Mathf.Abs(Vector3.Dot(axis, Vector3.right)), 0.999f, "About the ring's axis only.");
            // The near side of the ring, where it was caught, went up with the pointer.
            float sine = height / gizmo.Radius;
            Vector3 caught = new Vector3(0f, sine, -Mathf.Sqrt(1f - sine * sine));
            Assert.Greater((cube.transform.rotation * caught).y, caught.y);
            Assert.Less(Vector3.Distance(CubeAt, cube.transform.position), 1e-4f);
        }

        [UnityTest]
        public IEnumerator APressOnAHandle_KeepsTheSelection_AndADragOnTheObstacleItselfIsTheFreeDrag()
        {
            yield return SelectCube();
            ObstacleGizmo gizmo = handles.Gizmo;
            var onArrow = new Vector2(gizmo.Radius + 0.06f, 0f);

            Emit(IntentKind.Select, onArrow);
            Assert.AreSame(cube.GetComponent<ISelectable>(), selection.Current, "A press on an arrow selects nothing else and deselects nothing.");
            yield return null;
            Assert.IsTrue(gizmo.Visible);

            // On the cube's own face, inside the rings: the obstacle is dragged freely, as before.
            var onCube = new Vector2(0.1f, 0.1f);
            Emit(IntentKind.BeginDrag, onCube);
            Assert.IsFalse(handles.IsDragging);
            Assert.IsTrue(dragBinding.IsDragging(source.id));
            Emit(IntentKind.EndDrag, onCube);

            // The obstacle comes first where a handle is seen in front of it. Straight at the
            // cube's middle the arrow that points at the pointer is in the way, and half-way up
            // the middle the ring that is seen edge-on: both are seen through, and the drag is
            // the obstacle's own.
            foreach (Vector2 through in new[] { Vector2.zero, new Vector2(0f, 0.08f) })
            {
                Assert.IsTrue(router.RaycastIncludingUi(new Ray(Origin + (Vector3)through, Vector3.forward), out RaycastHit first));
                Assert.IsTrue(gizmo.TryGetHandle(first.collider, out _), "A handle is what the ray meets first.");
                Emit(IntentKind.BeginDrag, through);
                Assert.IsFalse(handles.IsDragging, "It is not caught there.");
                Assert.IsTrue(dragBinding.IsDragging(source.id), "The obstacle is.");
                Assert.IsTrue(cube.GetComponent<XRGrabInteractable>().enabled, "And it can still be grabbed by an interactor.");
                Emit(IntentKind.EndDrag, through);
            }
            Vector3 at = cube.transform.position;
            Emit(IntentKind.BeginDrag, Vector2.zero);
            for (int i = 0; i < 80; i++) Emit(IntentKind.Drag, new Vector2(0.2f, 0.1f));
            Emit(IntentKind.EndDrag, new Vector2(0.2f, 0.1f));
            Assert.AreEqual(0.2f, (cube.transform.position - at).x, 0.01f);
            Assert.AreEqual(0.1f, (cube.transform.position - at).y, 0.01f, "Freely: not along one axis.");
            yield return null;
            Physics.SyncTransforms();

            // Past everything: nothing.
            Emit(IntentKind.BeginDrag, new Vector2(0f, 5f));
            Assert.IsFalse(handles.IsDragging);
            Emit(IntentKind.EndDrag, new Vector2(0f, 5f));

            // A press past everything deselects, as it always did.
            Emit(IntentKind.Select, new Vector2(0f, 5f));
            Assert.IsNull(selection.Current);
        }

        [UnityTest]
        public IEnumerator AnObstacleARobotCarries_HasNoHandles_AndADragEndsWhenItIsPickedUp()
        {
            yield return SelectCube();
            ObstacleGizmo gizmo = handles.Gizmo;
            var gate = cube.GetComponent<SelectableGrabController>();
            var onArrow = new Vector2(gizmo.Radius + 0.06f, 0f);

            // Picked up while a handle is held: the drag ends with what it had done.
            Emit(IntentKind.BeginDrag, onArrow);
            for (int i = 0; i < 80; i++) Emit(IntentKind.Drag, onArrow + new Vector2(0.1f, 0f));
            gate.SetLocked(true);
            Emit(IntentKind.Drag, onArrow + new Vector2(0.4f, 0f));
            Assert.IsFalse(handles.IsDragging);
            Assert.AreEqual(0.1f, (cube.transform.position - CubeAt).x, 0.01f);
            Assert.IsFalse(cube.GetComponent<XRGrabInteractable>().enabled, "Still carried: the end of the drag does not unlock it.");

            yield return null;
            Assert.IsFalse(gizmo.Visible, "What a robot carries has no handles.");
            Physics.SyncTransforms();
            Emit(IntentKind.BeginDrag, onArrow + new Vector2(0.1f, 0f));
            Assert.IsFalse(handles.IsDragging);

            gate.SetLocked(false);
            yield return null;
            Assert.IsTrue(gizmo.Visible, "Put down again, it has them back.");
        }

        // ---- what a drag means, without a scene ---------------------------------------------

        [Test]
        public void TryAlong_IsThePlaceOnALineNearestToTheRay_AndRefusesARayAlongTheLine()
        {
            var ray = new Ray(new Vector3(0.4f, 0.3f, -2f), Vector3.forward);
            Assert.IsTrue(ObstacleGizmo.TryAlong(Vector3.zero, Vector3.right, ray, out float along));
            Assert.AreEqual(0.4f, along, 1e-5f);

            // A slanted line: the pointer's sideways position still says where on it.
            Vector3 slanted = new Vector3(1f, 0f, 1f).normalized;
            Assert.IsTrue(ObstacleGizmo.TryAlong(Vector3.zero, slanted, new Ray(new Vector3(0.5f, 0f, -2f), Vector3.forward), out along));
            Assert.AreEqual(0.5f * Mathf.Sqrt(2f), along, 1e-4f);

            Assert.IsFalse(ObstacleGizmo.TryAlong(Vector3.zero, Vector3.forward, ray, out _), "Looking along the line says nothing.");
            Assert.IsFalse(ObstacleGizmo.TryAlong(Vector3.zero, Vector3.right, new Ray(new Vector3(0.4f, 0f, 2f), Vector3.forward), out _),
                "The line is behind the pointer.");
        }

        [Test]
        public void TryAngle_IsHowFarThePointerWentRoundTheAxis_AndRefusesARayAlongThePlane()
        {
            Ray At(float x, float y) => new Ray(new Vector3(x, y, -2f), Vector3.forward);

            Assert.IsTrue(ObstacleGizmo.TryAngle(Vector3.zero, Vector3.forward, At(0.2f, 0f), At(0f, 0.2f), out float degrees));
            Assert.AreEqual(Vector3.SignedAngle(Vector3.right, Vector3.up, Vector3.forward), degrees, 1e-3f);
            // The same turn applied to the start gives the end.
            Assert.Less(Vector3.Distance(Vector3.up, Quaternion.AngleAxis(degrees, Vector3.forward) * Vector3.right), 1e-4f);

            Assert.IsTrue(ObstacleGizmo.FacesPlane(Vector3.forward, At(0f, 0f)));
            Assert.IsFalse(ObstacleGizmo.FacesPlane(Vector3.right, At(0f, 0f)));
            Assert.IsFalse(ObstacleGizmo.TryAngle(Vector3.zero, Vector3.right, At(0.2f, 0f), At(0f, 0.2f), out _));
        }
    }
}
