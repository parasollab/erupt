using System;
using UnityEngine;
using RosMessageTypes.EruptInterfaces;
using Erupt.Robot;
using Erupt.Ros;

namespace Erupt.Plugins.Grasp
{
    /// <summary>
    /// What the grasp plugin keeps for one robot: the state of the robot's grasp generator on
    /// the ROS side, and the request that is under way. Everything goes over the robot's own
    /// bus, so the names resolve in the robot's namespace.
    /// </summary>
    public sealed class GraspSession : IDisposable
    {
        public const string Service = "generate_grasps";
        public const string StatusTopic = "grasp_generator_status";

        private readonly GraspPlugin plugin;
        private readonly IRosBus bus;
        private float heardAt = float.NegativeInfinity;
        private int requestSerial;
        private float deadline;
        private Action<GenerateGraspsResponse> pending;
        private bool wasPresent;

        public RobotInstance Robot { get; }

        /// <summary>The last status the robot's grasp generator published; null before the first.</summary>
        public GraspGeneratorStatusMsg Status { get; private set; }

        /// <summary>The robot's grasp generator was heard from recently: the robot's ROS side has one.</summary>
        public bool GeneratorPresent => Status != null && plugin.Now - heardAt <= plugin.StatusTimeoutSeconds;

        /// <summary>The generator is there and says it can answer now.</summary>
        public bool GeneratorReady => GeneratorPresent && Status.ready;

        /// <summary>A request is under way.</summary>
        public bool IsGenerating => pending != null;

        /// <summary>The robot has a gripper to grasp with.</summary>
        public bool HasGripper => Robot != null && Robot.Gripper != null;

        internal GraspSession(GraspPlugin plugin, RobotInstance robot)
        {
            this.plugin = plugin;
            Robot = robot;
            bus = robot.Ros;
            bus.RegisterRosService<GenerateGraspsRequest, GenerateGraspsResponse>(Service);
            bus.Subscribe<GraspGeneratorStatusMsg>(StatusTopic, OnStatus);
            robot.BaseMoved += OnBaseMoved;
        }

        /// <summary>Why the generator cannot be asked now, in words for the user; null when it can.</summary>
        public string WhyNotReady()
        {
            string robot = plugin.NameFor(Robot);
            if (!HasGripper) return $"{robot} has no gripper to grasp with.";
            if (!GeneratorPresent)
                return $"No grasp generator is running for {robot}. Start its ROS side with grasp:=true.";
            if (!Status.ready)
                return string.IsNullOrEmpty(Status.message) ? $"The grasp generator of {robot} is not ready." : Status.message + ".";
            return null;
        }

        /// <summary>
        /// Ask for grasps. <paramref name="done"/> gets the answer, or null when none came in time.
        /// A request made while another is under way replaces it: the first answer is dropped.
        /// </summary>
        internal void Request(string objectId, int count, float minimumScore, Action<GenerateGraspsResponse> done)
        {
            int serial = ++requestSerial;
            pending = done;
            deadline = plugin.Now + plugin.RequestTimeoutSeconds;
            var request = new GenerateGraspsRequest
            {
                object_id = objectId,
                num_grasps = (uint)Mathf.Max(1, count),
                min_score = Mathf.Clamp01(minimumScore),
                // Poses and joint states for the link the robot in the scene is posed by.
                link_name = Robot.Names.ToRos(Robot.Profile != null ? Robot.Profile.endEffectorLink ?? "" : "")
            };
            bus.SendServiceMessage<GenerateGraspsResponse>(Service, request, response =>
            {
                if (serial != requestSerial || pending == null) return;   // replaced, timed out or cancelled
                Action<GenerateGraspsResponse> callback = pending;
                pending = null;
                callback(response);
            });
        }

        /// <summary>Forget the request under way; its answer is dropped.</summary>
        internal void Cancel() => pending = null;

        internal void Tick()
        {
            // A generator that stops publishing goes away without a message to say so.
            if (wasPresent && !GeneratorPresent)
            {
                wasPresent = false;
                plugin.OnGeneratorChanged(this);
            }
            if (pending == null || plugin.Now < deadline) return;
            Action<GenerateGraspsResponse> callback = pending;
            pending = null;
            callback(null);
        }

        private void OnStatus(GraspGeneratorStatusMsg status)
        {
            bool was = GeneratorPresent, wasReady = GeneratorReady;
            Status = status;
            heardAt = plugin.Now;
            wasPresent = true;
            if (was != GeneratorPresent || wasReady != GeneratorReady) plugin.OnGeneratorChanged(this);
        }

        private void OnBaseMoved(RobotInstance robot, Pose previous) => plugin.OnBaseMoved(this);

        public void Dispose()
        {
            pending = null;
            if (Robot != null) Robot.BaseMoved -= OnBaseMoved;
            bus?.Unsubscribe<GraspGeneratorStatusMsg>(StatusTopic, OnStatus);
        }
    }
}
