using System;
using System.Collections.Generic;
using UnityEngine;
using Erupt.Robot;
using Erupt.Ui;

namespace Erupt.Plugins.Grasp
{
    /// <summary>
    /// The grasps of an object, shown where they are: an outline of the open gripper for every
    /// grasp (two fingers, the palm between them and a stem behind it), yellow and the brighter
    /// the better the generator thinks the grasp is, grey when the arm cannot reach it, and a translucent
    /// copy of the robot's gripper on the chosen one. An in-world widget (Guidelines Part 2):
    /// spatial data, shown where it is, coming and going with the selection.
    /// </summary>
    /// <remarks>
    /// A pointer chooses a grasp by its outline: every outline has a small trigger sphere at
    /// its palm. The spheres hang under the object itself, so that a press on one resolves to
    /// the object and leaves the selection as it is; the outlines stand in the scene on their
    /// own, so that nothing that looks at the object's renderers sees them.
    /// </remarks>
    public sealed class GraspSetWidget : IWorldWidget, IDisposable
    {
        public const string WidgetId = "grasps";

        // Bright yellow is a grasp the generator scores 1, a dull brown one it scores 0, and in
        // between by the score. Not red, green or blue (the arrows and rings round a selected
        // obstacle, and red is also a link in collision), not magenta (a joint at its limit),
        // not cyan (the selected object).
        public static readonly Color BestColor = new(1.00f, 0.84f, 0.10f, 0.95f);
        public static readonly Color WorstColor = new(0.62f, 0.38f, 0.14f, 0.95f);
        public static readonly Color UnreachableColor = new(0.62f, 0.62f, 0.66f, 0.55f);
        public static readonly Color ChosenColor = new(1f, 1f, 1f, 1f);
        public static readonly Color GripperColor = new(0.20f, 0.85f, 0.90f, 0.45f);

        private const float LineWidth = 0.003f, ChosenLineWidth = 0.007f;
        private const float CatchRadius = 0.014f;
        // How much of the gripper's depth the outline's fingers take, and how long its stem is.
        private const float FingerShare = 0.45f, LongestFinger = 0.05f, Stem = 0.03f;

        private readonly GameObject root;
        private readonly GameObject catchers;
        private readonly List<LineRenderer> outlines = new();
        private readonly Dictionary<Collider, int> indexByCatcher = new();
        private readonly GraspSet set;
        private GameObject gripper;
        private Pose endEffectorInGripper;

        public string Id => WidgetId;
        public GameObject GameObject => root;
        /// <summary>The outlines, one per grasp, in the set's order.</summary>
        public IReadOnlyList<LineRenderer> Outlines => outlines;
        /// <summary>The copy of the robot's gripper on the chosen grasp; null for a robot that has none to show.</summary>
        public GameObject Gripper => gripper;

        public GraspSetWidget(GraspSet set)
        {
            this.set = set;
            root = new GameObject($"Grasps ({set.ObjectId})");
            RobotOwned.Mark(root, set.Robot);

            Shader shader = Shader.Find("Sprites/Default");
            Material material = shader != null ? new Material(shader) : null;
            float finger = Mathf.Min(LongestFinger, set.Depth * FingerShare);
            float half = 0.5f * set.Width;
            // In the grasp's own frame: x the closing direction, y the approach.
            var shape = new[]
            {
                new Vector3(-half, set.Depth, 0f), new Vector3(-half, set.Depth - finger, 0f),
                new Vector3(0f, set.Depth - finger, 0f), new Vector3(0f, set.Depth - finger - Stem, 0f),
                new Vector3(0f, set.Depth - finger, 0f),
                new Vector3(half, set.Depth - finger, 0f), new Vector3(half, set.Depth, 0f)
            };

            catchers = MakeCatcherRoot(set.Object);
            for (int i = 0; i < set.Count; i++)
            {
                GraspCandidate grasp = set.Grasps[i];
                var go = new GameObject($"Grasp {i + 1}");
                go.transform.SetParent(root.transform, false);
                go.transform.SetPositionAndRotation(grasp.Grasp.position, grasp.Grasp.rotation);

                var line = go.AddComponent<LineRenderer>();
                line.useWorldSpace = false;
                line.positionCount = shape.Length;
                line.SetPositions(shape);
                line.numCornerVertices = 2;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                if (material != null) line.sharedMaterial = material;
                outlines.Add(line);

                if (catchers != null)
                {
                    var catcher = new GameObject($"Grasp {i + 1}");
                    catcher.layer = set.Object.layer;
                    catcher.transform.SetParent(catchers.transform, false);
                    catcher.transform.position = grasp.Grasp.position + (set.Depth - finger) * GraspPoses.Approach(grasp.Grasp);
                    var sphere = catcher.AddComponent<SphereCollider>();
                    sphere.isTrigger = true;
                    sphere.radius = CatchRadius;
                    indexByCatcher[sphere] = i;
                }
            }

            RobotGhosts ghosts = set.Robot != null ? set.Robot.Ghosts : null;
            if (ghosts != null && ghosts.CanShowGripperGhost)
                gripper = ghosts.SpawnGripperGhost(GripperColor, out endEffectorInGripper);
            ShowChosen();
        }

