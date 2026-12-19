namespace Erupt.Robot
{
    /// <summary>
    /// Puts the robot in the headset back in the pose it starts in
    /// (<see cref="RobotInstance.TryGetInitialPose"/>), undoably: undo gives it the pose it had.
    /// Hand it to <see cref="Erupt.Interaction.UndoStack.Do"/>. A <see cref="JointPoseCommand"/>
    /// under the name the undo history shows for it.
    /// </summary>
    public sealed class ResetPoseCommand : JointPoseCommand
    {
        /// <param name="joints">The joints of the pose to go to, in the robot's own names.</param>
        /// <param name="positions">Their positions: radians, or metres for a prismatic joint.</param>
        public ResetPoseCommand(RobotInstance robot, string[] joints, double[] positions)
            : base(robot, joints, positions, robot != null ? $"Reset pose of {robot.Id}" : "Reset pose")
        {
        }
    }
}
