using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Erupt.Interaction;
using Erupt.Obstacles;
using Erupt.Ui;
using Erupt.UiBindings;

namespace Erupt.Environment
{
    /// <summary>
    /// Shows the arrows and rings (<see cref="ObstacleGizmo"/>) round the selected obstacle and
    /// turns a drag of one of them into a move along that axis or a turn about it. It is the
    /// router's drag intent, so every input source works it the way it drags anything else:
    /// the grip of a controller, a held pinch, the right mouse button.
    /// </summary>
    /// <remarks>
    /// The rule for which obstacle is the one for grabbing: the selection, while its grab
    /// interactable is enabled (it is not while a robot carries it). The widget follows the
    /// object however it is moved. A drag of a handle is one step on the undo stack.
    ///
    /// The obstacle itself comes first. The rings go all the way round, so from anywhere some
    /// of each crosses in front of the obstacle; were those parts handles, a grab of the
    /// obstacle would turn it as often as not. A handle is therefore caught only where it is
    /// seen clear of the obstacle. Where the pointer's ray goes on to meet the obstacle, the
    /// drag is the obstacle's own, as it always was: XRI grabs it through the handle (a
    /// trigger), and for a source without an interactor the drag is handed to
    /// <see cref="ObstacleDragBinding.BeginDragOn"/>.
    ///
    /// A controller's grip also grabs through XRI, and XRI's ray passes through the handles
    /// (they are triggers) to the obstacle behind them. While a handle is dragged the
    /// obstacle's grab is therefore suspended (<see cref="SelectableGrabController.SetSuspended"/>),
    /// so one squeeze does one thing.
    ///
    /// While the obstacle's resize panel is open the arrows and rings are put away: the panel
    /// stands beside the obstacle, where they would cut through it. The menu keeps its height
    /// meanwhile, so the button that was pressed does not move under the pointer.
    ///
    /// <see cref="ObstacleDragBinding"/> adds this component to its own object, so every scene
    /// with the ERUPT root has it and nothing is wired per scene.
    /// </remarks>
    public class ObstacleGizmoBinding : MonoBehaviour
    {
        [SerializeField] private InteractionRouter router;
        [SerializeField] private SelectionService selection;
        [Tooltip("Moves are recorded on this rig's undo stack, and its tier 2 menu is lifted clear of the widget. Found in the scene if empty.")]
        [SerializeField] private TierUiRig rig;

        private sealed class Drag
        {
            public string source;
            public GizmoHandle handle;
            public Transform target;
            public SelectableGrabController grabGate;
            // An obstacle with a grab interactable and no gate on it: switched off for the drag.
            public XRGrabInteractable bareGrab;
            public Vector3 axis, center;
            public Vector3 startPosition, startScale;
            public Quaternion startRotation;
            // A move: where on the axis the pointer started.
            public float startAlong;
            // A turn: by the angle round the axis when the pointer looks at the ring's plane
            // (the ray it started with), else by the distance along the ring's tangent.
            public bool byAngle;
            public Ray startRay;
            public Vector3 tangentPoint, tangent;
            public float radius;
            public bool changed;
        }

        private ObstacleGizmo gizmo;
        private Drag drag;
        private GameObject shown;
        private Renderer shownRenderer;
        private Collider[] shownColliders = System.Array.Empty<Collider>();
        private ObstacleDragBinding freeDrag;
        private ObstacleResizeWidget resizeWidget;
        private float lookForResizeWidgetAt;

        /// <summary>The binding that moves the obstacle freely; a drag on the obstacle seen through a handle is handed to it.</summary>
        public void SetFreeDrag(ObstacleDragBinding binding) => freeDrag = binding;
        private InteractionRouter subscribed;
        private bool registeredWithRig;

        /// <summary>The widget; null until the component has started.</summary>
        public ObstacleGizmo Gizmo => gizmo;

        /// <summary>The obstacle the arrows and rings are on; null while they are not shown.</summary>
        public GameObject Target => shown;

        /// <summary>Whether a handle is being dragged.</summary>
        public bool IsDragging => drag != null;

