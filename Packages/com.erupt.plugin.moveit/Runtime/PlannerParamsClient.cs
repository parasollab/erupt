using System;
using System.Collections.Generic;
using System.Linq;
using Erupt.Robot;
using Erupt.Ros;
using RosMessageTypes.EruptInterfaces;
using RosMessageTypes.Moveit;

namespace Erupt.Plugins.MoveIt
{
    /// <summary>
    /// One robot's planners and their parameters, as its move_group has them. Every parameter
    /// a planner accepts is listed by ERUPT's own capability (<c>describe_planner_params</c>);
    /// MoveIt's <c>get_planner_params</c> only knows those its configuration file names.
    /// </summary>
    public sealed class PlannerParamsClient
    {
        public const string QueryService = "query_planner_interface";
        public const string DescribeService = "describe_planner_params";
        public const string SetService = "set_planner_params";

        /// <summary>Why nothing is listed when the ROS side has no such service.</summary>
        public const string UnavailableReason = "This robot's ROS side cannot list planner parameters (update erupt_ws).";

        private readonly IRosBus ros;
        private readonly string group;

        public PlannerParamsClient(RobotInstance robot)
        {
            ros = robot.Ros;
            group = robot.Profile != null ? robot.Profile.armGroup ?? "" : "";
            ros.RegisterRosService<QueryPlannerInterfacesRequest, QueryPlannerInterfacesResponse>(QueryService);
            ros.RegisterRosService<DescribePlannerParamsRequest, DescribePlannerParamsResponse>(DescribeService);
            ros.RegisterRosService<SetPlannerParamsRequest, SetPlannerParamsResponse>(SetService);
        }

        /// <summary>The planners a pipeline offers the robot's arm group.</summary>
        public void ListPlanners(string pipeline, Action<string[]> done) =>
            ros.SendServiceMessage<QueryPlannerInterfacesResponse>(QueryService, new QueryPlannerInterfacesRequest(), response =>
                done(MoveItPlanningClient.PlannersForGroup(
                    response?.planner_interfaces?.FirstOrDefault(p => p.pipeline_id == pipeline)?.planner_ids, group)));

        /// <summary>Every parameter of a planner, or none and the reason.</summary>
        /// <param name="reset">First undo every change made since move_group started.</param>
        public void Describe(string pipeline, string planner, Action<PlannerParamMsg[], string> done, bool reset = false) =>
            ros.SendServiceMessage<DescribePlannerParamsResponse>(DescribeService,
                new DescribePlannerParamsRequest(pipeline, planner, group, reset), response =>
                {
                    if (response != null && response.success) { done(response.@params, null); return; }
                    // A request the endpoint could not deliver comes back as an empty message.
                    done(Array.Empty<PlannerParamMsg>(),
                         string.IsNullOrEmpty(response?.message) ? UnavailableReason : response.message);
                });

        /// <summary>
        /// Change parameters of a planner until move_group restarts. MoveIt's answer is empty
        /// whether it took them or not: <see cref="Describe"/> tells.
        /// </summary>
        public void Set(string pipeline, string planner, IReadOnlyDictionary<string, string> values, Action done) =>
            ros.SendServiceMessage<SetPlannerParamsResponse>(SetService,
                new SetPlannerParamsRequest(pipeline, planner, group, ToMessage(values), false), _ => done());

        public static PlannerParamsMsg ToMessage(IReadOnlyDictionary<string, string> values) =>
            new PlannerParamsMsg(values.Keys.ToArray(), values.Values.ToArray(), Array.Empty<string>());
    }
}
