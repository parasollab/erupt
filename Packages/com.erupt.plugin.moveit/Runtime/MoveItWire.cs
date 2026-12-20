using RosMessageTypes.Moveit;

namespace Erupt.Plugins.MoveIt
{
    /// <summary>
    /// The MoveIt messages whose layout depends on the ROS 2 distribution of the host.
    /// </summary>
    /// <remarks>
    /// The endpoint decodes what the app sends with the message definitions installed on its
    /// host, so a message that changed between distributions has to be sent in the host's form.
    /// The bindings in <c>Runtime/Messages</c> follow the newest supported distribution; this
    /// is where an older host gets the older form. The host is the one the robot's bus reports
    /// (<see cref="Erupt.Ros.IRosBus.HostRosDistro"/>), so robots on different hosts are each
    /// served correctly. One message differs so far: <c>moveit_msgs/MotionPlanRequest</c> ends
    /// with <c>smoothness_level</c> from <c>moveit_msgs</c> 2.7.2 (Lyrical) on.
    /// </remarks>
    public static class MoveItWire
    {
        /// <summary>
        /// Whether the host's <c>MotionPlanRequest</c> ends with <c>smoothness_level</c>. False
        /// for the distributions released before the field (up to Kilted) and for a host that
        /// does not name its distribution: an endpoint that old runs one of those. True for
        /// Lyrical, Rolling and any name not known here, which is a later release.
        /// </summary>
        public static bool HasSmoothnessLevel(string hostRosDistro)
        {
            switch ((hostRosDistro ?? "").Trim().ToLowerInvariant())
            {
                case "":
                case "humble":
                case "iron":
                case "jazzy":
                case "kilted":
                    return false;
                default:
                    return true;
            }
        }

        /// <summary>
        /// <paramref name="request"/> in the form the host decodes: itself, or the same request
        /// without the trailing field for a host that predates it.
        /// </summary>
        public static MotionPlanRequestMsg ForHost(MotionPlanRequestMsg request, string hostRosDistro)
        {
            if (request == null) return null;
            bool hostHasField = HasSmoothnessLevel(hostRosDistro);
            if (request is MotionPlanRequestJazzyMsg)
                return hostHasField ? new MotionPlanRequestMsg(
                    request.workspace_parameters, request.start_state, request.goal_constraints,
                    request.path_constraints, request.trajectory_constraints, request.reference_trajectories,
                    request.pipeline_id, request.planner_id, request.group_name,
                    request.num_planning_attempts, request.allowed_planning_time,
                    request.max_velocity_scaling_factor, request.max_acceleration_scaling_factor,
                    request.cartesian_speed_limited_link, request.max_cartesian_speed,
                    request.smoothness_level) : request;
            return hostHasField ? request : new MotionPlanRequestJazzyMsg(request);
        }
    }
}