        /// <summary>The handle being dragged; null while none is.</summary>
        public GizmoHandle? DraggedHandle => drag?.handle;

        /// <summary>Use this router (found in the scene when none is given).</summary>
        public void SetRouter(InteractionRouter target)
        {
            router = target;
            if (isActiveAndEnabled) Subscribe();
        }

        private void OnEnable() => Subscribe();

        private void Start()
        {
            // The router and the rig may wake after this component.
            Subscribe();
            EnsureGizmo();
        }

        private void OnDisable()
        {
            EndDrag(record: true);
            Hide();
            if (subscribed != null)
            {
                subscribed.BeginDrag -= OnBeginDrag;
                subscribed.Drag -= OnDrag;
                subscribed.EndDrag -= OnEndDrag;
                subscribed = null;
            }
        }

        private void OnDestroy()
        {
            if (gizmo == null) return;
            if (registeredWithRig && rig != null) rig.UnregisterWidget(gizmo);
            gizmo.Destroy();
            gizmo = null;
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

        private void EnsureGizmo()
        {
            if (gizmo != null) return;
            gizmo = new ObstacleGizmo(transform);
            if (rig == null) rig = FindFirstObjectByType<TierUiRig>();
            // New UI is registered with the tier UI, which switches it off with the rest.
            if (rig != null)
            {
                rig.RegisterWidget(gizmo);
                registeredWithRig = true;
            }
        }

        // ---- showing and following -----------------------------------------------------------

        private void LateUpdate()
        {
            if (gizmo == null) return;
            if (selection == null) selection = FindFirstObjectByType<SelectionService>();

            GameObject target = Eligible();
            if (drag != null && (drag.target == null || target != drag.target.gameObject)) EndDrag(record: true);
            if (target == null)
            {
                Hide();
                return;
            }

            if (target != shown)
            {
                shown = target;
                shownRenderer = target.GetComponent<Renderer>();
                if (shownRenderer == null) shownRenderer = target.GetComponentInChildren<Renderer>();
                shownColliders = target.GetComponentsInChildren<Collider>();
            }

            ObstacleGizmo.Measure(target, out Vector3 center, out float radius);
            if (drag == null && IsBeingResized(target))
            {
                // The resize panel stands where the handles would be: they wait until it is closed.
                gizmo.Hide();
                LiftMenu(center, ObstacleGizmo.ReachFor(radius));
                return;
            }
            // The rings keep their size while one is held: the object's box, measured in the
            // world's axes for an object its children draw, changes as it turns.
            gizmo.Show(center, target.transform.rotation, drag != null ? gizmo.Radius : radius);
            LiftMenu(center, gizmo.Reach);

            gizmo.Highlight(drag != null ? drag.handle : PointedAt());
        }

        private bool IsBeingResized(GameObject target)
        {
            // The widget is made by the verb bindings when they start; look again now and then until it is there.
            if (resizeWidget == null && Time.unscaledTime >= lookForResizeWidgetAt)
            {
                resizeWidget = FindFirstObjectByType<ObstacleResizeWidget>();
                lookForResizeWidgetAt = Time.unscaledTime + 1f;
            }
            return resizeWidget != null && resizeWidget.IsOpen && resizeWidget.Target == target;
        }

        // The selected obstacle, while it can be grabbed (or is being moved by a handle here).
        private GameObject Eligible()
        {
            ISelectable current = selection != null ? selection.Current : null;
            if (current == null || SelectionService.IsDestroyed(current) || current.Kind != SelectionKind.Obstacle) return null;
            GameObject go = current.GameObject;
            if (go == null || !go.activeInHierarchy) return null;
            if (drag != null && drag.target != null && drag.target.gameObject == go) return go;
            // What gates the grab says whether a robot has it. The grab itself is also off for
            // a moment while a handle or a menu is dragged, which is no reason to hide the handles.
            if (go.TryGetComponent(out SelectableGrabController gate)) return gate.IsLocked ? null : go;
            var grab = go.GetComponent<XRGrabInteractable>();
            return grab != null && grab.enabled ? go : null;
        }

        private void Hide()
        {
            if (gizmo != null) gizmo.Hide();
            if (shown == null) return;
            shown = null;
            shownRenderer = null;
            shownColliders = System.Array.Empty<Collider>();
            if (rig != null && rig.TierTwo != null) rig.TierTwo.ExtraHeight = 0f;
        }

        // The menu on the selection stands just above the object; the arrows reach higher than
        // that, so the menu is lifted to stand above them.
        private void LiftMenu(Vector3 center, float reach)
        {
            if (rig == null || rig.TierTwo == null) return;
            float top = shownRenderer != null ? shownRenderer.bounds.max.y : shown.transform.position.y;
            rig.TierTwo.ExtraHeight = Mathf.Max(0f, center.y + reach - top);
        }

        // The handle a pointer is on, for the highlight.
        private GizmoHandle? PointedAt()
        {
            if (router == null) return null;
            var sources = router.Sources;
            for (int i = 0; i < sources.Count; i++)
            {
                InteractionSourceBehaviour source = sources[i];
                if (source == null || !source.IsActive || !source.Has(Capability.Ray)) continue;
                Pose pose = source.Current.Pose;
                var ray = new Ray(pose.position, pose.rotation * Vector3.forward);
                if (router.RaycastIncludingUi(ray, out RaycastHit hit) && gizmo.TryGetHandle(hit.collider, out GizmoHandle handle)
                    && !MeetsTheObstacle(ray, out _))
                    return handle;
            }
            return null;
        }

        // Whether a ray goes on to meet the obstacle the handles are round: then the obstacle
        // is what is pointed at, and the handle in front of it is seen through.
        private bool MeetsTheObstacle(Ray ray, out RaycastHit nearest)
        {
            nearest = default;
            bool met = false;
            float reach = router != null ? router.RayLength : 6f;
            for (int i = 0; i < shownColliders.Length; i++)
            {
                Collider collider = shownColliders[i];
                if (collider == null || !collider.enabled || collider.isTrigger) continue;
                if (!collider.Raycast(ray, out RaycastHit hit, reach)) continue;
                if (met && hit.distance >= nearest.distance) continue;
                nearest = hit;
                met = true;
            }
            return met;
        }

        // ---- dragging a handle ---------------------------------------------------------------

        private static string SourceOf(InteractionIntent intent) => intent.Sample.SourceId ?? "default";

        private void OnBeginDrag(InteractionIntent intent)
        {
            if (drag != null || gizmo == null || !gizmo.Visible || shown == null || router == null) return;
            // The first thing the ray meets has to be a handle: one behind the object, a
            // menu or a robot is not the one being pointed at.
            if (!router.RaycastIncludingUi(intent.Ray, out RaycastHit hit) || !gizmo.TryGetHandle(hit.collider, out GizmoHandle handle)) return;

            // Seen against the obstacle itself, the handle is seen through: the drag is the
            // obstacle's own. The handle stopped the router's ray, so the free drag is told.
            if (MeetsTheObstacle(intent.Ray, out RaycastHit onObstacle))
            {
                if (freeDrag == null) TryGetComponent(out freeDrag);
                if (freeDrag != null) freeDrag.BeginDragOn(intent, onObstacle.collider.gameObject, onObstacle.distance);
                return;
            }

            Transform target = shown.transform;
            Vector3 axis = gizmo.AxisInWorld(handle.Axis);
            Vector3 center = gizmo.Center;
            var started = new Drag
            {
                source = SourceOf(intent),
                handle = handle,
                target = target,
                grabGate = shown.GetComponent<SelectableGrabController>(),
                axis = axis,
                center = center,
                startPosition = target.position,
                startRotation = target.rotation,
                startScale = target.localScale,
                startRay = intent.Ray,
                radius = gizmo.Radius
            };

            if (handle.Kind == GizmoHandleKind.Move)
            {
                if (!ObstacleGizmo.TryAlong(center, axis, intent.Ray, out started.startAlong))
                    started.startAlong = Vector3.Dot(hit.point - center, axis);
            }
            else
            {
                started.byAngle = ObstacleGizmo.FacesPlane(axis, intent.Ray);
                // Seen edge-on, a ring is turned by pulling along it where it was caught.
                Vector3 outward = Vector3.ProjectOnPlane(hit.point - center, axis);
                if (outward.sqrMagnitude < 1e-8f) outward = Vector3.ProjectOnPlane(Vector3.up + Vector3.right, axis);
                outward.Normalize();
                started.tangentPoint = center + outward * started.radius;
                started.tangent = Vector3.Cross(axis, outward);
                if (!started.byAngle && !ObstacleGizmo.TryAlong(started.tangentPoint, started.tangent, intent.Ray, out started.startAlong))
                    started.startAlong = 0f;
            }

            drag = started;
            // The same squeeze must not also pick the object up.
            if (drag.grabGate != null) drag.grabGate.SetSuspended(true);
            else
            {
                var grab = shown.GetComponent<XRGrabInteractable>();
                if (grab != null && grab.enabled)
                {
                    drag.bareGrab = grab;
                    grab.enabled = false;
                }
            }
            gizmo.Highlight(handle);
        }

        private void OnDrag(InteractionIntent intent)
        {
            if (drag == null || SourceOf(intent) != drag.source) return;
            if (drag.target == null) { EndDrag(record: false); return; }
            // A robot picked it up meanwhile: not ours any more.
            if (drag.grabGate != null && drag.grabGate.IsLocked) { EndDrag(record: true); return; }

            if (drag.handle.Kind == GizmoHandleKind.Move)
            {
                if (!ObstacleGizmo.TryAlong(drag.center, drag.axis, intent.Ray, out float along)) return;
                drag.target.position = drag.startPosition + drag.axis * (along - drag.startAlong);
            }
            else
            {
                float degrees;
                if (drag.byAngle)
                {
                    if (!ObstacleGizmo.TryAngle(drag.center, drag.axis, drag.startRay, intent.Ray, out degrees)) return;
                }
                else
                {
                    if (!ObstacleGizmo.TryAlong(drag.tangentPoint, drag.tangent, intent.Ray, out float along)) return;
                    degrees = (along - drag.startAlong) / drag.radius * Mathf.Rad2Deg;
                }
                // About the middle of the object, which is not always where its origin is.
                Quaternion turn = Quaternion.AngleAxis(degrees, drag.axis);
                drag.target.SetPositionAndRotation(drag.center + turn * (drag.startPosition - drag.center), turn * drag.startRotation);
            }
            drag.changed = true;
        }

        private void OnEndDrag(InteractionIntent intent)
        {
            if (drag == null || SourceOf(intent) != drag.source) return;
            EndDrag(record: true);
        }

        private void EndDrag(bool record)
        {
            if (drag == null) return;
            Drag ended = drag;
            drag = null;
            if (ended.grabGate != null) ended.grabGate.SetSuspended(false);
            if (ended.bareGrab != null) ended.bareGrab.enabled = true;
            if (!record || ended.target == null || !ended.changed) return;

            bool moved = (ended.target.position - ended.startPosition).sqrMagnitude > 1e-8f;
            bool turned = Quaternion.Angle(ended.target.rotation, ended.startRotation) > 0.01f;
            if (!moved && !turned) return;

            // The grab pipeline keeps the rotation it last saw; tell it the object was turned.
            var lockPose = ended.target.GetComponent<XRGrabTransformerLockPose>();
            if (lockPose != null) lockPose.SyncInitialRotation();

            if (rig == null) rig = FindFirstObjectByType<TierUiRig>();
            UndoStack undo = rig != null ? rig.UndoStack : null;
            string what = ended.handle.Kind == GizmoHandleKind.Move ? "Move " : "Turn ";
            undo?.Record(new TransformObstacleCommand(ended.target.gameObject, what + ended.target.name,
                ended.startPosition, ended.startRotation, ended.startScale));
        }
    }
}
