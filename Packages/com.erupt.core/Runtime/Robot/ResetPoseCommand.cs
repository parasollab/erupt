using System;
using Erupt.Interaction;

namespace Erupt.Robot
{
    /// <summary>
    /// Puts the robot in the headset back in the pose it starts in
    /// (<see cref="RobotInstance.TryGetInitialPose"/>), undoably: undo gives it the pose it had.
    /// Hand it to <see cref="UndoStack.Do"/>.
    /// </summary>
    /// <remarks>
    /// This is the robot model only. Nothing is planned and nothing is sent to ROS: the robot
    /// in the headset is the user's to pose, and this poses it, as a drag of its end effector
    /// does. Whatever was feeding the robot from elsewhere (a mirror of the ROS robot's joint
    /// states, the following of an execution) lets go, as it does for a drag. The joints go
    /// through the robot model like every other write, so they stay inside the limits.
    /// </remarks>
    public sealed class ResetPoseCommand : IUndoableCommand
    {
        private readonly RobotInstance robot;
        private readonly string[] joints;
        private readonly double[] positions;
        private string[] previousJoints;
        private double[] previousPositions;

        /// <param name="joints">The joints of the pose to go to, in the robot's own names.</param>
        /// <param name="positions">Their positions: radians, or metres for a prismatic joint.</param>
        public ResetPoseCommand(RobotInstance robot, string[] joints, double[] positions)
        {
            this.robot = robot != null ? robot : throw new ArgumentNullException(nameof(robot));
            this.joints = joints ?? throw new ArgumentNullException(nameof(joints));
            this.positions = positions ?? throw new ArgumentNullException(nameof(positions));
            if (joints.Length != positions.Length) throw new ArgumentException("One position for every joint.", nameof(positions));
        }

        public string Label => robot != null ? $"Reset pose of {robot.Id}" : "Reset pose";

        public void Execute()
        {
            IRobotModel model = robot != null ? robot.Model : null;
            if (model == null) return;

            previousJoints = model.GetJointStateNames();
            float[] now = model.GetJointStatePositions();
            previousPositions = new double[now != null ? now.Length : 0];
            for (int i = 0; i < previousPositions.Length; i++) previousPositions[i] = now[i];

            model.TakeControl();
            model.ApplyJointState(joints, positions);
        }

        public void Undo()
        {
            IRobotModel model = robot != null ? robot.Model : null;
            if (model == null || previousJoints == null || previousJoints.Length != previousPositions.Length) return;
            model.TakeControl();
            model.ApplyJointState(previousJoints, previousPositions);
        }
    }
}
