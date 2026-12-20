//Written by hand, not generated: moveit_msgs/msg/MotionPlanRequest as moveit_msgs 2.6.0 to
//2.7.1 lay it out (ROS 2 Jazzy and Kilted), which is MotionPlanRequestMsg without its last
//field, smoothness_level (added in 2.7.2, ROS 2 Lyrical). See MESSAGES.md.
using Unity.Robotics.ROSTCPConnector.MessageGeneration;

namespace RosMessageTypes.Moveit
{
    /// <summary>
    /// A planning request in the form a host with <c>moveit_msgs</c> older than 2.7.2 decodes.
    /// The endpoint decodes what Unity sends with the definitions installed on its host, so the
    /// bytes have to follow that host's layout. Only sent, never received: nothing registers it
    /// for deserialisation, and to the rest of the code it is a <see cref="MotionPlanRequestMsg"/>.
    /// </summary>
    public class MotionPlanRequestJazzyMsg : MotionPlanRequestMsg
    {
        /// <summary>The same request as <paramref name="request"/>, sharing its contents.</summary>
        public MotionPlanRequestJazzyMsg(MotionPlanRequestMsg request) : base(
            request.workspace_parameters, request.start_state, request.goal_constraints,
            request.path_constraints, request.trajectory_constraints, request.reference_trajectories,
            request.pipeline_id, request.planner_id, request.group_name,
            request.num_planning_attempts, request.allowed_planning_time,
            request.max_velocity_scaling_factor, request.max_acceleration_scaling_factor,
            request.cartesian_speed_limited_link, request.max_cartesian_speed,
            request.smoothness_level)
        {
        }

        public override void SerializeTo(MessageSerializer serializer)
        {
            serializer.Write(this.workspace_parameters);
            serializer.Write(this.start_state);
            serializer.WriteLength(this.goal_constraints);
            serializer.Write(this.goal_constraints);
            serializer.Write(this.path_constraints);
            serializer.Write(this.trajectory_constraints);
            serializer.WriteLength(this.reference_trajectories);
            serializer.Write(this.reference_trajectories);
            serializer.Write(this.pipeline_id);
            serializer.Write(this.planner_id);
            serializer.Write(this.group_name);
            serializer.Write(this.num_planning_attempts);
            serializer.Write(this.allowed_planning_time);
            serializer.Write(this.max_velocity_scaling_factor);
            serializer.Write(this.max_acceleration_scaling_factor);
            serializer.Write(this.cartesian_speed_limited_link);
            serializer.Write(this.max_cartesian_speed);
            // No smoothness_level: this layout ends here.
        }
    }
}
