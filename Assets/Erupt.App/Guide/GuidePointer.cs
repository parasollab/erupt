using UnityEngine;
using UnityEngine.UI;
using Erupt.Ui;

namespace Erupt.App.Guide
{
    /// <summary>
    /// Shows where the guide's current step happens: an arrow that nods at a thing in the scene
    /// (the ball on the robot's hand, a plan's handle), or a frame that pulses round a button
    /// with an arrow beside it. One target at a time.
    /// </summary>
    /// <remarks>
    /// Everything is drawn with plain uGUI rectangles: no mesh, no sprite and no material of its
    /// own, so there is nothing a player build could have stripped. Nothing of it takes a ray:
    /// the arrow in the scene has no raycaster and no collider, and the frame's graphics are not
    /// raycast targets, so the press goes to what is being pointed at.
    ///
    /// A button's frame is a child of the button, so it moves and scales with its menu. A menu
    /// rebuilds itself whenever its verbs change and takes the frame with it; the pointer is
    /// then told the new button (<see cref="PointAt(Button)"/> every frame costs nothing when
    /// the button is the same).
    /// </remarks>
    public class GuidePointer : MonoBehaviour
    {
        [Tooltip("Gap between the arrow's tip and what it points at, in metres.")]
        [SerializeField, Min(0f)] private float gap = 0.025f;
        [Tooltip("How far the arrow moves back and forth, in metres.")]
        [SerializeField, Min(0f)] private float nod = 0.03f;
        [Tooltip("Nods per second.")]
        [SerializeField, Min(0f)] private float rate = 1.4f;
        [Tooltip("How far the arrow in the scene is pulled toward the viewer, in metres, so that what it points at does not hide it.")]
        [SerializeField, Min(0f)] private float towardViewer = 0.06f;

        // The arrow, in canvas units: it points along +X and its tip is the canvas's right edge.
        private static readonly Vector2 ArrowSize = new(110f, 70f);
        private const float Thickness = 16f, Outline = 5f, HeadLength = 46f;
        private static readonly Color OutlineColor = new(0.05f, 0.05f, 0.06f, 0.9f);
        private const float FrameThickness = 5f, FrameMargin = 5f;

        private Canvas worldArrow;
        private Transform worldTarget;
        private float worldRadius;
        private Button button;
        private GameObject frame;
        private CanvasGroup frameGroup;
        private RectTransform frameArrow;

        /// <summary>The thing in the scene the arrow points at; null when it points at a button or at nothing.</summary>
        public Transform WorldTarget => worldTarget;
        /// <summary>The button that is framed; null when the pointer is on a thing in the scene or on nothing.</summary>
        public Button Button => button;
        /// <summary>Whether anything is pointed at right now.</summary>
        public bool IsPointing => worldTarget != null || button != null;
        /// <summary>The frame round the button; null without one.</summary>
        public GameObject Frame => frame;
        /// <summary>Where the arrow in the scene has its tip.</summary>
        public Vector3 ArrowTip => worldArrow != null ? worldArrow.transform.position : transform.position;
        /// <summary>Whether the arrow in the scene is showing.</summary>
        public bool ArrowShowing => worldArrow != null && worldArrow.gameObject.activeSelf;

        private void Awake()
        {
            worldArrow = UiBuilder.CreateWorldReadout("Guide Arrow", transform, ArrowSize);
            // The tip is the point the canvas is placed by.
            worldArrow.GetComponent<RectTransform>().pivot = new Vector2(1f, 0.5f);
            BuildArrow(worldArrow.transform, ArrowSize);
            worldArrow.gameObject.SetActive(false);
        }

        private void OnDisable() => Clear();

        /// <summary>Point at a thing in the scene. <paramref name="radius"/> is how far its surface is from its centre, in metres.</summary>
        public void PointAt(Transform target, float radius)
        {
            if (target == null) { Clear(); return; }
            DropFrame();
            button = null;
            worldTarget = target;
            worldRadius = Mathf.Max(0f, radius);
            if (worldArrow != null) worldArrow.gameObject.SetActive(true);
            PlaceWorldArrow();
        }

        /// <summary>Point at a button: a frame round it and an arrow at its left.</summary>
        public void PointAt(Button target)
        {
            if (target == null) { Clear(); return; }
            worldTarget = null;
            if (worldArrow != null) worldArrow.gameObject.SetActive(false);
            if (ReferenceEquals(button, target) && frame != null) return;
            DropFrame();
            button = target;
            BuildFrame(target);
        }

        /// <summary>Point at nothing.</summary>
        public void Clear()
        {
            worldTarget = null;
            button = null;
            DropFrame();
            if (worldArrow != null) worldArrow.gameObject.SetActive(false);
        }

        private void DropFrame()
        {
            if (frame != null) Destroy(frame);
            frame = null;
            frameGroup = null;
            frameArrow = null;
        }

        private void LateUpdate()
        {
            float swing = 0.5f - 0.5f * Mathf.Cos(Time.unscaledTime * rate * 2f * Mathf.PI);   // 0..1

            // A target that was destroyed (a plan dropped, a menu rebuilt) is no target.
            if (worldTarget == null && worldArrow != null && worldArrow.gameObject.activeSelf) worldArrow.gameObject.SetActive(false);
            if (button == null && frame != null) DropFrame();

            if (worldTarget != null) PlaceWorldArrow(swing);
            if (frame != null)
            {
                frameGroup.alpha = 0.45f + 0.55f * swing;
                frameArrow.anchoredPosition = new Vector2(-(gap + nod * swing) * UiBuilder.PixelsPerUnit, 0f);
            }
        }

