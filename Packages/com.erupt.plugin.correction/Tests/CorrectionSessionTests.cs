using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Erupt.Interaction;
using Erupt.Robot;
using Erupt.Robot.Tests;
using Erupt.Ros.Tests;

namespace Erupt.Plugins.Correction.Tests
{
    /// <summary>One robot's replay and corrections: the player, the tilt-holding solver, live pushes, takes, moved objects, undo.</summary>
    public class CorrectionSessionTests
    {
        private const float Frame = 0.02f;

        private ChainModel model;
        private GameObject frame, cup, vase;
        private RobotRegistry robots;
        private RobotInstance robot;
        private UndoStack undo;
        private CorrectionSession session;
        private Rollout rollout;
        private DateTime clock;
        private readonly List<InteractionRefusal> refusals = new();

        [SetUp]
        public void SetUp()
        {
            model = new ChainModel();
            frame = new GameObject("planning frame");
            frame.transform.SetPositionAndRotation(new Vector3(1f, 0.5f, -2f), Quaternion.Euler(0f, 70f, 0f));
            model.Root.SetParent(frame.transform, false);
            cup = new GameObject(TestRollouts.Cup);
            vase = new GameObject(TestRollouts.Vase);

            robots = FakeRobots.Single(new FakeRosBus(), model);
            robot = robots.All[0];
            robot.SetPlanningFrame(frame.transform);
            undo = new UndoStack();
            rollout = TestRollouts.For(model, frame.transform);

            clock = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);
            session = new CorrectionSession(robot, undo) { Clock = () => clock };
            refusals.Clear();
            session.Refused += refusals.Add;
        }

        [TearDown]
        public void TearDown()
        {
            session.Dispose();
            FakeRobots.DestroyAll(robots);
            model.Destroy();
            UnityEngine.Object.DestroyImmediate(cup);
            UnityEngine.Object.DestroyImmediate(vase);
            UnityEngine.Object.DestroyImmediate(frame);
        }

        private GameObject Find(string id) => id == TestRollouts.Cup ? cup : id == TestRollouts.Vase ? vase : null;

        private void Load() => Assert.IsTrue(session.Load(rollout, 0, Find), refusals.Count > 0 ? refusals[0].Reason : "");

        private Pose ToolNow() =>
            Poses.Compose(Poses.LocalTo(frame.transform, model.EndEffector), session.Tracks.ToolInEndEffector);

        private static readonly Vector3 PushLocal = new(0.05f, 0.03f, -0.04f);

        // Frames of the app: the replay advances, then the push is carried on.
        private void Run(float seconds)
        {
            for (int i = 0; i < Mathf.RoundToInt(seconds / Frame); i++)
            {
                session.Player.Tick(Frame);
                session.StepLivePush();
                clock = clock.AddSeconds(Frame);
            }
        }

        // The user takes hold at a step, holds the tool off its path for a while, lets go, and
        // the replay runs until the arm is back.
        private void PushFrom(int step, Vector3 local, float holdSeconds = 0.5f)
        {
            session.Player.SeekStep(step);
            Assert.IsTrue(session.BeginPush());
            session.UpdatePush(frame.transform.TransformVector(local));
            Run(holdSeconds);
            session.EndPush();
            Run(session.RecoverySeconds + 0.2f);
            Assert.IsFalse(session.HasLivePush);
        }

        // --- the player ----------------------------------------------------------------

        [Test]
        public void Loading_ShowsTheStartOfTheRollout_Paused()
        {
            Load();

            Assert.IsTrue(session.HasRollout);
            Assert.IsFalse(session.Player.IsPlaying);
            Assert.AreEqual(0f, session.Player.Time);
            Assert.That(Vector3.Distance(ToolNow().position, session.Tracks.PlannedTool[0].position), Is.LessThan(1e-4f));
            Assert.That(model.ControlTakenCount, Is.GreaterThan(0), "a mirror of the real robot has to let go");
        }

        [Test]
        public void Seeking_PutsTheJointsBetweenTwoSteps()
        {
            Load();

            session.Player.Seek((10 + 0.5f) / TestRollouts.Rate);

            model.TryGetJointAngle("j1", out float j1);
            float expected = (float)(TestRollouts.JointsAt(10)[0] + TestRollouts.JointsAt(11)[0]) / 2f;
            Assert.AreEqual(expected, j1, 1e-5f);
            Assert.IsFalse(session.Player.IsPlaying);
        }

        [Test]
        public void TheObjects_GoWhereTheRolloutHasThem_InThePlanningFrame()
        {
            Load();

            session.Player.SeekStep(40);

            Pose expected = Poses.ToWorld(frame.transform, session.Tracks.Objects[0].Planned[40]);
            Assert.That(Vector3.Distance(cup.transform.position, expected.position), Is.LessThan(1e-5f));
            Assert.That(Quaternion.Angle(cup.transform.rotation, expected.rotation), Is.LessThan(0.01f));
            // The cup is in the tool's hand at that step.
            Pose tool = Poses.ToWorld(frame.transform, session.Tracks.PlannedTool[40]);
            Assert.That(Vector3.Distance(cup.transform.position, tool.position), Is.LessThan(0.08f));
        }

