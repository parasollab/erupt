using System;
using System.Collections.Generic;
using UnityEngine;
using Erupt.Robot;
using RosMessageTypes.Moveit;

namespace Erupt.Plugins.MoveIt
{
    /// <summary>
    /// Keeps one robot's <see cref="LinkCollisionIndicator"/> showing what that robot's MoveIt
    /// says: it asks <c>check_state_validity</c> about the robot as it is posed in Unity and
    /// hands the indicator the links the answer names, so the links the planner would refuse
    /// are red while the user moves the arm, before they ask for a plan. The answer is
    /// MoveIt's own (its planning scene, its padding, its allowed collisions, the robot
    /// against itself and what it carries), not a second collision check in Unity.
    /// </summary>
    /// <remarks>
    /// One request is in flight at a time. While the robot moves it is asked about every
    /// <see cref="MovingSeconds"/>; while it stands still, every <see cref="IdleSeconds"/>,
    /// because the planning scene changes without the robot (an obstacle is moved into it).
    /// Nothing is asked while a plan is being made: move_group answers its services one after
    /// the other. When ROS is away, or an answer does not come, nothing is known and nothing
    /// is shown. No MonoBehaviour: the plugin calls <see cref="Tick"/> every frame.
    /// </remarks>
    public sealed class StateCollisionMonitor : IDisposable
    {
        private readonly MoveItPlanningClient client;
        private readonly RobotInstance robot;
        private readonly LinkCollisionIndicator indicator;
        private readonly Func<string, Transform> findCarried;

        // Joint positions closer than this (rad, or m) are the same pose.
        private const float SamePose = 1e-4f;

        private readonly List<Transform> colliding = new List<Transform>();
        private readonly Dictionary<string, Transform> partByRosName = new Dictionary<string, Transform>();
        private float[] askedPositions = Array.Empty<float>();
        private float askedAt = float.NegativeInfinity;
        private float notBefore = float.NegativeInfinity;
        private int request, sent;
        private bool waiting, wasPlanning, disposed;

        /// <summary>Seconds between requests while the robot is moving.</summary>
        public float MovingSeconds { get; set; } = 0.1f;
        /// <summary>Seconds between requests while the robot stands still.</summary>
        public float IdleSeconds { get; set; } = 1f;

        /// <summary>How long an answer may take before the request counts as lost.</summary>
        public float AnswerTimeoutSeconds { get; set; } = 2f;
        /// <summary>
        /// How long to wait after a lost request before asking again: the endpoint logs an
        /// error for every request to a service that is not up (move_group still starting).
        /// </summary>
        public float RetrySeconds { get; set; } = 3f;

        /// <summary>Off: nothing is asked and nothing is shown.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>The robot's indicator this monitor drives.</summary>
        public LinkCollisionIndicator Indicator => indicator;

        /// <summary>
        /// The parts of the robot MoveIt last reported in collision: links, and objects the
        /// robot carries. Empty when the robot is clear and when nothing is known.
        /// </summary>
        public IReadOnlyList<Transform> Colliding => colliding;

        /// <summary>True when MoveIt has answered for the robot's pose (or one just before it) and the answer stands.</summary>
        public bool IsKnown { get; private set; }

        /// <summary>Requests sent since this monitor was created.</summary>
        public int RequestsSent => sent;

        /// <summary>Fires when <see cref="Colliding"/> or <see cref="IsKnown"/> changes.</summary>
        public event Action Changed;

        /// <param name="findCarried">The Unity object of a body MoveIt has attached to the robot, by its id; may be null.</param>
        public StateCollisionMonitor(MoveItPlanningClient client, RobotInstance robot, Func<string, Transform> findCarried = null)
        {
            this.client = client ?? throw new ArgumentNullException(nameof(client));
            this.robot = robot != null ? robot : throw new ArgumentNullException(nameof(robot));
            this.findCarried = findCarried;
            indicator = LinkCollisionIndicator.For(robot.gameObject);
        }

        public void Dispose()
        {
            disposed = true;
            Forget();
        }

        /// <summary>Nothing is known any more (ROS is away, the display was switched off): the tints go and the next <see cref="Tick"/> asks afresh.</summary>
        public void Forget()
        {
            waiting = false;
            request++;                       // an answer still on its way is not for us any more
            askedAt = notBefore = float.NegativeInfinity;
            SetResult(null, known: false);
        }

