using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Erupt.Environment;
using Erupt.Interaction;
using Erupt.Interaction.Tests;
using Erupt.Obstacles;
using Erupt.Ui;
using Erupt.UiBindings;

namespace Erupt.Environment.Tests
{
    /// <summary>
    /// A menu that has come up in the way is carried somewhere else by its title bar, with the
    /// drag every input source has: the menu on a selection and the resize panel keep the
    /// distance the user gave them while they follow their object, and the tier 3 panel stays
    /// where it is put until it is opened again. Buttons are still pressed, not dragged.
    /// </summary>
    public class PanelMoverTests
    {
        private GameObject eruptGo, routerGo, sourceGo, registryHost, cameraGo, cube;
        private InteractionRouter router;
        private TestInteractionSource source;
        private SelectionService selection;
        private TierUiRig rig;
        private EnvironmentRegistry registry;
        private double time;

        // Far from whatever other tests left behind. The viewer and the test source look along +Z.
        private static readonly Vector3 Origin = new Vector3(260f, 1.2f, 0f);
        private static readonly Vector3 CubeAt = Origin + Vector3.forward * 2f;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            cameraGo = new GameObject("viewer") { tag = "MainCamera" };
            cameraGo.transform.position = Origin;
            cameraGo.AddComponent<Camera>();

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
            eruptGo.AddComponent<ObstacleVerbBindings>();
            eruptGo.AddComponent<ObstacleDragBinding>();

            cube = ObstacleFactory.Create(new ObstacleSnapshot
            {
                PrimitiveType = PrimitiveType.Cube,
                Name = "menu_cube",
                ObjectId = "menu_cube",
                Position = CubeAt,
                Rotation = Quaternion.identity,
                Scale = Vector3.one * 0.3f
            }, registry);
            yield return null;
            yield return null;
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
            Object.DestroyImmediate(cameraGo);
        }

        private void Emit(IntentKind kind, Vector2 at)
        {
            time += 0.02;
            source.EmitAt(kind, new Vector3(at.x, at.y, Origin.z), Modality.Mouse, time);
        }

        // Where the source has to stand for its ray to meet a point of a panel's part: the panels
        // face the viewer, who looks along +Z, so it is the point itself, taken back to the source's plane.
        private static Vector2 Onto(RectTransform part, float across = 0.5f, float up = 0.5f)
        {
            Canvas.ForceUpdateCanvases();
            var corners = new Vector3[4];
            part.GetWorldCorners(corners);   // bottom left, top left, top right, bottom right
            Vector3 point = Vector3.Lerp(Vector3.Lerp(corners[0], corners[3], across), Vector3.Lerp(corners[1], corners[2], across), up);
            return new Vector2(point.x, point.y);
        }

        private IEnumerator Carry(Vector2 from, Vector2 by)
        {
            Emit(IntentKind.BeginDrag, from);
            for (int i = 0; i < 80; i++) Emit(IntentKind.Drag, from + by);   // the router smooths a drag
            yield return null;   // the owner places the panel
        }

        private IEnumerator SelectCube()
        {
            selection.Select(cube.GetComponent<ISelectable>());
            yield return null;
            yield return null;
            yield return null;
            Physics.SyncTransforms();
        }

