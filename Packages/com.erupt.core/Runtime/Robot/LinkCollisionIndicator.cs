using System.Collections.Generic;
using UnityEngine;

namespace Erupt.Robot
{
    /// <summary>
    /// Shows which parts of a robot are in collision, on the robot itself: each link the
    /// planner reports in collision is tinted, as RViz does for a state MoveIt finds in
    /// collision. Core does not check collisions. Whatever knows (the MoveIt plugin asks the
    /// robot's own MoveIt, so the answer is the planner's, with its padding, its allowed
    /// collisions and the robot against itself) says which links collide with
    /// <see cref="Show"/>, as often as it learns it, and <see cref="Clear"/> when it no longer
    /// knows. Guidelines Part 5: a planning failure is explained in the scene, on the colliding
    /// geometry.
    /// </summary>
    /// <remarks>
    /// One per robot, on the robot's root; <see cref="For"/> finds or adds it. A link that is
    /// no longer reported keeps its tint for <see cref="ReleaseSeconds"/>, so a link that
    /// touches and clears from one answer to the next does not flicker. The tint is the top
    /// layer of <see cref="RendererTint"/> (a property block, no material is created): over a
    /// selection highlight and over the joint-limit tint, which come back when it goes.
    /// </remarks>
    public class LinkCollisionIndicator : MonoBehaviour
    {
        [Tooltip("Red, as RViz shows a link in collision; magenta is a joint at its limit (JointLimitIndicator).")]
        [SerializeField] private Color collisionColor = new Color(1f, 0.12f, 0.1f, 1f);
        [Tooltip("Seconds a link stays tinted after it was last reported in collision.")]
        [SerializeField, Min(0f)] private float releaseSeconds = 0.25f;

        private sealed class Tint
        {
            public Renderer[] renderers;
            public bool reported;     // in the report that is current
            public float until;       // when a link that is no longer reported loses its tint
        }

        // Keyed by the part that is drawn: a link with nothing to draw is shown on another.
        private readonly Dictionary<Transform, Tint> tints = new Dictionary<Transform, Tint>();
        private readonly Dictionary<Transform, Transform> shownOn = new Dictionary<Transform, Transform>();
        private readonly List<Transform> expired = new List<Transform>();

        public Color CollisionColor => collisionColor;

        public float ReleaseSeconds
        {
            get => releaseSeconds;
            set => releaseSeconds = Mathf.Max(0f, value);
        }

        /// <summary>
        /// Whether a link (or an object the robot carries) is tinted right now. A link with
        /// nothing to draw counts as tinted when the link it is shown on is.
        /// </summary>
        public bool IsIndicating(Transform part) => part != null && tints.ContainsKey(ShownOn(part));

        /// <summary>How many parts are tinted right now.</summary>
        public int ActiveCount => tints.Count;

        /// <summary>The indicator of a robot: the one on its root object, added when it has none.</summary>
        public static LinkCollisionIndicator For(GameObject robotRoot)
        {
            if (robotRoot == null) return null;
            return robotRoot.TryGetComponent(out LinkCollisionIndicator indicator)
                ? indicator
                : robotRoot.AddComponent<LinkCollisionIndicator>();
        }

        /// <summary>
        /// The parts in collision now: the robot's links, and whatever else collides as part of
        /// the robot (an object it carries). This replaces the last report: a part that is not
        /// in it loses its tint after <see cref="ReleaseSeconds"/>. An empty or null list means
        /// the robot is clear. A link with nothing to draw (a flange, a tool frame) is shown on
        /// the nearest link towards the base that has something.
        /// </summary>
        public void Show(IEnumerable<Transform> parts)
        {
            if (!isActiveAndEnabled) return;

            foreach (Tint tint in tints.Values) tint.reported = false;
            if (parts != null)
            {
                foreach (Transform reported in parts)
                {
                    if (reported == null) continue;
                    Transform part = ShownOn(reported);
                    if (!tints.TryGetValue(part, out Tint tint))
                    {
                        tint = Apply(part);
                        tints[part] = tint;
                    }
                    tint.reported = true;
                    tint.until = float.PositiveInfinity;
                }
            }

            float until = Time.unscaledTime + releaseSeconds;
            foreach (Tint tint in tints.Values)
                if (!tint.reported && float.IsPositiveInfinity(tint.until)) tint.until = until;
            if (releaseSeconds <= 0f) Expire();
        }

        /// <summary>Nothing is known about collisions any more (the planner is away): every tint goes, at once.</summary>
        public void Clear()
        {
            foreach (Tint tint in tints.Values) Restore(tint);
            tints.Clear();
        }

        private void Update()
        {
            if (tints.Count > 0) Expire();
        }

        private void OnDisable() => Clear();

        private void Expire()
        {
            float now = Time.unscaledTime;
            expired.Clear();
            foreach (KeyValuePair<Transform, Tint> pair in tints)
                if (pair.Key == null || (!pair.Value.reported && now >= pair.Value.until)) expired.Add(pair.Key);
            foreach (Transform part in expired)
            {
                Restore(tints[part]);
                tints.Remove(part);
            }
        }

        // The part a reported one is drawn on: itself, or for a link without a renderer of its
        // own the nearest link above it that has one.
        private Transform ShownOn(Transform part)
        {
            if (shownOn.TryGetValue(part, out Transform shown) && shown != null) return shown;
            shown = part;
            while (shown != transform && JointLimitIndicator.OwnRenderers(shown).Length == 0)
            {
                Transform parent = shown.parent;
                ArticulationBody above = parent != null ? parent.GetComponentInParent<ArticulationBody>() : null;
                if (above == null || !above.transform.IsChildOf(transform)) { shown = part; break; }
                shown = above.transform;
            }
            if (shownOn.Count > 256) shownOn.Clear();
            shownOn[part] = shown;
            return shown;
        }

        private Tint Apply(Transform part)
        {
            Renderer[] renderers = JointLimitIndicator.OwnRenderers(part);
            foreach (Renderer renderer in renderers)
                RendererTint.Set(renderer, RendererTint.Layer.Collision, collisionColor);
            return new Tint { renderers = renderers, until = float.PositiveInfinity };
        }

        private static void Restore(Tint tint)
        {
            foreach (Renderer renderer in tint.renderers)
                RendererTint.Clear(renderer, RendererTint.Layer.Collision);
        }
    }
}
