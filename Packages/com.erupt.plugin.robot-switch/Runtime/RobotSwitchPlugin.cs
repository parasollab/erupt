using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using TMPro;
using Unity.Robotics.ROSTCPConnector;
using RosMessageTypes.EruptInterfaces;
using Erupt.Environment;
using Erupt.Interaction;
using Erupt.Robot;
using Erupt.Ros;
using Erupt.Ui;

namespace Erupt.Plugins.RobotSwitch
{
    /// <summary>
    /// Replaces a robot with another model while the app runs. The robot's ROS side has to be
    /// run by a <c>robot_manager</c> (<c>switchable.launch.py</c> in <c>erupt_ws</c>): the
    /// <b>Robot</b> tab asks it for another robot (action <c>switch_robot</c>), and the robot
    /// in the scene follows what the manager reports (topic <c>robot_manager/status</c>).
    /// </summary>
    /// <remarks>
    /// The scene has one rule: once a manager says a robot is ready, the scene shows that
    /// robot. So a switch asked for here, one asked for from a terminal, a switch that failed
    /// and went back, and a scene that starts with another robot than the ROS side all end the
    /// same way. The new robot takes the old one's id, namespace, base pose and place in the
    /// hierarchy; the other plugins see the old robot leave and a new one join.
    ///
    /// Any number of robots: one session per robot, on the robot's own bus, so each robot has
    /// its own manager in its own namespace.
    /// </remarks>
    public class RobotSwitchPlugin : EruptPluginBehaviour
    {
        public const string PluginId = "robot-switch";
        public const string TabId = "robot-switch";
        public const string Action = "switch_robot";
        public const string StatusTopic = "robot_manager/status";

        private static readonly Vector2 WideSize = new(420f, 56f);

        [Tooltip("The robots that can be switched to: robot prefabs, each known by its profile's ROS robot name (fr3, ur5e, …). " +
                 "Every robot listed here is built into the app.")]
        [SerializeField] private List<RobotInstance> robots = new();
        [Tooltip("A robot's manager counts as running for this long after its last status message (seconds).")]
        [SerializeField, Min(1.5f)] private float statusTimeoutSeconds = 5f;

        private RobotSessions<RobotSwitchSession> sessions;
        private ActiveRobotTab tab;
        private TextMeshProUGUI statusLabel, messageLabel;
        private string builtFor = "";
        private string chosen = "";
        // Robot id -> what the manager is doing, while a switch asked for here is under way.
        private readonly Dictionary<string, string> switching = new();
        private readonly HashSet<string> warned = new();

        /// <summary>The clock status messages are timed by. Tests put their own in.</summary>
        public Func<float> Clock = () => Time.unscaledTime;
        internal float Now => Clock();
        internal float StatusTimeoutSeconds => statusTimeoutSeconds;

        public override string Id => PluginId;
        public override string DisplayName => "Robot";

        /// <summary>The robot prefabs that can be switched to.</summary>
        public List<RobotInstance> Robots => robots;
        public RobotSwitchSession SessionFor(RobotInstance robot) => sessions?.For(robot);
        /// <summary>What the last switch asked for here came to.</summary>
        public string Message { get; private set; } = "";
        /// <summary>The reason of the last refusal, for tests.</summary>
        public string LastRefusal { get; private set; } = "";

        protected override void OnRegister(IEruptContext context)
        {
            sessions = new RobotSessions<RobotSwitchSession>(context.Robots,
                robot => robot.Ros != null ? new RobotSwitchSession(this, robot) : null);
            if (context.Ui == null) return;
            tab = new ActiveRobotTab(context.Ui, context.Robots, TabId, DisplayName, BuildTab);
            if (tab.Tab != null) tab.Tab.Order = 35;   // after Demonstrations (30)
        }

        protected override void OnUnregister(IEruptContext context)
        {
            sessions?.Dispose();
            sessions = null;
            tab?.Dispose();
            tab = null;
            context?.Ui?.RemoveTab(TabId);
        }

        private void Update() => Tick();

        /// <summary>Make the scene show the robot each manager says is ready.</summary>
        public void Tick()
        {
            if (sessions == null) return;
            // Replacing a robot ends its session and starts another: walk a copy.
            foreach (RobotSwitchSession session in sessions.ToArray())
            {
                // A manager that stops publishing goes away without a message to say so.
                if (session.Lapsed()) Refresh();
                if (!session.ManagerPresent || session.Status.state != "ready") continue;
                string running = session.Status.active_robot ?? "";
                if (running.Length == 0 || running == NameOf(session.Robot)) continue;
                RobotInstance prefab = PrefabFor(running);
                if (prefab != null)
                {
                    // The new robot's session starts knowing what the manager last said.
                    SessionFor(Replace(session.Robot, prefab))?.Adopt(session);
                    Refresh();
                }
                else if (warned.Add(running))
                    Debug.LogWarning($"[robot-switch] The ROS side of robot '{session.Robot.Id}' runs '{running}', which is not in this " +
                                     "plugin's list of robots: the robot in the scene stays as it is.", this);
            }
        }