        [UnityTest]
        public IEnumerator TheMenuOnASelection_IsCarriedByItsHeader_FollowsItsObject_AndANewSelectionStartsAfresh()
        {
            yield return SelectCube();
            ContextualMenuView menu = rig.TierTwo;
            PanelMover mover = menu.Mover;
            Assert.IsNotNull(mover);
            Assert.IsNotNull(mover.Handle, "The header is what the menu is carried by.");
            Vector3 stood = menu.Canvas.transform.position;
            var grab = cube.GetComponent<XRGrabInteractable>();
            Assert.IsTrue(grab.enabled);

            // A button is pressed, not dragged: neither a verb nor Hide in the header takes hold.
            Emit(IntentKind.BeginDrag, Onto((RectTransform)menu.ButtonFor("delete").transform));
            Assert.IsFalse(mover.IsDragging);
            Emit(IntentKind.EndDrag, Vector2.zero);
            Emit(IntentKind.BeginDrag, Onto((RectTransform)menu.MinimiseButton.transform));
            Assert.IsFalse(mover.IsDragging);
            Emit(IntentKind.EndDrag, Vector2.zero);

            // The header does, away from Hide.
            Vector2 header = Onto(mover.Handle, 0.4f);
            var by = new Vector2(0.35f, 0.12f);
            yield return Carry(header, by);
            Assert.IsTrue(mover.IsDragging);
            Assert.IsTrue(PanelMover.AnyDragging);
            Assert.IsFalse(grab.enabled, "The same squeeze must not pick up the obstacle behind the menu.");
            Assert.IsTrue(rig.GetComponent<ObstacleDragBinding>().Handles.Gizmo.Visible, "The arrows and rings stay while the menu is carried.");
            Vector3 carried = menu.Canvas.transform.position;
            Assert.AreEqual(stood.x + by.x, carried.x, 0.01f);
            Assert.AreEqual(stood.y + by.y, carried.y, 0.01f);
            Assert.AreEqual(stood.z, carried.z, 0.01f, "It keeps its distance from the pointer.");

            Emit(IntentKind.EndDrag, header + by);
            Assert.IsFalse(mover.IsDragging);
            Assert.IsFalse(PanelMover.AnyDragging);
            Assert.IsTrue(grab.enabled);
            yield return null;
            Assert.Less(Vector3.Distance(carried, menu.Canvas.transform.position), 1e-4f, "It stays where it was put.");
            Assert.AreSame(cube.GetComponent<ISelectable>(), selection.Current, "Carrying a menu changes no selection.");

            // It still belongs to its object: when the object moves, the menu moves with it.
            // (The menu stands a little towards the viewer from its object, so it moves a little less far sideways.)
            Vector3 offset = mover.Offset;
            Assert.AreEqual(by.x, offset.x, 0.01f);
            Assert.AreEqual(by.y, offset.y, 0.01f);
            cube.transform.position += new Vector3(-0.2f, 0f, 0f);
            yield return null;
            yield return null;
            Assert.AreEqual(carried.x - 0.2f, menu.Canvas.transform.position.x, 0.03f);
            Assert.AreEqual(carried.y, menu.Canvas.transform.position.y, 0.01f);
            Assert.Less(Vector3.Distance(offset, mover.Offset), 1e-5f, "As far from its usual place as the user put it.");

            // The buttons work where the menu stands now.
            Physics.SyncTransforms();
            Assert.IsFalse(menu.Model.Invoke("snap").IsRefused);

            // Selected again, the menu stands in its usual place.
            selection.ClearSelection();
            yield return null;
            yield return SelectCube();
            Vector3 again = menu.Canvas.transform.position;
            Assert.AreEqual(stood.x - 0.2f, again.x, 0.03f);
            Assert.AreEqual(stood.y, again.y, 0.01f);
            Assert.AreEqual(Vector3.zero, mover.Offset);
        }

        [UnityTest]
        public IEnumerator TheResizePanel_IsCarriedByItsHeader_AndStandsInItsUsualPlaceWhenOpenedAgain()
        {
            yield return SelectCube();
            Assert.IsFalse(rig.TierTwo.Model.Invoke("resize").IsRefused);
            yield return null;
            yield return null;
            ObstacleResizeWidget widget = eruptGo.GetComponentInChildren<ObstacleResizeWidget>();
            Assert.IsTrue(widget.IsOpen);
            PanelMover mover = widget.Mover;
            Assert.IsNotNull(mover.Handle);
            Vector3 stood = widget.Canvas.transform.position;
            Vector3 size = cube.transform.localScale;
            Physics.SyncTransforms();

            // A plus button is pressed, not dragged.
            Button plus = widget.Canvas.GetComponentsInChildren<Button>()[1];
            Emit(IntentKind.BeginDrag, Onto((RectTransform)plus.transform));
            Assert.IsFalse(mover.IsDragging);
            Emit(IntentKind.EndDrag, Vector2.zero);

            Vector2 header = Onto(mover.Handle);
            var by = new Vector2(0.25f, 0.3f);
            yield return Carry(header, by);
            Assert.IsTrue(mover.IsDragging);
            Emit(IntentKind.EndDrag, header + by);
            yield return null;
            Vector3 carried = widget.Canvas.transform.position;
            Assert.AreEqual(stood.x + by.x, carried.x, 0.01f);
            Assert.AreEqual(stood.y + by.y, carried.y, 0.01f);
            Assert.AreEqual(size, cube.transform.localScale, "Carrying the panel resizes nothing.");
            Assert.IsTrue(widget.IsOpen);

            // Closed and opened again, it stands beside the obstacle as it always did.
            Assert.IsFalse(rig.TierTwo.Model.Invoke("resize").IsRefused);
            yield return null;
            Assert.IsFalse(widget.IsOpen);
            Assert.IsFalse(rig.TierTwo.Model.Invoke("resize").IsRefused);
            yield return null;
            yield return null;
            Assert.Less(Vector3.Distance(stood, widget.Canvas.transform.position), 0.01f);
        }