        /// <summary>Ask when it is time to; call every frame.</summary>
        public void Tick()
        {
            if (disposed) return;
            if (!Enabled || !client.CanCheckStates || !client.IsOnline || !client.RosRobotIsOurs || robot == null || robot.Model == null)
            {
                if (IsKnown || waiting || colliding.Count > 0) Forget();
                return;
            }

            float now = Time.realtimeSinceStartup;
            // move_group answers one service at a time: while it plans, a request waits behind
            // the plan, so none is sent and the one in flight is given until the plan is done.
            if (client.IsPlanning) { wasPlanning = true; return; }
            if (wasPlanning)
            {
                wasPlanning = false;
                if (waiting) askedAt = now;
            }

            if (waiting)
            {
                if (now - askedAt < AnswerTimeoutSeconds) return;
                // No answer: MoveIt is not up yet, or does not offer the service. What comes
                // up next may be another robot's: ask again once it has said which it is.
                client.ForgetRosRobot();
                waiting = false;
                notBefore = now + RetrySeconds;
                SetResult(null, known: false);
            }
            if (now < notBefore) return;

            // The pose is read at the asking rate, not on every frame: reading it copies it.
            float since = now - askedAt;
            if (since < Mathf.Min(MovingSeconds, IdleSeconds)) return;
            float[] positions = robot.Model.GetJointStatePositions();
            bool moved = !SameAs(positions, askedPositions);
            if (since < (moved ? MovingSeconds : IdleSeconds)) return;

            int id = ++request;
            sent++;
            askedPositions = positions;
            askedAt = now;
            waiting = true;
            // On a test bus the answer arrives inside this call.
            if (!client.CheckState(client.CaptureRobotState(), response => OnAnswer(id, response))) waiting = false;
        }

        private void OnAnswer(int id, GetStateValidityResponse response)
        {
            // A late answer to a request that was given up, or one from before a Forget.
            if (disposed || id != request || !waiting) return;
            waiting = false;

            ContactInformationMsg[] contacts = response?.contacts ?? Array.Empty<ContactInformationMsg>();
            var parts = new List<Transform>();
            foreach (ContactInformationMsg contact in contacts)
            {
                if (contact == null) continue;
                Add(parts, PartOf(contact.contact_body_1, contact.body_type_1));
                Add(parts, PartOf(contact.contact_body_2, contact.body_type_2));
            }
            // "Not valid" with no contact is also what a request the endpoint could not deliver
            // comes back as (an empty message): it says nothing about collisions.
            SetResult(parts, known: response != null && (response.valid || contacts.Length > 0));
        }

        private static void Add(List<Transform> parts, Transform part)
        {
            if (part != null && !parts.Contains(part)) parts.Add(part);
        }

        private void SetResult(List<Transform> parts, bool known)
        {
            bool changed = known != IsKnown || !SameParts(parts, colliding);
            IsKnown = known;
            colliding.Clear();
            if (parts != null) colliding.AddRange(parts);
            if (indicator != null)
            {
                // Not known is not "clear a moment ago": the tints go at once.
                if (known) indicator.Show(colliding);
                else indicator.Clear();
            }
            if (changed) Changed?.Invoke();
        }

        private static bool SameParts(List<Transform> a, List<Transform> b)
        {
            int count = a?.Count ?? 0;
            if (count != b.Count) return false;
            for (int i = 0; i < count; i++)
                if (!b.Contains(a[i])) return false;
            return true;
        }

        private static bool SameAs(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (Mathf.Abs(a[i] - b[i]) > SamePose) return false;
            return true;
        }

        // ---- from MoveIt's names to what is tinted ----------------------------------------------

        // What to tint for one side of a contact: the robot's link, or the object the robot
        // carries. A world object is not tinted: the robot's part that touches it is.
        private Transform PartOf(string body, uint type)
        {
            if (string.IsNullOrEmpty(body)) return null;
            if (type == ContactInformationMsg.ROBOT_ATTACHED)
                return findCarried != null ? findCarried(body) : null;
            if (type != ContactInformationMsg.ROBOT_LINK) return null;

            if (partByRosName.TryGetValue(body, out Transform part) && part != null) return part;
            part = ResolveLink(body);
            if (part != null) partByRosName[body] = part;
            return part;
        }

        // The link as the Unity robot names it, then through the robot's ROS name rule, then,
        // for a link the Unity robot does not have (MoveIt's robot may carry extra collision
        // links, named after the link they are fixed to: "fr3_link5_sc"), the link whose name
        // it starts with.
        private Transform ResolveLink(string rosName)
        {
            IRobotModel model = robot.Model;
            if (model.TryFindLinkTransform(rosName, out Transform link)) return link;
            string localName = robot.Names.ToLocal(rosName);
            if (localName != rosName && model.TryFindLinkTransform(localName, out link)) return link;

            Transform root = model.Root != null ? model.Root : robot.transform;
            Transform best = null;
            foreach (ArticulationBody body in root.GetComponentsInChildren<ArticulationBody>(true))
            {
                string name = body.name;
                bool prefix = rosName.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                              || localName.StartsWith(name, StringComparison.OrdinalIgnoreCase);
                if (prefix && (best == null || name.Length > best.name.Length)) best = body.transform;
            }
            if (best == null)
                Debug.LogWarning($"[moveit] MoveIt reports link '{rosName}' of robot '{robot.Id}' in collision, and the Unity robot has no such link to show it on.");
            return best;
        }
    }
}