        // ------------------------------------------------------------------ asking

        /// <summary>The robots this robot can be switched to now: known to its manager and to this plugin.</summary>
        public string[] Offered(RobotInstance robot)
        {
            RobotSwitchSession session = SessionFor(robot);
            if (session == null || !session.ManagerPresent) return Array.Empty<string>();
            string current = NameOf(robot);
            return (session.Status.available_robots ?? Array.Empty<string>())
                .Where(name => name != current && PrefabFor(name) != null).ToArray();
        }

        /// <summary>Ask a robot's manager for another robot. Refuses, with the reason, when that cannot work now.</summary>
        public void Switch(RobotInstance robot, string target)
        {
            RobotSwitchSession session = SessionFor(robot);
            string why =
                robot == null ? "There is no robot to switch." :
                session == null ? "The robot is not connected to ROS." :
                !session.ManagerPresent ? "No robot manager is running for the robot. Start its ROS side with switchable.launch.py." :
                switching.ContainsKey(robot.Id) || session.Status.state == "starting" || session.Status.state == "switching"
                    ? "A robot is being started or switched already." :
                !Offered(robot).Contains(target) ? $"'{target}' is not a robot that can be switched to." : null;
            // Whatever needs the base to stay put (an execution, a planning task, a carried object) needs the robot to stay too.
            if (why == null) robot.CanPlaceBase(out why);
            if (!string.IsNullOrEmpty(why))
            {
                Refuse(robot != null ? robot.Id : null, why);
                return;
            }
            Send(session, robot.Id, target);
        }

        private async void Send(RobotSwitchSession session, string id, string target)
        {
            switching[id] = $"Switching to {target}…";
            Message = "";
            Refresh();
            try
            {
                // No timeout: starting a robot, and going back to the previous one when that fails, takes minutes.
                var response = await session.Client.SendGoalAsync(new SwitchRobotGoal(target), feedback =>
                {
                    switching[id] = $"Switching to {target}: {(feedback?.stage ?? "").Replace('_', ' ')}…";
                    Refresh();
                });
                if (!response.Accepted)
                {
                    Refuse(id, "The robot manager did not take the switch.");
                    return;
                }
                SwitchRobotResult result = (await response.Goal.Result).Result;
                Message = result?.message ?? "";
                if (result == null || !result.success)
                    Refuse(id, string.IsNullOrEmpty(Message) ? $"The switch to '{target}' failed." : Message);
            }
            catch (Exception e)
            {
                Refuse(id, $"The switch to '{target}' failed: {e.Message}");
            }
            finally
            {
                switching.Remove(id);
                Refresh();
            }
        }

        // ------------------------------------------------------------------ the robot in the scene

        private static string NameOf(RobotInstance robot) =>
            robot != null && robot.Profile != null ? robot.Profile.rosRobotName ?? "" : "";

        private RobotInstance PrefabFor(string rosRobotName) =>
            robots.FirstOrDefault(prefab => prefab != null && NameOf(prefab) == rosRobotName);

        /// <summary>Put an instance of a robot prefab where a robot is, with its id and namespace. Returns the new robot.</summary>
        public RobotInstance Replace(RobotInstance old, RobotInstance prefab)
        {
            IRobotRegistry registry = old.Registry;
            bool wasActive = registry != null && ReferenceEquals(registry.Active, old);
            string id = old.Id, rosNamespace = old.Namespace;
            Transform parent = old.transform.parent, frame = old.PlanningFrame;
            Pose pose = old.BasePose;

            // Under an inactive parent the copy is not enabled, so it can be given the old robot's id before it registers.
            var holder = new GameObject("RobotSwitch");
            holder.SetActive(false);
            RobotInstance next = Instantiate(prefab, holder.transform);
            next.name = old.name;
            next.Configure(id, rosNamespace, prefab.Profile);
            if (registry is RobotRegistry concrete) next.UseRegistry(concrete);
            // A frame the scene gave the old robot (shared, or the world origin) is the frame its ROS side still has.
            if (frame != null && !frame.IsChildOf(old.transform)) next.SetPlanningFrame(frame);
            next.transform.SetPositionAndRotation(pose.position, pose.rotation);

            // An object the old robot holds stays in the world, as it does on the ROS side.
            foreach (EnvironmentObject held in old.GetComponentsInChildren<EnvironmentObject>(true))
                held.transform.SetParent(null, true);
            // Off before it is destroyed: destruction waits for the end of the frame, and two robots cannot share an id.
            old.gameObject.SetActive(false);
            Discard(old.gameObject);

            next.transform.SetParent(parent, true);
            Discard(holder);
            if (wasActive && next.Registry != null) registry.SetActive(next);
            Refresh();
            return next;
        }

        private static void Discard(GameObject go)
        {
            if (Application.isPlaying) Destroy(go);
            else DestroyImmediate(go);
        }

        // ------------------------------------------------------------------ the tab

