using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Erupt.Interaction;

namespace Erupt.Ui
{
    /// <summary>
    /// Lets the user carry a world-space panel somewhere else by its title bar, when it has
    /// come up where something hides it or where it hides something. The title bar is dragged
    /// the way everything else is dragged (the router's drag intent: the grip of a controller,
    /// a held pinch, the right mouse button), so pressing the panel's buttons stays what it
    /// was. It sits on the canvas <see cref="UiBuilder.CreateWorldCanvas"/> made
    /// (<see cref="UiBuilder.MakeMovable"/>).
    /// </summary>
    /// <remarks>
    /// Two kinds of panel:
    /// <list type="bullet">
    /// <item>One that its owner places every frame, beside the thing it belongs to (the menu on
    /// a selection, the resize panel). The owner asks <see cref="Place"/> where the panel goes
    /// for the place it would give it; the answer is that place moved by how far the user has
    /// carried the panel (<see cref="Offset"/>), so the panel still follows its object.</item>
    /// <item>One that is put somewhere once and stays (the tier 3 panel). The mover moves its
    /// transform (<see cref="Carry"/>) and turns it with the user's line of sight, so it
    /// keeps facing them as it is carried round.</item>
    /// </list>
    /// Only the title bar takes hold (<see cref="SetHandle"/>), and not where a control stands
    /// in it. A tracked hand presses a button and begins a drag with the same pinch; were the
    /// whole panel a handle, moving a slider would move the panel.
    ///
    /// A controller's grip also grabs through XRI, whose ray passes through a panel to
    /// whatever is behind it. <see cref="AnyDragging"/> says that a panel is being carried, so
    /// that what could be grabbed holds still meanwhile.
    /// </remarks>
    [DisallowMultipleComponent]
    public sealed class PanelMover : MonoBehaviour
    {
        private static readonly Color MarkColor = new(1f, 1f, 1f, 0.38f);
        private static readonly Color MarkLitColor = new(1f, 1f, 1f, 0.95f);

        private static int dragging;

        /// <summary>Whether a panel is being carried right now, by any input source.</summary>
        public static bool AnyDragging => dragging > 0;

        /// <summary>Raised when <see cref="AnyDragging"/> changes.</summary>
        public static event Action AnyDraggingChanged;

        private InteractionRouter router;
        private InteractionRouter subscribed;
        private float lookForRouterAt;
        private Collider surface;
        private RectTransform handle;
        private readonly List<Graphic> marks = new();
        private Transform carried;

        private string dragSource;
        private float dragDepth;
        private Vector3 grabOffset, wanted;
        private Vector3 startDirection;
        private Quaternion startRotation;
        private Vector3 lastDefault, lastPlaced;
        private bool placedOnce;
        private bool lit;

        /// <summary>How far the user has carried the panel from where its owner puts it, in the world's axes.</summary>
        public Vector3 Offset { get; private set; }

        /// <summary>Whether the panel is being carried.</summary>
        public bool IsDragging => dragSource != null;

        /// <summary>
        /// Whether a panel that is carried (<see cref="Carry"/>) turns with the user's line of
        /// sight, so that it keeps facing them as it goes round them. On by default: in a
        /// headset a panel carried to one side would otherwise be seen at a slant. A flat view
        /// switches it off: there a panel reads best square to the screen wherever it is on it,
        /// and one turned towards the eye is drawn skewed. Set by the backend that drives the view.
        /// </summary>
        public bool TurnsWithViewer { get; set; } = true;

        /// <summary>The title bar the panel is carried by; null when it has none (it cannot be carried then).</summary>
        public RectTransform Handle => handle;

        /// <summary>Whether the marks on the title bar are drawn bright: a pointer is on it, or it is being carried.</summary>
        public bool IsLit => lit;

        /// <summary>Raised when a carry ends and the panel has been moved.</summary>
        public event Action Moved;

        /// <summary>Use this router (found in the scene when none is given).</summary>
        public void SetRouter(InteractionRouter target)
        {
            router = target;
            if (isActiveAndEnabled) Subscribe();
        }

        /// <summary>
        /// The part of the panel it is carried by, and the marks on it that show so
        /// (<see cref="UiBuilder.CreateGrip"/>); they are drawn brighter while a pointer is on
        /// the title bar. Call it again when the panel has been built anew.
        /// </summary>
        public void SetHandle(RectTransform titleBar, IEnumerable<Graphic> gripMarks = null)
        {
            handle = titleBar;
            marks.Clear();
            if (gripMarks != null) marks.AddRange(gripMarks);
            Tint();
        }

        /// <summary>
        /// For a panel that is put somewhere once and stays: the transform a carry moves. Null
        /// (the default) is a panel its owner places every frame through <see cref="Place"/>.
        /// </summary>
        public void Carry(Transform panel) => carried = panel;

        /// <summary>Put the panel back where its owner puts it (a panel that is placed through <see cref="Place"/>).</summary>
        public void ResetOffset()
        {
            EndDrag(moved: false);
            Offset = Vector3.zero;
            placedOnce = false;
        }

        /// <summary>
        /// Where the panel goes, for the place its owner would give it: that place, moved by
        /// how far the user has carried the panel. The owner calls this every frame it places
        /// the panel.
        /// </summary>
        public Vector3 Place(Vector3 defaultPosition)
        {
            lastDefault = defaultPosition;
            if (IsDragging) Offset = wanted - defaultPosition;
            lastPlaced = defaultPosition + Offset;
            placedOnce = true;
            return lastPlaced;
        }