        [Test]
        public void Playing_RunsToTheEnd_AndStops()
        {
            Load();

            session.Player.Play();
            Assert.IsTrue(session.Player.IsPlaying);
            session.Player.Tick(1f);
            Assert.AreEqual(1f, session.Player.Time, 1e-5f);
            session.Player.Tick(10f);

            Assert.IsFalse(session.Player.IsPlaying);
            Assert.AreEqual(session.Tracks.Duration, session.Player.Time, 1e-5f);

            session.Player.Play();
            Assert.AreEqual(0f, session.Player.Time, "playing from the end starts over");
        }

        [Test]
        public void TheReplayPauses_WhenSomethingElseTakesTheRobot()
        {
            Load();
            session.Player.Play();

            model.BeginInteraction();   // the user grabs a link of the arm

            Assert.IsFalse(session.Player.IsPlaying);
        }

        // --- the solver ----------------------------------------------------------------

        [Test]
        public void TheSolver_ReachesAPosition_WithTheRotationHeld()
        {
            Load();
            session.Player.SeekStep(40);
            Pose start = new Pose(model.EndEffector.position, model.EndEffector.rotation);
            var solver = new ToolPoseSolver(model, model.JointNames);
            var joints = TestRollouts.JointsAt(40);

            // A move well inside the arm's reach, given in the arm's own frame.
            var target = new Pose(start.position + frame.transform.TransformVector(new Vector3(0.06f, -0.05f, 0.04f)), start.rotation);
            ToolPoseSolver.Result result = solver.Solve(joints, target, joints);
            Assert.That(result.Iterations, Is.LessThanOrEqualTo(6), "a nearby pose takes a few steps");

            Assert.IsTrue(result.Reached(ToolPoseSolver.PositionTolerance, ToolPoseSolver.RotationToleranceDegrees),
                $"off by {result.PositionError} m and {result.RotationErrorDegrees} degrees after {result.Iterations} iterations");
            Assert.That(Vector3.Distance(model.EndEffector.position, target.position), Is.LessThan(0.001f));
            Assert.That(Quaternion.Angle(model.EndEffector.rotation, start.rotation), Is.LessThan(0.3f));
        }

        [Test]
        public void TheSolver_StaysInsideTheJointLimits_AndSaysHowFarItFellShort()
        {
            Load();
            session.Player.SeekStep(40);
            var solver = new ToolPoseSolver(model, model.JointNames);
            var joints = TestRollouts.JointsAt(40);

            // Far beyond the arm's length.
            var target = new Pose(model.EndEffector.position + Vector3.up * 3f, model.EndEffector.rotation);
            ToolPoseSolver.Result result = solver.Solve(joints, target, joints);

            Assert.That(result.PositionError, Is.GreaterThan(1f));
            foreach (double joint in joints) Assert.That(Mathf.Abs((float)joint), Is.LessThanOrEqualTo(ChainModel.Limit + 1e-4f));
        }

        // --- pushes --------------------------------------------------------------------

        [Test]
        public void TakingHold_StartsAPausedReplay_AndMovesNothing()
        {
            Load();
            session.Player.SeekStep(20);

            Assert.IsTrue(session.BeginPush());

            Assert.IsTrue(session.Player.IsPlaying);
            Assert.IsTrue(session.IsPushing);
            Run(0.3f);
            Assert.That(session.Player.Time, Is.EqualTo(1.3f).Within(1e-3f), "the replay goes on under the hand");
            Assert.That(Vector3.Distance(ToolNow().position, session.Player.ToolPose().position), Is.LessThan(1e-4f),
                "a hand that has not moved holds nothing off the path");
            CollectionAssert.AreEqual(session.Tracks.PlannedJoints, session.Tracks.CorrectedJoints);
        }

        [Test]
        public void WhileHeld_TheToolIsOffItsPath_ByHowFarTheHandMoved_WithItsTiltHeld()
        {
            Load();
            session.Player.SeekStep(20);
            session.BeginPush();
            session.UpdatePush(frame.transform.TransformVector(PushLocal));

            Run(0.5f);

            RolloutTracks tracks = session.Tracks;
            Assert.IsTrue(session.IsPushing);
            // The robot is where the path has it now, plus the push.
            Pose path = Poses.Lerp(tracks.PlannedTool[30], tracks.PlannedTool[31], session.Player.Time * TestRollouts.Rate - 30f);
            Assert.That(Vector3.Distance(ToolNow().position, path.position + PushLocal), Is.LessThan(0.002f));
            Assert.That(Quaternion.Angle(ToolNow().rotation, path.rotation), Is.LessThan(0.5f));
            // And every step the replay has passed is kept that way.
            for (int step = 22; step <= 29; step++)
            {
                Assert.That(Vector3.Distance(tracks.CorrectedTool[step].position, tracks.PlannedTool[step].position + PushLocal),
                    Is.LessThan(0.0015f), $"position at step {step}");
                Assert.That(Quaternion.Angle(tracks.CorrectedTool[step].rotation, tracks.PlannedTool[step].rotation), Is.LessThan(0.5f), $"tilt at step {step}");
            }
            Assert.AreEqual(tracks.PlannedTool[20], tracks.CorrectedTool[20], "what had played before the hold is as it was");
        }