        /// <summary>The active robot's manager, in a sentence.</summary>
        public string StatusSummary
        {
            get
            {
                RobotInstance robot = Context?.Robots?.Active;
                RobotSwitchSession session = SessionFor(robot);
                if (robot == null) return "No robot";
                if (session == null) return "The robot is not connected to ROS.";
                if (!session.ManagerPresent) return "No robot manager is running for the robot. Start its ROS side with switchable.launch.py.";
                if (switching.TryGetValue(robot.Id, out string progress)) return progress;
                string running = session.Status.active_robot;
                return session.Status.state switch
                {
                    "ready" => $"Robot: {running}",
                    "starting" => $"Starting {running}…",
                    "switching" => $"Switching to {running}…",
                    _ => "No robot is running."
                };
            }
        }

        // Two interactive elements: which robot, and the button that asks for it.
        private void BuildTab(RectTransform content)
        {
            statusLabel = messageLabel = null;
            string[] offered = Offered(Context?.Robots?.Active);
            builtFor = string.Join(",", offered);
            if (content == null) return;
            if (!offered.Contains(chosen)) chosen = offered.FirstOrDefault() ?? "";

            var column = UiBuilder.CreateColumn("Robot", content, 8f);
            UiBuilder.Stretch(column.GetComponent<RectTransform>());
            Transform t = column.transform;
            statusLabel = UiBuilder.CreateLabel("Status", t, "", 18f);
            statusLabel.enableWordWrapping = true;
            if (offered.Length > 0)
            {
                UiBuilder.CreateCycle("Target", t, "Switch to", offered, Array.IndexOf(offered, chosen), WideSize,
                    index => chosen = offered[index]);
                UiBuilder.CreateButton("Switch", t, "Switch", WideSize, () => Switch(Context?.Robots?.Active, chosen));
            }
            messageLabel = UiBuilder.CreateLabel("Message", t, "", 18f);
            messageLabel.enableWordWrapping = true;
            Refresh();
        }

        // Something the tab shows has changed. The choices are drawn when the tab is built: build it again when they change.
        internal void Refresh()
        {
            if (tab != null && builtFor != string.Join(",", Offered(Context?.Robots?.Active))) tab.Rebuild();
            if (statusLabel != null) statusLabel.text = StatusSummary;
            if (messageLabel != null) messageLabel.text = Message;
        }

        private void Refuse(string robotId, string reason)
        {
            // The robot that was asked about may have been replaced since: find the one with its id now.
            RobotInstance robot = null;
            if (robotId != null) Context?.Robots?.TryGet(robotId, out robot);
            Transform subject = robot != null ? robot.transform : null;
            if (Context?.Router != null)
                Context.Router.ReportRefusal(InteractionRefusal.Refuse(RefusalCode.Unspecified, reason,
                    subject != null ? subject.position : transform.position, subject));
            else Debug.LogWarning($"[robot-switch] {reason}", this);
            LastRefusal = Message = reason;
            Refresh();
        }
    }

    /// <summary>
    /// What the plugin keeps for one robot: what the robot's manager last said, and the client
    /// of its action. Both on the robot's own bus, so the names resolve in its namespace.
    /// </summary>
    public sealed class RobotSwitchSession : IDisposable
    {
        private readonly RobotSwitchPlugin plugin;
        private readonly IRosBus bus;
        private float heardAt = float.NegativeInfinity;
        private bool wasPresent;

        public RobotInstance Robot { get; }
        internal IRosActionClient<SwitchRobotGoal, SwitchRobotResult, SwitchRobotFeedback> Client { get; }

        /// <summary>The last status the robot's manager published; null before the first.</summary>
        public RobotManagerStatusMsg Status { get; private set; }

        /// <summary>The robot's manager was heard from recently: the robot's ROS side can be switched.</summary>
        public bool ManagerPresent => Status != null && plugin.Now - heardAt <= plugin.StatusTimeoutSeconds;

        internal RobotSwitchSession(RobotSwitchPlugin plugin, RobotInstance robot)
        {
            this.plugin = plugin;
            Robot = robot;
            bus = robot.Ros;
            // Before any goal: the endpoint's subscriptions get no replay.
            bus.Subscribe<RobotManagerStatusMsg>(RobotSwitchPlugin.StatusTopic, OnStatus);
            Client = bus.RegisterActionClient<SwitchRobotGoal, SwitchRobotResult, SwitchRobotFeedback>(RobotSwitchPlugin.Action);
        }

        // The robot itself is replaced in the plugin's Tick, not here: that ends this session
        // and its subscription, which must not happen while the bus is calling it.
        private void OnStatus(RobotManagerStatusMsg status)
        {
            Status = status;
            heardAt = plugin.Now;
            wasPresent = true;
            plugin.Refresh();
        }

        internal void Adopt(RobotSwitchSession previous)
        {
            Status = previous.Status;
            heardAt = previous.heardAt;
            wasPresent = previous.wasPresent;
        }

        // True once, when the manager has stopped being heard from.
        internal bool Lapsed()
        {
            if (!wasPresent || ManagerPresent) return false;
            wasPresent = false;
            return true;
        }

        public void Dispose() => bus?.Unsubscribe<RobotManagerStatusMsg>(RobotSwitchPlugin.StatusTopic, OnStatus);
    }
}