        // A child of the object that undoes the object's scale, so that the spheres under it are
        // spheres of the size they say. Null for an object squashed flat (nothing to undo).
        private static GameObject MakeCatcherRoot(GameObject target)
        {
            if (target == null) return null;
            Vector3 scale = target.transform.lossyScale;
            if (Mathf.Approximately(scale.x, 0f) || Mathf.Approximately(scale.y, 0f) || Mathf.Approximately(scale.z, 0f)) return null;
            var go = new GameObject("Grasp catchers");
            go.layer = target.layer;
            go.transform.SetParent(target.transform, false);
            go.transform.localScale = new Vector3(1f / scale.x, 1f / scale.y, 1f / scale.z);
            return go;
        }

        /// <summary>The grasp whose catcher a pointer hit; false for any other collider.</summary>
        public bool TryGetGrasp(Collider hit, out int index)
        {
            index = -1;
            return hit != null && indexByCatcher.TryGetValue(hit, out index);
        }

        /// <summary>The catcher of a grasp; null when the object could not carry catchers.</summary>
        public Collider CatcherOf(int index)
        {
            foreach (KeyValuePair<Collider, int> pair in indexByCatcher)
                if (pair.Value == index) return pair.Key;
            return null;
        }

        /// <summary>
        /// The colour of a grasp's outline when it is not the chosen one: by its score as it is,
        /// so that a set of grasps that are all good is all bright.
        /// </summary>
        public static Color ColorFor(GraspCandidate grasp) =>
            grasp.Reachable ? Color.Lerp(WorstColor, BestColor, Mathf.Clamp01(grasp.Score)) : UnreachableColor;

        /// <summary>Draw the set's chosen grasp as the chosen one, and put the gripper on it.</summary>
        public void ShowChosen()
        {
            for (int i = 0; i < outlines.Count; i++)
            {
                bool chosen = i == set.ChosenIndex;
                Color color = chosen ? ChosenColor : ColorFor(set.Grasps[i]);
                LineRenderer line = outlines[i];
                line.startColor = line.endColor = color;
                line.widthMultiplier = chosen ? ChosenLineWidth : LineWidth;
                // The chosen one is drawn over the others.
                line.sortingOrder = chosen ? 1 : 0;
            }

            GraspCandidate current = set.Chosen;
            if (gripper == null) return;
            gripper.SetActive(current != null && !robotIsThere);
            if (current == null) return;
            Pose pose = RobotGhosts.GripperGhostPose(current.Link, endEffectorInGripper);
            gripper.transform.SetPositionAndRotation(pose.position, pose.rotation);
        }

        /// <summary>
        /// Whether the robot's own gripper is at the chosen grasp. The copy is not shown then:
        /// it would lie exactly on the gripper it is a copy of.
        /// </summary>
        public bool RobotIsThere
        {
            get => robotIsThere;
            set
            {
                if (robotIsThere == value) return;
                robotIsThere = value;
                if (gripper != null) gripper.SetActive(set.Chosen != null && !robotIsThere);
            }
        }
        private bool robotIsThere;

        public void Dispose()
        {
            Remove(gripper);
            Remove(catchers);
            Remove(root);
            gripper = null;
            indexByCatcher.Clear();
            outlines.Clear();
        }

        private static void Remove(GameObject go)
        {
            if (go == null) return;
            go.SetActive(false);
            if (Application.isPlaying) UnityEngine.Object.Destroy(go);
            else UnityEngine.Object.DestroyImmediate(go);
        }
    }
}
