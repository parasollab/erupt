using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Erupt.Environment;
using Erupt.Interaction;
using Erupt.Ui;
using Erupt.UiBindings;

namespace Erupt.Environment.Tests
{
    /// <summary>
    /// Where the Scene tab puts a new shape (on the surface the user looks at, not inside it and
    /// not inside a robot), and the snap verb saying so when there is nothing to snap to.
    /// </summary>
    public class ScenePlacementTests
    {
        private readonly List<GameObject> made = new();
        private static readonly Vector3 Origin = new Vector3(120f, 1.5f, 0f);

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in made) if (go != null) Object.DestroyImmediate(go);
            made.Clear();
        }

        private GameObject Box(string name, Vector3 position, Vector3 scale)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.position = position;
            go.transform.localScale = scale;
            made.Add(go);
            return go;
        }

        [UnityTest]
        public IEnumerator ANewShape_RestsOnTheSurfaceTheUserLooksAt()
        {
            // A table top 1.2 m ahead and below the eyes.
            Box("table", Origin + new Vector3(0f, -0.8f, 1.2f), new Vector3(2f, 0.1f, 2f));
            yield return null;
            Physics.SyncTransforms();
            Vector3 gaze = new Vector3(0f, -0.75f, 1.2f).normalized;

            Vector3 at = ScenePlacementTab.PlacementAlong(Origin, gaze, 2f, 0.3f);

            float tableTop = Origin.y - 0.75f;
            Assert.AreEqual(tableTop + 0.15f, at.y, 0.005f, "Half the shape's size above the table top: resting on it.");
            Assert.Less(Vector3.Distance(Origin, at), 2f);
        }

        [UnityTest]
        public IEnumerator WithNothingInReach_ItGoesTheReachAhead_AndARobotIsNotASurface()
        {
            Vector3 ahead = Vector3.forward;
            Assert.AreEqual(Origin + ahead * 2f, ScenePlacementTab.PlacementAlong(Origin, ahead, 2f, 0.3f));

            // A robot link in the line of sight, a wall behind it.
            GameObject link = Box("link", Origin + ahead * 1f, Vector3.one * 0.2f);
            link.AddComponent<ArticulationBody>();
            Box("wall", Origin + ahead * 1.8f, new Vector3(3f, 3f, 0.1f));
            yield return null;
            Physics.SyncTransforms();

            Vector3 at = ScenePlacementTab.PlacementAlong(Origin, ahead, 2f, 0.3f);
            Assert.AreEqual(Origin.z + 1.75f - 0.15f, at.z, 0.005f, "Against the wall, past the robot.");

            // A surface beyond the reach does not pull the shape to it.
            Assert.AreEqual(Origin + ahead * 0.5f, ScenePlacementTab.PlacementAlong(Origin, ahead, 0.5f, 0.3f));
        }

        // Clear Objects takes away what the user added and nothing else, as one undo step.
        [UnityTest]
        public IEnumerator ClearObjects_RemovesWhatTheUserAdded_LeavesTheRest_AndIsOneUndoStep()
        {
            var erupt = new GameObject("ERUPT");
            made.Add(erupt);
            var registry = erupt.AddComponent<EnvironmentRegistry>();
            var selection = erupt.AddComponent<SelectionService>();
            var rig = erupt.AddComponent<TierUiRig>();
            erupt.AddComponent<ObstacleVerbBindings>();
            var tab = erupt.AddComponent<ScenePlacementTab>();
            yield return null;   // the tab is built and the verbs are bound on Start

            Assert.IsNotNull(tab.ClearButton);
            Assert.IsFalse(tab.ClearButton.interactable, "Nothing to clear yet.");
            Assert.AreEqual(4, tab.Tab.Content.GetComponentsInChildren<UnityEngine.UI.Button>(true).Length,
                "Three Add buttons and Clear Objects.");

            // What the scene came with, and what a planner's scene put there.
            GameObject furniture = Erupt.Obstacles.ObstacleFactory.Create(new Erupt.Obstacles.ObstacleSnapshot
            {
                PrimitiveType = PrimitiveType.Cube, Name = "counter", ObjectId = "counter",
                Position = Origin + new Vector3(3f, 0f, 0f), Rotation = Quaternion.identity, Scale = Vector3.one * 0.5f
            }, registry);
            made.Add(furniture);
            GameObject mirrored = Box("from_moveit", Origin + new Vector3(4f, 0f, 0f), Vector3.one * 0.2f);
            registry.Adopt(mirrored, "from_moveit", EnvironmentOwner.Remote, PrimitiveType.Cube, false);
            Assert.IsFalse(tab.ClearButton.interactable, "Neither of them is the user's.");

            // What the user adds: two shapes, a copy of the furniture, and a shape a robot then picks up.
            GameObject cube = tab.Add(PrimitiveType.Cube);
            GameObject sphere = tab.Add(PrimitiveType.Sphere);
            GameObject carried = tab.Add(PrimitiveType.Cylinder);
            made.Add(cube); made.Add(sphere); made.Add(carried);
            selection.Select(furniture.GetComponent<ISelectable>());
            Assert.IsFalse(rig.TierTwo.Model.Invoke("duplicate").IsRefused);
            GameObject copy = selection.Current.GameObject;
            made.Add(copy);
            Assert.AreNotSame(furniture, copy);
            Assert.IsTrue(copy.GetComponent<EnvironmentObject>().AddedByUser, "A copy is the user's, whatever it is a copy of.");
            Assert.IsFalse(furniture.GetComponent<EnvironmentObject>().AddedByUser);
            string cubeId = cube.GetComponent<EnvironmentObject>().Id;
            var hand = new GameObject("hand");
            made.Add(hand);
            registry.Attach(carried.GetComponent<EnvironmentObject>().Id, hand.transform);
            Assert.IsTrue(tab.ClearButton.interactable);
            Assert.AreEqual(6, registry.Count);

            // The copy is the selection, and it is one of the things that go.
            int history = 0;
            rig.UndoStack.Changed += () => history++;
            tab.ClearButton.onClick.Invoke();
            yield return null;

            Assert.AreEqual(3, registry.Count, "The furniture, the mirrored object and what the robot carries stay.");
            Assert.IsTrue(registry.TryGet("counter", out _));
            Assert.IsTrue(registry.TryGet("from_moveit", out _));
            Assert.IsTrue(carried != null, "What a robot is carrying is left in its hand.");
            Assert.IsTrue(cube == null && sphere == null && copy == null, "The shapes and the copy are gone.");
            Assert.IsNull(selection.Current, "The selection went with its object.");
            Assert.AreEqual(1, history, "One step on the undo stack.");
            Assert.AreEqual("Clear Objects", rig.UndoStack.NextUndoLabel);
            Assert.IsFalse(tab.ClearButton.interactable, "Nothing left to clear.");
            Assert.AreEqual(0, tab.ClearAdded(), "Pressed again, it does nothing.");

            // Undo brings all of them back, under their ids, still the user's.
            rig.UndoStack.Undo();
            yield return null;
            Assert.AreEqual(6, registry.Count);
            Assert.IsTrue(registry.TryGetObject(cubeId, out EnvironmentObject restored));
            made.Add(restored.gameObject);
            Assert.IsTrue(restored.AddedByUser);
            Assert.AreEqual(PrimitiveType.Cube, restored.Primitive);
            Assert.IsTrue(tab.ClearButton.interactable);
            foreach (EnvironmentObject obj in new List<EnvironmentObject>(registry.All)) made.Add(obj.gameObject);

            rig.UndoStack.Redo();
            yield return null;
            Assert.AreEqual(3, registry.Count);
        }

        [UnityTest]
        public IEnumerator SnapToSurface_WithNoSurfaceBelow_IsARefusal()
        {
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("no interaction sources found"));
            var routerGo = new GameObject("router");
            made.Add(routerGo);
            var router = routerGo.AddComponent<InteractionRouter>();
            var refusals = new List<InteractionRefusal>();
            router.Refused += refusals.Add;

            var erupt = new GameObject("ERUPT");
            made.Add(erupt);
            var selection = erupt.AddComponent<SelectionService>();
            var rig = erupt.AddComponent<TierUiRig>();
            erupt.AddComponent<ObstacleVerbBindings>();
            yield return null;   // the bindings bind on Start

            GameObject floating = Box("floating", Origin + Vector3.up * 30f, Vector3.one * 0.2f);
            var marker = floating.AddComponent<SelectableMarker>();
            marker.SetKind(SelectionKind.Obstacle);
            selection.Select(marker);
            yield return null;

            Vector3 before = floating.transform.position;
            Assert.IsFalse(rig.TierTwo.Model.Invoke("snap").IsRefused, "The verb itself ran.");
            Assert.AreEqual(before, floating.transform.position);
            Assert.AreEqual(1, refusals.Count, "Snap used to do nothing, silently.");
            StringAssert.Contains("no surface below", refusals[0].Reason);
            Assert.AreEqual(before, refusals[0].WorldPoint);
            Assert.IsFalse(rig.UndoStack.CanUndo, "Nothing happened, so there is nothing to undo.");
        }
    }
}