        [Test]
        public void AfterLettingGo_TheArmEasesBackToItsPath_AndThePushIsKept()
        {
            Load();

            PushFrom(20, PushLocal);

            RolloutTracks tracks = session.Tracks;
            Assert.AreEqual(1, session.Pushes.Count);
            Push push = session.Pushes[0];
            Assert.AreEqual(21, push.Step);
            Assert.AreEqual(30, push.ReleaseStep);
            Assert.AreEqual(49, push.LastStep, "a second after letting go");
            Assert.That(Vector3.Distance(push.Displacement, PushLocal), Is.LessThan(1e-4f));
            Assert.AreEqual(CorrectionSession.DefaultRecoverySeconds, push.RecoverySeconds);

            float released = tracks.TimeOf(push.ReleaseStep);
            for (int step = 0; step < tracks.Steps; step++)
            {
                float share = step < 21 ? 0f : step <= 30 ? 1f : PathDeformation.Remaining(tracks.TimeOf(step) - released, 1f);
                Vector3 wanted = tracks.PlannedTool[step].position + share * PushLocal;
                Assert.That(Vector3.Distance(tracks.CorrectedTool[step].position, wanted), Is.LessThan(0.0015f), $"position at step {step}");
                Assert.That(Quaternion.Angle(tracks.CorrectedTool[step].rotation, tracks.PlannedTool[step].rotation), Is.LessThan(0.5f), $"tilt at step {step}");
            }
            // Outside the push nothing changed at all, and the finger never does.
            for (int step = 0; step < tracks.Steps; step++)
                for (int j = 0; j < tracks.JointCount; j++)
                    if (step < 21 || step > 49 || j == 7)
                        Assert.AreEqual(tracks.PlannedJoints[step * 8 + j], tracks.CorrectedJoints[step * 8 + j], $"joint {j} at step {step}");
            Assert.IsTrue(session.Player.IsPlaying, "the replay went on through all of it");
        }

        [Test]
        public void ACarriedObject_GoesWithThePush_AndAnObjectLeftAlone_Stays()
        {
            Load();
            session.Player.SeekStep(30);   // the cup is in the hand from step 20 to 60
            session.BeginPush();
            session.UpdatePush(frame.transform.TransformVector(PushLocal));
            Run(0.25f);

            Pose shown = Poses.LocalTo(frame.transform, cup.transform);
            Pose path = session.Tracks.Objects[0].Planned[35];
            Assert.That(Vector3.Distance(shown.position, path.position + PushLocal), Is.LessThan(0.003f), "the cup is shown with the hand");

            session.EndPush();
            Run(1.2f);

            RolloutTracks tracks = session.Tracks;
            ObjectTrack cupTrack = tracks.Objects[0], vaseTrack = tracks.Objects[1];
            for (int step = 0; step < tracks.Steps; step++)
            {
                Vector3 toolMoved = tracks.CorrectedTool[step].position - tracks.PlannedTool[step].position;
                Vector3 cupMoved = cupTrack.Corrected[step].position - cupTrack.Planned[step].position;
                Assert.That(Vector3.Distance(cupMoved, toolMoved), Is.LessThan(0.001f), $"cup at step {step}");
                Assert.AreEqual(vaseTrack.Planned[step], vaseTrack.Corrected[step], $"vase at step {step}");
            }
        }

        [Test]
        public void PausingDuringAPush_EndsItThere_AndTheWayBackIsWorkedOutAtOnce()
        {
            Load();
            session.Player.SeekStep(20);
            session.BeginPush();
            session.UpdatePush(frame.transform.TransformVector(PushLocal));
            Run(0.5f);

            session.Player.Pause();
            session.StepLivePush();

            Assert.IsFalse(session.HasLivePush);
            Assert.AreEqual(1, session.Pushes.Count);
            RolloutTracks tracks = session.Tracks;
            Assert.AreEqual(30, session.Pushes[0].ReleaseStep);
            // No jump where the replay stopped: the steps that were not played ease back too.
            for (int step = 31; step < tracks.Steps; step++)
            {
                Vector3 wanted = tracks.PlannedTool[step].position + PathDeformation.Remaining(tracks.TimeOf(step) - 1.5f, 1f) * PushLocal;
                Assert.That(Vector3.Distance(tracks.CorrectedTool[step].position, wanted), Is.LessThan(0.0015f), $"step {step}");
            }
            Assert.That(Vector3.Distance(ToolNow().position, tracks.CorrectedTool[30].position), Is.LessThan(1e-4f), "the arm stands on the corrected path");
        }

