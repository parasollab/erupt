using UnityEngine;
using Erupt.Ui;

namespace Erupt.Plugins.Correction
{
    /// <summary>
    /// The tool's path of a loaded rollout, drawn in the scene: the recorded path in red, the
    /// path after the corrections in green on top of it, and a marker where the replay stands.
    /// An in-world widget (Guidelines Part 2): it shows spatial data where the data is.
    /// </summary>
    public sealed class RolloutPathWidget : IWorldWidget
    {
        private static readonly Color PlannedColor = new(0.86f, 0.22f, 0.20f, 1f);
        private static readonly Color CorrectedColor = new(0.20f, 0.74f, 0.33f, 1f);
        private static readonly Color CursorColor = new(0.96f, 0.96f, 0.96f, 1f);
        private const float LineWidth = 0.004f;
        private const float CursorSize = 0.014f;
        // Where a corrected point is this close to the recorded one, nothing was corrected there.
        private const float SamePoint = 0.0005f;

        private readonly GameObject root;
        private readonly LineRenderer planned, corrected;
        private readonly Transform cursor;
        private Vector3[] points = System.Array.Empty<Vector3>();

        public string Id { get; }
        public GameObject GameObject => root;
        /// <summary>The corrected path is on show (there is a push).</summary>
        public bool ShowsCorrection => corrected.enabled;
        public int PointCount => planned.positionCount;

        /// <param name="planningFrame">The frame the path is given in; the widget stays with it when the robot is moved.</param>
        public RolloutPathWidget(string id, Transform planningFrame)
        {
            Id = id;
            root = new GameObject($"Rollout path ({id})");
            root.transform.SetParent(planningFrame, false);

            Shader shader = Shader.Find("Sprites/Default");
            planned = Line("Recorded path", PlannedColor, shader, 0);
            corrected = Line("Corrected path", CorrectedColor, shader, 1);

            GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = "Replay position";
            var collider = marker.GetComponent<Collider>();
            if (collider != null) Object.Destroy(collider);
            cursor = marker.transform;
            cursor.SetParent(root.transform, false);
            cursor.localScale = Vector3.one * CursorSize;
            var renderer = marker.GetComponent<Renderer>();
            if (shader != null) renderer.sharedMaterial = new Material(shader) { color = CursorColor };

            Show(null);
        }

        private LineRenderer Line(string name, Color color, Shader shader, int order)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root.transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = false;
            line.widthMultiplier = LineWidth;
            line.numCornerVertices = 2;
            line.numCapVertices = 2;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            if (shader != null) line.material = new Material(shader);
            line.startColor = color;
            line.endColor = color;
            // Where the two paths coincide, the corrected one is the one seen.
            line.sortingOrder = order;
            line.positionCount = 0;
            return line;
        }

        /// <summary>Draw a rollout's paths; null hides the widget.</summary>
        public void Show(RolloutTracks tracks)
        {
            root.SetActive(tracks != null);
            if (tracks == null) return;

            if (points.Length != tracks.Steps) points = new Vector3[tracks.Steps];
            for (int step = 0; step < tracks.Steps; step++) points[step] = tracks.PlannedTool[step].position;
            planned.positionCount = points.Length;
            planned.SetPositions(points);

            bool differs = false;
            for (int step = 0; step < tracks.Steps; step++)
            {
                Vector3 point = tracks.CorrectedTool[step].position;
                differs |= (point - points[step]).sqrMagnitude > SamePoint * SamePoint;
                points[step] = point;
            }
            corrected.enabled = differs;
            corrected.positionCount = differs ? points.Length : 0;
            if (differs) corrected.SetPositions(points);
        }

        /// <summary>Where the replay stands: the tool point, local to the planning frame.</summary>
        public void SetCursor(Pose tool) => cursor.localPosition = tool.position;

        public void Destroy()
        {
            if (root != null) Object.Destroy(root);
        }
    }
}
