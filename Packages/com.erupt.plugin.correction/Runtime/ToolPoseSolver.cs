using System;
using System.Collections.Generic;
using UnityEngine;
using Erupt.Robot;

namespace Erupt.Plugins.Correction
{
    /// <summary>
    /// Inverse kinematics that holds the end effector's rotation: brings the end-effector link
    /// to a position *and* a rotation, where the core's drag solver only reaches a position and
    /// lets the wrist swing. A push must not tilt the tool, or the correction reads as a
    /// correction of the tilt.
    /// </summary>
    /// <remarks>
    /// Works through <see cref="IRobotModel"/> alone, so on any robot and inside its joint
    /// limits: the Jacobian is measured by nudging each arm joint and reading where the end
    /// effector went, and the step is damped least squares. It leaves the robot at the solution.
    /// </remarks>
    public sealed class ToolPoseSolver
    {
        /// <summary>How far the end effector ended from the target.</summary>
        public readonly struct Result
        {
            public readonly float PositionError;
            public readonly float RotationErrorDegrees;
            public readonly int Iterations;

            public Result(float positionError, float rotationErrorDegrees, int iterations)
            {
                PositionError = positionError;
                RotationErrorDegrees = rotationErrorDegrees;
                Iterations = iterations;
            }

            public bool Reached(float metres, float degrees) => PositionError <= metres && RotationErrorDegrees <= degrees;
        }

        public const float PositionTolerance = 0.0005f;
        public const float RotationToleranceDegrees = 0.2f;

        // One radian of rotation error weighs as much as this many metres of position error.
        private const float RotationWeight = 0.2f;
        private const float Nudge = 1e-3f;
        private const float Damping = 0.01f;
        private const float MaxStep = 0.25f;

        private readonly IRobotModel model;
        private readonly Transform endEffector;
        private readonly string[] joints;
        private readonly string[] one = new string[1];
        private readonly double[] oneValue = new double[1];
        private readonly double[] q;
        private readonly double[] step;
        private readonly double[,] jacobian;
        private readonly double[,] normal = new double[6, 7];
        private readonly double[] error = new double[6];
        private readonly double[] nudged = new double[6];

        /// <summary>The most steps one solve takes. A solve that starts close needs two or three.</summary>
        public int MaxIterations { get; set; } = DefaultIterations;
        public const int DefaultIterations = 30;
        public IReadOnlyList<string> Joints => joints;

        /// <param name="armJoints">The joints the solver may move, by the names the model knows them by.</param>
        public ToolPoseSolver(IRobotModel model, IReadOnlyList<string> armJoints)
        {
            this.model = model ?? throw new ArgumentNullException(nameof(model));
            endEffector = model.EndEffector;
            joints = new string[armJoints.Count];
            for (int j = 0; j < joints.Length; j++) joints[j] = armJoints[j];
            q = new double[joints.Length];
            step = new double[joints.Length];
            jacobian = new double[6, joints.Length];
        }

        /// <summary>
        /// Bring the end-effector link to a world pose, starting from <paramref name="seed"/>
        /// (one value per joint). The joint values it ends at are written to
        /// <paramref name="solution"/>, which may be the seed array.
        /// </summary>
        public Result Solve(IReadOnlyList<double> seed, Pose target, double[] solution)
        {
            for (int j = 0; j < joints.Length; j++) q[j] = seed[j];
            model.ApplyJointState(joints, q);
            ReadBack();

            int iterations = 0;
            Measure(target, error);
            while (iterations < MaxIterations && !Close(error) && endEffector != null && joints.Length > 0)
            {
                iterations++;
                MeasureJacobian(target);
                DampedStep();

                for (int j = 0; j < joints.Length; j++) q[j] += step[j];
                model.ApplyJointState(joints, q);
                ReadBack();   // a joint at its limit stayed there
                Measure(target, error);
            }

            for (int j = 0; j < joints.Length; j++) solution[j] = q[j];
            return new Result(PositionErrorOf(error), RotationErrorOf(error) * Mathf.Rad2Deg, iterations);
        }

        private static float PositionErrorOf(double[] e) => (float)Math.Sqrt(e[0] * e[0] + e[1] * e[1] + e[2] * e[2]);

        private static float RotationErrorOf(double[] e) =>
            (float)Math.Sqrt(e[3] * e[3] + e[4] * e[4] + e[5] * e[5]) / RotationWeight;