        [Test]
        public void TheEndOfTheRollout_EndsAPush()
        {
            Load();
            session.Player.SeekStep(72);
            session.BeginPush();
            session.UpdatePush(frame.transform.TransformVector(PushLocal));

            Run(1f);   // the rollout ends 0.4 s in

            Assert.IsFalse(session.Player.IsPlaying);
            Assert.IsFalse(session.HasLivePush);
            Assert.AreEqual(1, session.Pushes.Count);
            Assert.AreEqual(80, session.Pushes[0].LastStep);
            RolloutTracks tracks = session.Tracks;
            Assert.That(Vector3.Distance(tracks.CorrectedTool[80].position, tracks.PlannedTool[80].position + PushLocal), Is.LessThan(0.0015f));
        }

        [Test]
        public void AtTheEndOfTheRollout_ThereIsNothingToPush_AndTheUserIsTold()
        {
            Load();
            session.Player.Seek(session.Tracks.Duration);

            Assert.IsFalse(session.BeginPush());

            Assert.IsFalse(session.Player.IsPlaying);
            Assert.AreEqual(1, refusals.Count);
            StringAssert.Contains("at its end", refusals[0].Reason);
        }

        [Test]
        public void APushTakenUpAgain_WhileTheArmEasesBack_IsOnePush_AndGoesOnFromWhereTheArmIs()
        {
            Load();
            session.Player.SeekStep(20);
            session.BeginPush();
            session.UpdatePush(frame.transform.TransformVector(PushLocal));
            Run(0.5f);
            session.EndPush();
            Run(0.5f);   // half way back
            Vector3 halfWay = ToolNow().position - session.Tracks.PlannedTool[40].position;
            Assert.That(halfWay.magnitude, Is.EqualTo(PushLocal.magnitude * 0.5f).Within(0.004f));

            Assert.IsTrue(session.BeginPush());   // no jump: the hand has not moved yet
            Run(0.25f);
            Assert.That(Vector3.Distance(session.Tracks.CorrectedTool[44].position - session.Tracks.PlannedTool[44].position, halfWay),
                Is.LessThan(0.003f));
            session.EndPush();
            Run(1.2f);

            Assert.AreEqual(1, session.Pushes.Count);
            Assert.AreEqual(1, undoCount());

            int undoCount()
            {
                int count = 0;
                while (undo.Undo()) count++;
                return count;
            }
        }

        [Test]
        public void ATouch_IsNotAPush()
        {
            Load();
            session.Player.SeekStep(20);

            session.BeginPush();
            session.UpdatePush(new Vector3(0.002f, 0f, 0f));
            Run(0.3f);
            session.EndPush();
            Run(1.2f);

            Assert.IsFalse(session.HasLivePush);
            Assert.AreEqual(0, session.Pushes.Count);
            Assert.IsFalse(session.HasCorrection);
            Assert.IsFalse(undo.CanUndo);
            CollectionAssert.AreEqual(session.Tracks.PlannedJoints, session.Tracks.CorrectedJoints);
            CollectionAssert.AreEqual(session.Tracks.PlannedTool, session.Tracks.CorrectedTool);
        }

        [Test]
        public void APush_CanBeUndone_AndRedone()
        {
            Load();
            PushFrom(20, PushLocal);
            Vector3 pushed = session.Tracks.CorrectedTool[28].position;

            Assert.AreEqual("Push Path", undo.NextUndoLabel);
            Assert.IsTrue(undo.Undo());
            Assert.AreEqual(0, session.Pushes.Count);
            CollectionAssert.AreEqual(session.Tracks.PlannedJoints, session.Tracks.CorrectedJoints);
            CollectionAssert.AreEqual(session.Tracks.PlannedTool, session.Tracks.CorrectedTool);
            CollectionAssert.AreEqual(session.Tracks.Objects[0].Planned, session.Tracks.Objects[0].Corrected);

            Assert.IsTrue(undo.Redo());
            Assert.AreEqual(1, session.Pushes.Count);
            Assert.AreEqual(pushed, session.Tracks.CorrectedTool[28].position);
        }

        [Test]
        public void APushOnALaterPlayThrough_AddsToTheOneBefore()
        {
            Load();
            PushFrom(20, PushLocal);
            Vector3 afterFirst = session.Tracks.CorrectedTool[28].position;
            var second = new Vector3(0f, 0.04f, 0f);

            PushFrom(24, second, holdSeconds: 0.3f);

            Assert.AreEqual(2, session.Pushes.Count);
            Assert.That(Vector3.Distance(session.Tracks.CorrectedTool[28].position, afterFirst + second), Is.LessThan(0.002f));
        }