        [UnityTest]
        public IEnumerator TheTierThreePanel_IsCarriedByTheBarAlongItsTop_AndOpensInFrontOfTheUserAgain()
        {
            rig.AddTab("things", "Things", content => UiBuilder.CreateButton("Thing", content, "Thing", new Vector2(300f, 60f)));
            rig.SummonTab("things");
            yield return null;
            yield return null;
            TabbedPanelView panel = rig.TierThree;
            Assert.IsTrue(panel.IsOpen);
            PanelMover mover = panel.Mover;
            Assert.IsNotNull(mover.Handle, "Every tab's header is a button, so the panel has a bar of its own to be carried by.");
            Vector3 opened = panel.transform.position;
            Quaternion facing = panel.transform.rotation;
            Physics.SyncTransforms();

            // A tab's header and the middle of the panel do not take hold.
            Emit(IntentKind.BeginDrag, Onto((RectTransform)panel.Canvas.transform, 0.5f, 0.4f));
            Assert.IsFalse(mover.IsDragging);
            Emit(IntentKind.EndDrag, Vector2.zero);

            Vector2 bar = Onto(mover.Handle);
            yield return null;
            Assert.IsFalse(mover.IsLit, "The test's pointer stands elsewhere.");
            var by = new Vector2(-0.3f, 0.15f);
            yield return Carry(bar, by);
            Assert.IsTrue(mover.IsDragging);
            Assert.IsTrue(mover.IsLit, "The bar is drawn bright while the panel is carried.");
            Emit(IntentKind.EndDrag, bar + by);
            yield return null;
            Vector3 carried = panel.transform.position;
            Assert.AreEqual(opened.x + by.x, carried.x, 0.01f);
            Assert.AreEqual(opened.y + by.y, carried.y, 0.01f);
            Assert.AreEqual(opened.z, carried.z, 0.01f);
            Assert.Less(Quaternion.Angle(facing, panel.transform.rotation), 0.5f, "Carried by a pointer that moved with it, it has not turned.");
            Assert.IsTrue(panel.IsOpen);

            // It stays there while it is open, and opens in front of the user the next time.
            yield return null;
            Assert.Less(Vector3.Distance(carried, panel.transform.position), 1e-4f);
            rig.ToggleTierThree();
            Assert.IsFalse(panel.IsOpen);
            Assert.IsFalse(PanelMover.AnyDragging);
            rig.ToggleTierThree();
            yield return null;
            Assert.Less(Vector3.Distance(opened, panel.transform.position), 0.01f);
        }

        // Carried round the user by a pointer that turns where it stands (a controller in the
        // hand), the panel turns with the line of sight and keeps facing them; a flat view
        // switches that off and the panel stays square to the screen.
        [UnityTest]
        public IEnumerator CarriedRoundTheUser_ThePanelKeepsFacingThem_UnlessTheViewIsFlat()
        {
            rig.AddTab("things", "Things", content => UiBuilder.CreateButton("Thing", content, "Thing", new Vector2(300f, 60f)));
            rig.SummonTab("things");
            yield return null;
            yield return null;
            TabbedPanelView panel = rig.TierThree;
            PanelMover mover = panel.Mover;
            Assert.IsTrue(mover.TurnsWithViewer, "A headset is the rule; a flat view says otherwise.");
            Physics.SyncTransforms();

            foreach (bool turns in new[] { true, false })
            {
                mover.TurnsWithViewer = turns;
                Vector3 hand = Origin + new Vector3(0f, -0.3f, 0f);
                Vector3 bar = mover.Handle.TransformPoint(mover.Handle.rect.center);
                Quaternion facing = panel.transform.rotation;
                Vector3 stood = panel.transform.position;

                // The hand stays where it is and turns a sixth of a turn to the right.
                Vector3 aim = (bar - hand).normalized;
                void Point(IntentKind kind, float degrees)
                {
                    time += 0.02;
                    var pose = new Pose(hand, Quaternion.LookRotation(Quaternion.AngleAxis(degrees, Vector3.up) * aim));
                    var sample = new InteractionSample(Modality.Controller, 1f, time, pose, source.id);
                    source.EmitIntent(new InteractionIntent(kind, sample, new Ray(hand, pose.rotation * Vector3.forward), false, default, Vector2.zero));
                }
                Point(IntentKind.BeginDrag, 0f);
                Assert.IsTrue(mover.IsDragging);
                for (int i = 0; i < 80; i++) Point(IntentKind.Drag, 60f);
                Point(IntentKind.EndDrag, 60f);

                Vector3 toPanelBefore = Vector3.ProjectOnPlane(stood - hand, Vector3.up), toPanelNow = Vector3.ProjectOnPlane(panel.transform.position - hand, Vector3.up);
                float went = Vector3.SignedAngle(toPanelBefore, toPanelNow, Vector3.up);
                if (turns)
                {
                    // As if fixed to the pointer: the same angle, at the same distance.
                    Assert.AreEqual(60f, went, 1.5f, "It went round the hand with the pointer.");
                    Assert.AreEqual(toPanelBefore.magnitude, toPanelNow.magnitude, 0.02f);
                }
                else Assert.Greater(went, 40f, "It went with the pointer.");
                float turned = Vector3.SignedAngle(facing * Vector3.forward, panel.transform.rotation * Vector3.forward, Vector3.up);
                Assert.AreEqual(turns ? 60f : 0f, turned, 1.5f, turns ? "And turned with it, so it still faces the user." : "A flat view keeps it square to the screen.");

                rig.ToggleTierThree();
                rig.ToggleTierThree();
                yield return null;
                yield return null;
                Physics.SyncTransforms();
            }
        }