        // To the viewer's left of the target, pointing right at it: above it is where the
        // target's own menu stands.
        private void PlaceWorldArrow(float swing = 0f)
        {
            if (worldArrow == null || worldTarget == null) return;
            Camera cam = Camera.main;
            Transform t = worldArrow.transform;
            Vector3 centre = worldTarget.position;
            if (cam == null)
            {
                t.position = centre + Vector3.left * (worldRadius + gap);
                return;
            }
            Transform eye = cam.transform;
            Vector3 toViewer = eye.position - centre;
            float distance = toViewer.magnitude;
            if (distance > 1e-3f) centre += toViewer / distance * Mathf.Min(towardViewer, distance / 3f);
            // +Z away from the viewer, so the canvas's +X is the viewer's right.
            Quaternion facing = Quaternion.LookRotation(eye.forward, Vector3.up);
            Vector3 right = facing * Vector3.right;
            t.SetPositionAndRotation(centre - right * (worldRadius + gap + nod * swing), facing);
        }

        // ---- drawing ----------------------------------------------------------------------------------

        private void BuildFrame(Button target)
        {
            frame = new GameObject("Guide Frame", typeof(RectTransform));
            frame.transform.SetParent(target.transform, false);
            var rect = frame.GetComponent<RectTransform>();
            UiBuilder.Stretch(rect);
            rect.offsetMin = new Vector2(-FrameMargin, -FrameMargin);
            rect.offsetMax = new Vector2(FrameMargin, FrameMargin);
            // Not part of the layout of whatever the button is in, and never in the way of a press.
            frame.AddComponent<LayoutElement>().ignoreLayout = true;
            frameGroup = frame.AddComponent<CanvasGroup>();
            frameGroup.interactable = false;
            frameGroup.blocksRaycasts = false;

            Edge("Top", rect, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -FrameThickness), Vector2.zero);
            Edge("Bottom", rect, new Vector2(0f, 0f), new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, FrameThickness));
            Edge("Left", rect, new Vector2(0f, 0f), new Vector2(0f, 1f), Vector2.zero, new Vector2(FrameThickness, 0f));
            Edge("Right", rect, new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(-FrameThickness, 0f), Vector2.zero);

            // The arrow at the button's left, its tip toward the button.
            var holder = new GameObject("Arrow", typeof(RectTransform));
            holder.transform.SetParent(frame.transform, false);
            frameArrow = holder.GetComponent<RectTransform>();
            frameArrow.anchorMin = frameArrow.anchorMax = new Vector2(0f, 0.5f);
            frameArrow.pivot = new Vector2(1f, 0.5f);
            var arrowSize = new Vector2(ArrowSize.x * 0.62f, ArrowSize.y * 0.62f);
            frameArrow.sizeDelta = arrowSize;
            frameArrow.anchoredPosition = new Vector2(-gap * UiBuilder.PixelsPerUnit, 0f);
            BuildArrow(holder.transform, arrowSize);
        }

        private static void Edge(string name, RectTransform parent, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
        {
            RectTransform edge = UiBuilder.CreatePanel(name, parent, GuideCard.Accent);
            edge.anchorMin = anchorMin;
            edge.anchorMax = anchorMax;
            edge.offsetMin = offsetMin;
            edge.offsetMax = offsetMax;
            edge.GetComponent<Image>().raycastTarget = false;
        }

        // An arrow that points along +X with its tip at the right edge of a box of the given
        // size: a shaft and two strokes for the head, each over a darker, wider copy of itself
        // so that it stands out against a bright scene and a dark menu alike.
        private static void BuildArrow(Transform parent, Vector2 size)
        {
            float scale = size.y / ArrowSize.y;
            float thickness = Thickness * scale, outline = Outline * scale, head = HeadLength * scale;
            for (int pass = 0; pass < 2; pass++)
            {
                float grow = pass == 0 ? outline : 0f;
                Color color = pass == 0 ? OutlineColor : GuideCard.Accent;
                string suffix = pass == 0 ? " outline" : "";

                // The shaft ends a little short of the tip, where the head's strokes meet.
                Bar("Shaft" + suffix, parent, color, new Vector2(1f, 0.5f), new Vector2(-thickness * 0.4f, 0f),
                    new Vector2(size.x - thickness * 0.4f + grow, thickness + grow), 0f);
                Bar("Head up" + suffix, parent, color, new Vector2(1f, 0.5f), Vector2.zero, new Vector2(head + grow, thickness + grow), -38f);
                Bar("Head down" + suffix, parent, color, new Vector2(1f, 0.5f), Vector2.zero, new Vector2(head + grow, thickness + grow), 38f);
            }
        }

        // A bar whose right end is at the anchor and which reaches back from it, turned about that end.
        private static void Bar(string name, Transform parent, Color color, Vector2 anchor, Vector2 position, Vector2 size, float degrees)
        {
            RectTransform bar = UiBuilder.CreatePanel(name, parent, color);
            bar.anchorMin = bar.anchorMax = anchor;
            bar.pivot = new Vector2(1f, 0.5f);
            bar.anchoredPosition = position;
            bar.sizeDelta = size;
            bar.localRotation = Quaternion.Euler(0f, 0f, degrees);
            bar.GetComponent<Image>().raycastTarget = false;
        }
    }
}