        [Test]
        public void Reset_GoesBackToTheRecording_AndAnUndoFromBeforeItChangesNothing()
        {
            Load();
            PushFrom(20, PushLocal);

            session.Reset();

            Assert.IsFalse(session.HasCorrection);
            Assert.AreEqual(0, session.Takes.Count);
            CollectionAssert.AreEqual(session.Tracks.PlannedJoints, session.Tracks.CorrectedJoints);
            undo.Undo();
            undo.Redo();
            CollectionAssert.AreEqual(session.Tracks.PlannedJoints, session.Tracks.CorrectedJoints);
            Assert.AreEqual(0, session.Pushes.Count);
        }

        [Test]
        public void Reset_WhileAPushIsHeld_DropsThePush()
        {
            Load();
            session.Player.SeekStep(20);
            session.BeginPush();
            session.UpdatePush(frame.transform.TransformVector(PushLocal));
            Run(0.3f);

            session.Reset();
            session.EndPush();
            Run(0.2f);

            Assert.IsFalse(session.HasLivePush);
            Assert.AreEqual(0, session.Pushes.Count);
            CollectionAssert.AreEqual(session.Tracks.PlannedTool, session.Tracks.CorrectedTool);
        }

        // --- adjusting while paused ----------------------------------------------------

        [Test]
        public void Adjusting_MovesTheToolWhereItStands_AndTheReplayStaysStill()
        {
            Load();
            session.Player.SeekStep(40);

            Assert.IsTrue(session.BeginAdjust());
            session.UpdateAdjust(frame.transform.TransformVector(PushLocal), Quaternion.identity);

            Assert.IsTrue(session.IsAdjusting);
            Assert.IsFalse(session.Player.IsPlaying);
            Assert.AreEqual(40, session.Player.Step);
            Pose path = session.Tracks.PlannedTool[40];
            Assert.That(Vector3.Distance(ToolNow().position, path.position + PushLocal), Is.LessThan(0.002f));
            Assert.That(Quaternion.Angle(ToolNow().rotation, path.rotation), Is.LessThan(0.5f));
            // The cup in the hand comes along.
            Pose cupNow = Poses.LocalTo(frame.transform, cup.transform);
            Assert.That(Vector3.Distance(cupNow.position, session.Tracks.Objects[0].Planned[40].position + PushLocal), Is.LessThan(0.003f));
        }

        [Test]
        public void AnAdjustment_BlendsIntoThePathBefore_AndOutOfItAfter()
        {
            Load();
            session.Player.SeekStep(40);
            session.BeginAdjust();
            session.UpdateAdjust(frame.transform.TransformVector(PushLocal), Quaternion.identity);

            session.EndAdjust();

            RolloutTracks tracks = session.Tracks;
            Assert.IsFalse(session.IsAdjusting);
            Assert.AreEqual(1, session.Adjustments.Count);
            Assert.AreEqual(40, session.Adjustments[0].Step);
            Assert.AreEqual(1f, session.Adjustments[0].BlendSeconds);
            Assert.AreEqual(clock, session.Adjustments[0].MadeAt);
            Assert.IsTrue(session.HasCorrection);
            for (int step = 0; step < tracks.Steps; step++)
            {
                float share = PathDeformation.Remaining(Mathf.Abs(step - 40) / TestRollouts.Rate, 1f);
                Assert.That(Vector3.Distance(tracks.CorrectedTool[step].position, tracks.PlannedTool[step].position + share * PushLocal),
                    Is.LessThan(0.0015f), $"position at step {step}");
                Assert.That(Quaternion.Angle(tracks.CorrectedTool[step].rotation, tracks.PlannedTool[step].rotation), Is.LessThan(0.5f), $"tilt at step {step}");
            }
            for (int step = 0; step < tracks.Steps; step++)
                if (Mathf.Abs(step - 40) >= 20)
                    for (int j = 0; j < tracks.JointCount; j++)
                        Assert.AreEqual(tracks.PlannedJoints[step * 8 + j], tracks.CorrectedJoints[step * 8 + j], $"joint {j} at step {step}");
            Assert.IsFalse(session.Player.IsPlaying);
            Assert.That(Vector3.Distance(ToolNow().position, tracks.CorrectedTool[40].position), Is.LessThan(1e-4f), "the arm stands in the adjusted pose");
        }