        // An obstacle may be called anything. A long name goes onto a second line and is drawn
        // smaller in the header of the resize panel (all of it, clear of the grip, at a size
        // that can be read) and in the header of its menu.
        [UnityTest]
        public IEnumerator ALongName_IsFittedIntoTheHeaders_NotCutOff()
        {
            cube.name = "Workbench_Combined_low_1_from_the_scene";
            yield return SelectCube();
            Assert.IsFalse(rig.TierTwo.Model.Invoke("resize").IsRefused);
            yield return null;
            yield return null;
            Canvas.ForceUpdateCanvases();

            ObstacleResizeWidget widget = eruptGo.GetComponentInChildren<ObstacleResizeWidget>();
            TMPro.TextMeshProUGUI header = widget.Header;
            header.ForceMeshUpdate();
            Assert.AreEqual("Resize Workbench_Combined_low_1_from_the_scene", UiBuilder.Unbroken(header.text));
            Assert.Less(header.fontSize, 24f, "Drawn smaller than a short name is.");
            Assert.GreaterOrEqual(header.fontSize, 16f, "But at a size that can be read: it has a second line.");
            Assert.AreEqual(2, header.textInfo.lineCount);
            Assert.IsFalse(header.isTextTruncated, "All of the name is there.");
            float room = header.rectTransform.rect.width - header.margin.x - header.margin.z;
            Assert.Greater(room, 250f);
            Assert.LessOrEqual(header.textBounds.size.x, room + 0.5f, "Inside the panel, clear of the grip.");
            Assert.LessOrEqual(header.textBounds.size.y, header.rectTransform.rect.height + 0.5f);

            TMPro.TextMeshProUGUI menuHeader = null;
            foreach (var label in rig.TierTwo.Canvas.GetComponentsInChildren<TMPro.TextMeshProUGUI>())
                if (label.name == "Header") menuHeader = label;
            Assert.IsNotNull(menuHeader);
            menuHeader.ForceMeshUpdate();
            Assert.Less(menuHeader.fontSize, 24f);
            Assert.GreaterOrEqual(menuHeader.fontSize, 13f);
            Assert.IsFalse(menuHeader.isTextTruncated, "All of the name is in the menu's header too.");
            float menuRoom = menuHeader.rectTransform.rect.width - menuHeader.margin.x - menuHeader.margin.z;
            Assert.LessOrEqual(menuHeader.textBounds.size.x, menuRoom + 0.5f, "Between the grip and Hide, not under them.");
            Assert.LessOrEqual(menuHeader.textBounds.size.y, menuHeader.rectTransform.rect.height + 0.5f);

            // A short name is drawn at the size it always was.
            Assert.IsFalse(rig.TierTwo.Model.Invoke("resize").IsRefused);
            cube.name = "Cube";
            selection.ClearSelection();
            yield return null;
            yield return SelectCube();
            Assert.IsFalse(rig.TierTwo.Model.Invoke("resize").IsRefused);
            yield return null;
            yield return null;
            Canvas.ForceUpdateCanvases();
            widget.Header.ForceMeshUpdate();
            Assert.AreEqual(24f, widget.Header.fontSize, 0.01f);
        }

        [UnityTest]
        public IEnumerator APanelBehindSomething_IsNotTakenHoldOf()
        {
            yield return SelectCube();
            PanelMover mover = rig.TierTwo.Mover;
            Vector2 header = Onto(mover.Handle, 0.4f);

            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.position = Origin + Vector3.forward * 1f + new Vector3(header.x - Origin.x, header.y - Origin.y, 0f);
            wall.transform.localScale = new Vector3(0.5f, 0.5f, 0.05f);
            Physics.SyncTransforms();
            Emit(IntentKind.BeginDrag, header);
            Assert.IsFalse(mover.IsDragging, "The first thing the ray meets has to be the header.");
            Emit(IntentKind.EndDrag, header);
            Object.DestroyImmediate(wall);
            yield return null;
        }
    }
}