        private void Awake() => surface = GetComponent<Collider>();

        private void OnEnable() => Subscribe();

        private void OnDisable()
        {
            EndDrag(moved: false);
            SetLit(false);
            Unsubscribe();
        }

        private void Subscribe()
        {
            if (router == null && Time.unscaledTime >= lookForRouterAt)
            {
                router = FindFirstObjectByType<InteractionRouter>();
                lookForRouterAt = Time.unscaledTime + 1f;
            }
            if (router == null || ReferenceEquals(subscribed, router)) return;
            Unsubscribe();
            subscribed = router;
            router.BeginDrag += OnBeginDrag;
            router.Drag += OnDrag;
            router.EndDrag += OnEndDrag;
        }

        private void Unsubscribe()
        {
            if (subscribed == null) return;
            subscribed.BeginDrag -= OnBeginDrag;
            subscribed.Drag -= OnDrag;
            subscribed.EndDrag -= OnEndDrag;
            subscribed = null;
        }

        private void LateUpdate()
        {
            // The router may wake after the panel.
            if (subscribed == null) Subscribe();
            SetLit(IsDragging || PointedAt());
        }

        private void SetLit(bool value)
        {
            if (lit == value) return;
            lit = value;
            Tint();
        }

        private void Tint()
        {
            for (int i = 0; i < marks.Count; i++)
                if (marks[i] != null) marks[i].color = lit ? MarkLitColor : MarkColor;
        }

        // Whether a pointer is on the title bar, for the marks.
        private bool PointedAt()
        {
            if (router == null || handle == null) return false;
            var sources = router.Sources;
            for (int i = 0; i < sources.Count; i++)
            {
                InteractionSourceBehaviour source = sources[i];
                if (source == null || !source.IsActive || !source.Has(Capability.Ray)) continue;
                Pose pose = source.Current.Pose;
                if (OnHandle(new Ray(pose.position, pose.rotation * Vector3.forward), out _)) return true;
            }
            return false;
        }

        // Whether the first thing a ray meets is this panel, on its title bar, and not on a control there.
        private bool OnHandle(Ray ray, out RaycastHit hit)
        {
            hit = default;
            if (router == null || handle == null || surface == null) return false;
            if (!router.RaycastIncludingUi(ray, out hit) || hit.collider != surface) return false;
            if (!Contains(handle, hit.point)) return false;

            foreach (Selectable control in handle.GetComponentsInChildren<Selectable>(false))
                if (control.interactable && control.transform is RectTransform rect && Contains(rect, hit.point)) return false;
            return true;
        }

        private static bool Contains(RectTransform rect, Vector3 worldPoint)
        {
            Vector3 local = rect.InverseTransformPoint(worldPoint);
            return rect.rect.Contains(new Vector2(local.x, local.y));
        }

        private static string SourceOf(InteractionIntent intent) => intent.Sample.SourceId ?? "default";

        private void OnBeginDrag(InteractionIntent intent)
        {
            if (IsDragging || !OnHandle(intent.Ray, out RaycastHit hit)) return;

            // The panel moves with the point of the ray at the depth of the place it is put,
            // which for a panel that a desktop view brings forward is not where it is drawn.
            Vector3 from = carried != null ? carried.position : placedOnce ? lastPlaced : transform.position;
            dragDepth = Vector3.Dot(from - intent.Ray.origin, intent.Ray.direction);
            if (dragDepth <= 0.01f) dragDepth = hit.distance;
            grabOffset = from - intent.Ray.GetPoint(dragDepth);
            wanted = from;
            if (carried != null)
            {
                startRotation = carried.rotation;
                startDirection = Level(intent.Ray.direction);
            }

            dragSource = SourceOf(intent);
            dragging++;
            AnyDraggingChanged?.Invoke();
            SetLit(true);
        }

        private void OnDrag(InteractionIntent intent)
        {
            if (!IsDragging || SourceOf(intent) != dragSource) return;
            if (carried == null)
            {
                // The owner places the panel (Place) and turns it to the viewer itself.
                wanted = intent.Ray.GetPoint(dragDepth) + grabOffset;
                return;
            }

            // Carried round the user it goes as if fixed to the pointer, which turns where it
            // stands: the panel turns by as much as the pointer has turned to the side, so it
            // keeps facing the user and keeps its tilt.
            Vector3 direction = Level(intent.Ray.direction);
            Quaternion turn = TurnsWithViewer && startDirection.sqrMagnitude > 0f && direction.sqrMagnitude > 0f
                ? Quaternion.FromToRotation(startDirection, direction)
                : Quaternion.identity;
            wanted = intent.Ray.GetPoint(dragDepth) + turn * grabOffset;
            carried.SetPositionAndRotation(wanted, turn * startRotation);
        }

        private void OnEndDrag(InteractionIntent intent)
        {
            if (!IsDragging || SourceOf(intent) != dragSource) return;
            EndDrag(moved: true);
        }

        private void EndDrag(bool moved)
        {
            if (!IsDragging) return;
            dragSource = null;
            dragging = Mathf.Max(0, dragging - 1);
            AnyDraggingChanged?.Invoke();
            if (moved) Moved?.Invoke();
        }

        private static Vector3 Level(Vector3 direction)
        {
            Vector3 level = Vector3.ProjectOnPlane(direction, Vector3.up);
            return level.sqrMagnitude < 1e-8f ? Vector3.zero : level.normalized;
        }
    }
}