        [Test]
        public void TurningTheTool_TiltsItAboutItsToolPoint_AndWhatItCarriesTurnsWithIt()
        {
            Load();
            session.Player.SeekStep(40);
            RolloutTracks tracks = session.Tracks;
            Pose cupInTool = Poses.Relative(tracks.PlannedTool[40], tracks.Objects[0].Planned[40]);
            Quaternion worldTurn = Quaternion.AngleAxis(24f, frame.transform.right);

            session.BeginAdjust();
            session.UpdateAdjust(Vector3.zero, worldTurn);
            session.EndAdjust();

            Assert.AreEqual(1, session.Adjustments.Count);
            Assert.AreEqual(24f, Quaternion.Angle(Quaternion.identity, session.Adjustments[0].Rotation), 0.01f);
            // At the step itself: turned by all of it about the frame's x, and not moved.
            Quaternion turned = Quaternion.AngleAxis(24f, Vector3.right) * tracks.PlannedTool[40].rotation;
            Assert.That(Quaternion.Angle(tracks.CorrectedTool[40].rotation, turned), Is.LessThan(0.5f));
            Assert.That(Vector3.Distance(tracks.CorrectedTool[40].position, tracks.PlannedTool[40].position), Is.LessThan(0.0015f));
            // Half a second either side: half of it. A second away: none.
            Assert.AreEqual(12f, Quaternion.Angle(tracks.CorrectedTool[30].rotation, tracks.PlannedTool[30].rotation), 0.6f);
            Assert.AreEqual(12f, Quaternion.Angle(tracks.CorrectedTool[50].rotation, tracks.PlannedTool[50].rotation), 0.6f);
            Assert.AreEqual(tracks.PlannedTool[20], tracks.CorrectedTool[20]);
            Assert.AreEqual(tracks.PlannedTool[60], tracks.CorrectedTool[60]);
            for (int step = 21; step < 60; step++)
                Assert.That(Vector3.Distance(tracks.CorrectedTool[step].position, tracks.PlannedTool[step].position), Is.LessThan(0.0015f), $"step {step}");
            // The cup keeps its place in the hand, so it tilts with it.
            Pose cupAfter = Poses.Relative(tracks.CorrectedTool[40], tracks.Objects[0].Corrected[40]);
            Assert.That(Vector3.Distance(cupAfter.position, cupInTool.position), Is.LessThan(1e-4f));
            Assert.That(Quaternion.Angle(cupAfter.rotation, cupInTool.rotation), Is.LessThan(0.05f));
            Assert.AreEqual(24f, Quaternion.Angle(tracks.Objects[0].Corrected[40].rotation, tracks.Objects[0].Planned[40].rotation), 0.6f);
        }

        [Test]
        public void ATouchWhilePaused_IsNotAnAdjustment()
        {
            Load();
            session.Player.SeekStep(40);

            session.BeginAdjust();
            session.UpdateAdjust(new Vector3(0.002f, 0f, 0f), Quaternion.AngleAxis(0.4f, Vector3.up));
            session.EndAdjust();

            Assert.AreEqual(0, session.Adjustments.Count);
            Assert.IsFalse(session.HasCorrection);
            Assert.IsFalse(undo.CanUndo);
            CollectionAssert.AreEqual(session.Tracks.PlannedTool, session.Tracks.CorrectedTool);
            Assert.That(Vector3.Distance(ToolNow().position, session.Tracks.PlannedTool[40].position), Is.LessThan(1e-4f), "the arm is back on the path");
        }

        [Test]
        public void AnAdjustment_CanBeUndone_AndRedone()
        {
            Load();
            session.Player.SeekStep(40);
            session.BeginAdjust();
            session.UpdateAdjust(frame.transform.TransformVector(PushLocal), Quaternion.AngleAxis(15f, Vector3.up));
            session.EndAdjust();
            Pose adjusted = session.Tracks.CorrectedTool[40];

            Assert.AreEqual("Adjust Pose", undo.NextUndoLabel);
            Assert.IsTrue(undo.Undo());
            Assert.AreEqual(0, session.Adjustments.Count);
            CollectionAssert.AreEqual(session.Tracks.PlannedJoints, session.Tracks.CorrectedJoints);
            CollectionAssert.AreEqual(session.Tracks.PlannedTool, session.Tracks.CorrectedTool);
            CollectionAssert.AreEqual(session.Tracks.Objects[0].Planned, session.Tracks.Objects[0].Corrected);

            Assert.IsTrue(undo.Redo());
            Assert.AreEqual(1, session.Adjustments.Count);
            Assert.AreEqual(adjusted, session.Tracks.CorrectedTool[40]);
        }

        [Test]
        public void AnAdjustmentNearTheStart_StaysInsideTheRollout_AndASecondOneBuildsOnIt()
        {
            Load();
            session.Player.SeekStep(5);
            session.BeginAdjust();
            session.UpdateAdjust(frame.transform.TransformVector(PushLocal), Quaternion.identity);
            session.EndAdjust();
            RolloutTracks tracks = session.Tracks;
            Vector3 first = tracks.CorrectedTool[5].position;
            Assert.That(Vector3.Distance(tracks.CorrectedTool[0].position,
                tracks.PlannedTool[0].position + PathDeformation.Remaining(0.25f, 1f) * PushLocal), Is.LessThan(0.0015f));

            session.BeginAdjust();
            session.UpdateAdjust(frame.transform.TransformVector(new Vector3(0f, 0.03f, 0f)), Quaternion.identity);
            session.EndAdjust();

            Assert.AreEqual(2, session.Adjustments.Count);
            Assert.That(Vector3.Distance(tracks.CorrectedTool[5].position, first + new Vector3(0f, 0.03f, 0f)), Is.LessThan(0.002f));
        }

