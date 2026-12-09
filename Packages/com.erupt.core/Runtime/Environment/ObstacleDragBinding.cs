using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Erupt.Interaction;
using Erupt.Obstacles;
using Erupt.Ui;

namespace Erupt.Environment
{
    /// <summary>
    /// Moves the selected obstacle with a drag intent, for an input source that has no XR
    /// interactor of its own (the mouse). Obstacles are XR grab interactables; this is not a
    /// second way of holding them, only the router's drag applied to the same objects under
    /// the same rule: an obstacle moves when it is the selection and its grab interactable is
    /// enabled (it is not while a robot carries it).
    /// </summary>
    /// <remarks>
    /// A controller's grip raises the drag intent and grabs through XRI with the same squeeze.
    /// The moment an XR interactor holds the obstacle, this binding lets go and leaves it to
    /// XRI, so a headset session behaves exactly as it did.
    ///
    /// It also brings the arrows and rings round the selected obstacle
    /// (<see cref="ObstacleGizmoBinding"/>, <see cref="Handles"/>), which move it along one
    /// axis and turn it about one, for every input source.
    /// </remarks>
    public class ObstacleDragBinding : MonoBehaviour
    {
        [SerializeField] private InteractionRouter router;
        [SerializeField] private SelectionService selection;
        [Tooltip("Moves are recorded on this rig's undo stack. Found in the scene if empty.")]
        [SerializeField] private TierUiRig rig;
        [Tooltip("Show arrows and rings round the selected obstacle: an arrow moves it along one of its axes, a ring turns it about one. " +
                 "Off leaves the free drag and the grab only.")]
        [SerializeField] private bool showHandles = true;

        /// <summary>The arrows and rings round the selected obstacle; null when they are switched off or before the component has started.</summary>
        public ObstacleGizmoBinding Handles { get; private set; }

        private sealed class Drag
        {
            public Transform target;
            public XRGrabInteractable grab;
            public float distance;
            public Vector3 offset;
            public Vector3 startPosition, startScale;
            public Quaternion startRotation;
        }

        private readonly Dictionary<string, Drag> drags = new();
        private InteractionRouter subscribed;

        /// <summary>Whether an input source is moving an obstacle through this binding.</summary>
        public bool IsDragging(string sourceId) => drags.ContainsKey(sourceId ?? "default");

        /// <summary>Use this router (found in the scene when none is given).</summary>
        public void SetRouter(InteractionRouter target)
        {
            router = target;
            if (isActiveAndEnabled) Subscribe();
            if (Handles != null) Handles.SetRouter(target);
        }

        private void OnEnable() => Subscribe();

        private void Start()
        {
            // The router may wake after this component.
            Subscribe();

            // The handles are another way of moving the same obstacles under the same rule, so
            // they come with this component and no scene has to add them.
            if (!showHandles) return;
            if (!TryGetComponent(out ObstacleGizmoBinding handles)) handles = gameObject.AddComponent<ObstacleGizmoBinding>();
            if (router != null) handles.SetRouter(router);
            handles.SetFreeDrag(this);
            Handles = handles;
        }

        private void OnDisable()
        {
            if (subscribed != null)
            {
                subscribed.BeginDrag -= OnBeginDrag;
                subscribed.Drag -= OnDrag;
                subscribed.EndDrag -= OnEndDrag;
                subscribed = null;
            }
            drags.Clear();
        }

        private void Subscribe()
        {
            if (router == null) router = FindFirstObjectByType<InteractionRouter>();
            if (router == null || ReferenceEquals(subscribed, router)) return;
            if (subscribed != null)
            {
                subscribed.BeginDrag -= OnBeginDrag;
                subscribed.Drag -= OnDrag;
                subscribed.EndDrag -= OnEndDrag;
            }
            subscribed = router;
            router.BeginDrag += OnBeginDrag;
            router.Drag += OnDrag;
            router.EndDrag += OnEndDrag;
        }

        private static string SourceOf(InteractionIntent intent) => intent.Sample.SourceId ?? "default";

        private void OnBeginDrag(InteractionIntent intent)
        {
            if (!intent.HasHit) return;
            BeginDragOn(intent, intent.Target, intent.Hit.distance);
        }

        /// <summary>
        /// Begin moving the obstacle a drag points at, under the rule of every drag here (the
        /// selection, while it can be grabbed). The router's own intent names what its ray met;
        /// this is for whoever knows that the ray, past something of theirs that stopped it,
        /// is on the obstacle: the arrows and rings round the selected obstacle stand in front
        /// of it, and a drag on the obstacle seen through them is still a drag of the obstacle.
        /// </summary>
        /// <param name="pointedAt">The object the ray is on (the obstacle, or a part of it).</param>
        /// <param name="distance">How far along the intent's ray that is.</param>
        /// <returns>True when the drag began.</returns>
        public bool BeginDragOn(InteractionIntent intent, GameObject pointedAt, float distance)
        {
            string source = SourceOf(intent);
            if (drags.ContainsKey(source)) return false;

            ISelectable hit = SelectionService.Resolve(pointedAt);
            if (hit == null || hit.Kind != SelectionKind.Obstacle || hit.GameObject == null) return false;
            // Like a grab: only what is selected moves.
            if (selection == null) selection = FindFirstObjectByType<SelectionService>();
            if (selection == null || !ReferenceEquals(selection.Current, hit)) return false;

            var grab = hit.GameObject.GetComponent<XRGrabInteractable>();
            if (grab == null || !grab.enabled || grab.isSelected) return false;

            Transform target = hit.GameObject.transform;
            drags[source] = new Drag
            {
                target = target,
                grab = grab,
                distance = distance,
                offset = target.position - intent.Ray.GetPoint(distance),
                startPosition = target.position,
                startRotation = target.rotation,
                startScale = target.localScale
            };
            return true;
        }

        private void OnDrag(InteractionIntent intent)
        {
            string source = SourceOf(intent);
            if (!drags.TryGetValue(source, out Drag drag)) return;

            // Gone, locked (a robot picked it up), or an XR interactor has it: not ours any more.
            if (drag.target == null || drag.grab == null || !drag.grab.enabled || drag.grab.isSelected)
            {
                drags.Remove(source);
                return;
            }
            drag.target.position = intent.Ray.GetPoint(drag.distance) + drag.offset;
        }

        private void OnEndDrag(InteractionIntent intent)
        {
            string source = SourceOf(intent);
            if (!drags.TryGetValue(source, out Drag drag)) return;
            drags.Remove(source);
            if (drag.target == null) return;
            if ((drag.target.position - drag.startPosition).sqrMagnitude < 1e-8f) return;

            if (rig == null) rig = FindFirstObjectByType<TierUiRig>();
            UndoStack undo = rig != null ? rig.UndoStack : null;
            undo?.Record(new TransformObstacleCommand(drag.target.gameObject, "Move " + drag.target.name,
                drag.startPosition, drag.startRotation, drag.startScale));
        }
    }
}