        private static bool Close(double[] e) =>
            PositionErrorOf(e) <= PositionTolerance && RotationErrorOf(e) * Mathf.Rad2Deg <= RotationToleranceDegrees;

        // The error as six numbers: the position still to go, and the rotation still to go as
        // an axis scaled by its angle and by the weight that makes it comparable to metres.
        private void Measure(Pose target, double[] into)
        {
            if (endEffector == null)
            {
                Array.Clear(into, 0, 6);
                return;
            }

            Vector3 position = target.position - endEffector.position;
            Quaternion turn = target.rotation * Quaternion.Inverse(endEffector.rotation);
            if (turn.w < 0f) turn = new Quaternion(-turn.x, -turn.y, -turn.z, -turn.w);
            var axis = new Vector3(turn.x, turn.y, turn.z);
            float sine = axis.magnitude;
            Vector3 rotation = sine > 1e-7f
                ? axis / sine * (2f * Mathf.Atan2(sine, turn.w) * RotationWeight)
                : Vector3.zero;

            into[0] = position.x; into[1] = position.y; into[2] = position.z;
            into[3] = rotation.x; into[4] = rotation.y; into[5] = rotation.z;
        }

        // Column j: how much of the error one radian of joint j takes away.
        private void MeasureJacobian(Pose target)
        {
            for (int j = 0; j < joints.Length; j++)
            {
                one[0] = joints[j];
                oneValue[0] = q[j] + Nudge;
                model.ApplyJointState(one, oneValue);
                double moved = model.TryGetJointAngle(joints[j], out float at) ? at - q[j] : Nudge;
                if (Math.Abs(moved) < Nudge * 0.5)
                {
                    // At its upper limit: nudge the other way.
                    oneValue[0] = q[j] - Nudge;
                    model.ApplyJointState(one, oneValue);
                    moved = model.TryGetJointAngle(joints[j], out at) ? at - q[j] : -Nudge;
                }

                Measure(target, nudged);
                for (int r = 0; r < 6; r++)
                    jacobian[r, j] = Math.Abs(moved) > 1e-9 ? (error[r] - nudged[r]) / moved : 0.0;

                oneValue[0] = q[j];
                model.ApplyJointState(one, oneValue);
            }
        }

        // step = Jᵀ (J Jᵀ + λ² I)⁻¹ error, shortened when it is long: the measured Jacobian
        // only holds near where it was measured.
        private void DampedStep()
        {
            int n = joints.Length;
            for (int r = 0; r < 6; r++)
            {
                for (int c = 0; c < 6; c++)
                {
                    double sum = r == c ? Damping * Damping : 0.0;
                    for (int j = 0; j < n; j++) sum += jacobian[r, j] * jacobian[c, j];
                    normal[r, c] = sum;
                }
                normal[r, 6] = error[r];
            }

            for (int pivot = 0; pivot < 6; pivot++)
            {
                int best = pivot;
                for (int r = pivot + 1; r < 6; r++)
                    if (Math.Abs(normal[r, pivot]) > Math.Abs(normal[best, pivot])) best = r;
                if (best != pivot)
                    for (int c = pivot; c < 7; c++)
                        (normal[pivot, c], normal[best, c]) = (normal[best, c], normal[pivot, c]);

                double diagonal = normal[pivot, pivot];
                if (Math.Abs(diagonal) < 1e-12) continue;
                for (int r = 0; r < 6; r++)
                {
                    if (r == pivot) continue;
                    double factor = normal[r, pivot] / diagonal;
                    if (factor == 0.0) continue;
                    for (int c = pivot; c < 7; c++) normal[r, c] -= factor * normal[pivot, c];
                }
            }

            double longest = 0.0;
            for (int j = 0; j < n; j++)
            {
                double sum = 0.0;
                for (int r = 0; r < 6; r++)
                    if (Math.Abs(normal[r, r]) >= 1e-12) sum += jacobian[r, j] * (normal[r, 6] / normal[r, r]);
                step[j] = sum;
                longest = Math.Max(longest, Math.Abs(sum));
            }
            if (longest > MaxStep)
                for (int j = 0; j < n; j++) step[j] *= MaxStep / longest;
        }

        private void ReadBack()
        {
            for (int j = 0; j < joints.Length; j++)
                if (model.TryGetJointAngle(joints[j], out float at)) q[j] = at;
        }
    }
}