        [Test]
        public void WhileTheToolIsBeingAdjusted_WhatItCarries_IsNotTakenForAnObjectTheUserMoved()
        {
            Load();
            session.Player.SeekStep(40);
            session.BeginAdjust();
            session.UpdateAdjust(frame.transform.TransformVector(PushLocal), Quaternion.identity);
            Vector3 held = cup.transform.position;

            session.ObserveObjects(0f);
            session.ObserveObjects(1f);

            Assert.AreEqual(0, refusals.Count);
            Assert.AreEqual(held, cup.transform.position);
            Assert.IsFalse(session.BeginPush(), "no push in the middle of an adjustment");
        }

        [Test]
        public void StartingToAdjust_StopsAReplayThatPlays()
        {
            Load();
            session.Player.Play();
            Run(0.52f);

            Assert.IsTrue(session.BeginAdjust());

            Assert.IsFalse(session.Player.IsPlaying);
            Assert.AreEqual(10, session.Player.Step);
            Assert.AreEqual(10f / TestRollouts.Rate, session.Player.Time, 1e-5f, "at the nearest step exactly");
        }

        // --- takes ---------------------------------------------------------------------

        [Test]
        public void EveryPlayThrough_IsATake_WithWhenItStartedAndWhatItCovered()
        {
            Load();
            DateTime first = clock;

            session.Player.Play();
            Run(1f);
            session.Player.Pause();
            clock = clock.AddSeconds(30);
            DateTime second = clock;
            session.Player.Seek(2f);
            session.Player.Play();
            Run(0.5f);

            Assert.AreEqual(2, session.Takes.Count);
            Assert.AreEqual(first, session.Takes[0].StartedAt);
            Assert.AreEqual(0f, session.Takes[0].FromTime);
            Assert.AreEqual(1f, session.Takes[0].ToTime, 1e-3f);
            Assert.AreEqual(second, session.Takes[1].StartedAt);
            Assert.AreEqual(2f, session.Takes[1].FromTime, 1e-4f);

            session.Player.Tick(10f);   // to the end
            Assert.AreEqual(session.Tracks.Duration, session.Takes[1].ToTime, 1e-4f);
        }

        [Test]
        public void TakingHoldOfTheRobot_DoesNotSplitATake()
        {
            Load();
            session.Player.Play();
            Run(1f);

            model.BeginInteraction();   // the grab stops the replay…
            Assert.IsFalse(session.Player.IsPlaying);
            session.BeginPush();        // …and the push starts it again in the same frame
            Run(0.5f);

            Assert.AreEqual(1, session.Takes.Count);
            Assert.AreEqual(0f, session.Takes[0].FromTime);
        }

        // --- moved objects -------------------------------------------------------------

        [Test]
        public void AnObjectTheRobotLeavesAlone_StaysWhereTheUserPutsIt()
        {
            Load();
            session.Player.SeekStep(10);
            Vector3 put = vase.transform.position + new Vector3(0.1f, 0f, 0.05f);

            vase.transform.position = put;
            session.ObserveObjects(0f);
            Assert.AreEqual(0, session.MovedObjectCount, "it has to rest for a moment first");
            session.ObserveObjects(0.5f);

            Assert.AreEqual(1, session.MovedObjectCount);
            Assert.IsTrue(session.HasCorrection);
            session.Player.SeekStep(70);
            Assert.That(Vector3.Distance(vase.transform.position, put), Is.LessThan(1e-5f), "it stays there through the replay");
            Assert.AreEqual(0, refusals.Count);
        }

        [Test]
        public void AnObjectPutBack_IsNoLongerMoved()
        {
            Load();
            Vector3 original = vase.transform.position;
            vase.transform.position = original + Vector3.right * 0.1f;
            session.ObserveObjects(0f);
            session.ObserveObjects(0.5f);

            vase.transform.position = original + Vector3.right * 0.0005f;   // back, near enough
            session.ObserveObjects(1f);
            session.ObserveObjects(1.5f);

            Assert.AreEqual(0, session.MovedObjectCount);
            Assert.IsFalse(session.HasCorrection);
        }

        [Test]
        public void AnObjectTheRobotMoves_GoesBack_WithTheReason()
        {
            Load();
            session.Player.SeekStep(10);
            Vector3 original = cup.transform.position;

            cup.transform.position = original + Vector3.right * 0.1f;
            session.ObserveObjects(0f);
            session.ObserveObjects(0.5f);

            Assert.That(Vector3.Distance(cup.transform.position, original), Is.LessThan(1e-5f));
            Assert.AreEqual(0, session.MovedObjectCount);
            Assert.AreEqual(1, refusals.Count);
            StringAssert.Contains("The robot moves cup in this rollout", refusals[0].Reason);
            Assert.AreSame(cup.transform, refusals[0].Subject);
        }

        [Test]
        public void TakingAnObject_StopsAPlayingReplay_AndTheObjectStaysWhereItIsPut()
        {
            Load();
            session.Player.Play();
            session.Player.Tick(0.5f);
            Assert.IsFalse(session.PauseIfAnObjectIsTaken(), "nobody touched anything");
            Assert.IsTrue(session.Player.IsPlaying);

            Vector3 put = vase.transform.position + Vector3.right * 0.1f;
            vase.transform.position = put;

            Assert.IsTrue(session.PauseIfAnObjectIsTaken());
            Assert.IsFalse(session.Player.IsPlaying);
            Assert.AreEqual(0.5f, session.Player.Time, 1e-5f, "it stops where it was");
            session.ObserveObjects(0f);
            session.ObserveObjects(0.5f);
            Assert.AreEqual(1, session.MovedObjectCount);

            session.Player.Play();
            session.Player.Tick(0.5f);
            Assert.IsFalse(session.PauseIfAnObjectIsTaken(), "an object that was moved is where the replay has it now");
            Assert.That(Vector3.Distance(vase.transform.position, put), Is.LessThan(1e-5f));
        }

        [Test]
        public void TakingAnObjectTheRobotMoves_StopsAPlayingReplay_AndItGoesBack()
        {
            Load();
            session.Player.Play();
            session.Player.Tick(0.5f);
            Vector3 original = cup.transform.position;

            cup.transform.position = original + Vector3.right * 0.1f;
            Assert.IsTrue(session.PauseIfAnObjectIsTaken());
            session.ObserveObjects(0f);
            session.ObserveObjects(0.5f);

            Assert.IsFalse(session.Player.IsPlaying);
            Assert.That(Vector3.Distance(cup.transform.position, original), Is.LessThan(1e-5f));
            Assert.AreEqual(1, refusals.Count);
        }

        [Test]
        public void ACarriedObjectThatGoesWithAPush_IsNotTakenForOneTheUserPickedUp()
        {
            Load();
            session.Player.SeekStep(30);
            session.BeginPush();
            session.UpdatePush(frame.transform.TransformVector(PushLocal));
            Run(0.2f);

            Assert.IsFalse(session.PauseIfAnObjectIsTaken());
            Assert.IsTrue(session.Player.IsPlaying);
        }

        [Test]
        public void ObjectsAreNotJudged_WhileTheReplayRuns()
        {
            Load();
            session.Player.Play();

            vase.transform.position += Vector3.right * 0.1f;
            session.ObserveObjects(0f);
            session.ObserveObjects(0.5f);

            Assert.AreEqual(0, session.MovedObjectCount);
        }

        // --- loading and unloading -----------------------------------------------------

        [Test]
        public void ARolloutThatCannotBePlayed_IsRefused_AndTheRobotStaysAsItWas()
        {
            model.ApplyJointState(new[] { "j1", "j2" }, new[] { 0.4, -0.3 });
            rollout.jointNames[0] = "shoulder_of_another_robot";

            Assert.IsFalse(session.Load(rollout, 0, Find));

            Assert.IsFalse(session.HasRollout);
            Assert.AreEqual(1, refusals.Count);
            StringAssert.Contains("shoulder_of_another_robot", refusals[0].Reason);
            model.TryGetJointAngle("j1", out float j1);
            Assert.AreEqual(0.4f, j1, 1e-6f);
        }

        [Test]
        public void AMissingObject_IsReported_AndTheRolloutPlaysWithoutIt()
        {
            Assert.IsTrue(session.Load(rollout, 0, id => id == TestRollouts.Cup ? cup : null));

            Assert.AreEqual(1, refusals.Count);
            StringAssert.Contains(TestRollouts.Vase, refusals[0].Reason);
            session.Player.SeekStep(40);
            Assert.IsTrue(session.HasRollout);
        }

        [Test]
        public void Unloading_PutsTheRobotAndTheObjectsBack()
        {
            model.ApplyJointState(new[] { "j1", "j2" }, new[] { 0.4, -0.3 });
            cup.transform.position = new Vector3(5f, 5f, 5f);
            Load();
            session.Player.SeekStep(40);

            session.Unload();

            Assert.IsFalse(session.HasRollout);
            Assert.AreEqual(-1, session.Index);
            model.TryGetJointAngle("j1", out float j1);
            model.TryGetJointAngle("j2", out float j2);
            Assert.AreEqual(0.4f, j1, 1e-6f);
            Assert.AreEqual(-0.3f, j2, 1e-6f);
            Assert.AreEqual(new Vector3(5f, 5f, 5f), cup.transform.position);
        }
    }
}
