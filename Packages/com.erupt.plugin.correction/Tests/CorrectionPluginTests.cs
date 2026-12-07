using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using RosMessageTypes.Std;
using UnityEngine;
using UnityEngine.TestTools;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.Tests;
using Erupt.Robot;
using Erupt.Robot.Tests;
using Erupt.Ros.Tests;
using Erupt.Ui;

namespace Erupt.Plugins.Correction.Tests
{
    /// <summary>
    /// The plugin in a scene with three robots: which robot a rollout goes to, where a
    /// correction is published and saved, what the saved document holds, and the tab.
    /// </summary>
    public class CorrectionPluginTests
    {
        // The scalar parts of a saved correction; reading them also proves the whole text is JSON.
        [Serializable] private class SavedRollout { public string id, task, prompt, note, source; }
        [Serializable] private class SavedRobot { public string id; public string[] joint_names; }
        [Serializable] private class SavedTake { public string started_at; public float from_time_s, to_time_s; }
        [Serializable]
        private class SavedPush
        {
            public int start_step, release_step, end_step;
            public float start_time_s, release_time_s, end_time_s, recovery_s;
            public float[] peak_displacement_base;
        }
        [Serializable]
        private class SavedAdjustment
        {
            public int step;
            public float time_s, blend_s;
            public string made_at;
            public float[] displacement_base, rotation_base;
        }
        [Serializable] private class SavedMove { public string id, name; public float[] from_pose_base, to_pose_base; }
        [Serializable]
        private class Saved
        {
            public string format, saved_at, conventions;
            public int version, steps;
            public float rate_hz;
            public SavedRollout rollout;
            public SavedRobot robot;
            public SavedTake[] takes;
            public SavedPush[] pushes;
            public SavedAdjustment[] adjustments;
            public SavedMove[] moved_objects;
        }

        private readonly Dictionary<string, ChainModel> models = new();
        private readonly List<InteractionRefusal> refusals = new();
        private GameObject go, routerGo, cup, vase, canvasGo;
        private CorrectionPlugin plugin;
        private FakeRosBus bus;
        private FakeUiHost ui;
        private RobotRegistry robots;
        private EruptContext context;
        private RolloutLibrary library;
        private string folder;

        [SetUp]
        public void SetUp()
        {
            bus = new FakeRosBus();
            models.Clear();
            // Three arms whose joints are prefixed in Unity and plain on their ROS side.
            robots = FakeRobots.Three(bus, id => models[id] = new ChainModel(id + "_"),
                id => FakeRobots.ProfileWithPrefixes(id + "_", ""));
            cup = new GameObject(TestRollouts.Cup);
            vase = new GameObject(TestRollouts.Vase);

            ChainModel left = models["left"];
            library = ScriptableObject.CreateInstance<RolloutLibrary>();
            library.Set(new[]
            {
                TestRollouts.Asset(TestRollouts.For(left, null, localPrefix: "left_", id: "first")),
                TestRollouts.Asset(TestRollouts.For(left, null, localPrefix: "left_", id: "second")),
                new TextAsset("{ this is not a rollout") { name = "broken" }
            });

            // A router with no input source says so; these tests only listen to its refusals.
            LogAssert.Expect(LogType.Error, new Regex("InteractionRouter: no interaction sources found"));
            routerGo = new GameObject("router");
            var router = routerGo.AddComponent<InteractionRouter>();
            refusals.Clear();
            router.Refused += refusals.Add;

            go = new GameObject("CorrectionPlugin");
            plugin = go.AddComponent<CorrectionPlugin>();
            plugin.Library = library;
            folder = Path.Combine(Application.temporaryCachePath, "correction-tests-" + Guid.NewGuid().ToString("N"));
            plugin.SaveFolder = folder;
            ui = new FakeUiHost();
            context = new EruptContext { Ros = bus, Robots = robots, Ui = ui, Undo = new UndoStack(), Router = router };
            ((IEruptPlugin)plugin).OnRegister(context);
        }

        [TearDown]
        public void TearDown()
        {
            ((IEruptPlugin)plugin).OnUnregister(context);
            UnityEngine.Object.DestroyImmediate(go);
            UnityEngine.Object.DestroyImmediate(routerGo);
            if (canvasGo != null) UnityEngine.Object.DestroyImmediate(canvasGo);
            FakeRobots.DestroyAll(robots);
            foreach (ChainModel model in models.Values) model.Destroy();
            UnityEngine.Object.DestroyImmediate(cup);
            UnityEngine.Object.DestroyImmediate(vase);
            UnityEngine.Object.DestroyImmediate(library);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        private RobotInstance Robot(string id) => robots.TryGet(id, out RobotInstance robot) ? robot : null;

        // What the plugin does every frame, without the frames: the replay advances, then a push is carried on.
        private static void Frames(CorrectionSession session, float seconds)
        {
            for (int i = 0; i < Mathf.RoundToInt(seconds / 0.05f); i++)
            {
                session.Player.Tick(0.05f);
                session.StepLivePush();
            }
        }

        // The user takes the end effector as the replay passes step 30, holds it off its path for half a second and lets go.
        private void PushActive(Vector3 displacement)
        {
            CorrectionSession session = plugin.ActiveSession;
            session.Player.SeekStep(30);
            session.Player.Play();
            Vector3 handle = session.Robot.Model.EndEffector.position;
            plugin.TrackPush(session, true, handle);
            plugin.TrackPush(session, true, handle + displacement);
            Frames(session, 0.5f);
            plugin.TrackPush(session, false, Vector3.zero);
            Frames(session, session.RecoverySeconds + 0.1f);
            Assert.IsFalse(session.HasLivePush);
        }

        // --- which robot ---------------------------------------------------------------

        [Test]
        public void EveryRobot_GetsASession_AndItsOwnCorrectionTopic()
        {
            Assert.AreEqual(3, plugin.Sessions.Count);
            CollectionAssert.IsSubsetOf(new[] { "/left/correction", "/right/correction", "/third/correction" }, bus.RegisteredPublishers);
            CollectionAssert.Contains(ui.Tabs, CorrectionPlugin.TabId);
            Assert.AreEqual(3, ui.Widgets.Count(w => w is RolloutPathWidget), "one path per robot");
            Assert.AreEqual(3, ui.Widgets.Count(w => w is TiltRings), "and one set of rings");
        }

        [Test]
        public void ARollout_GoesToTheActiveRobot_AndNoOther()
        {
            robots.SetActive(Robot("right"));
            int leftWrites = models["left"].Writes, thirdWrites = models["third"].Writes;

            Assert.IsTrue(plugin.Load(1));

            Assert.AreEqual("second", plugin.SessionFor(Robot("right")).Tracks.Rollout.id);
            Assert.AreEqual(1, plugin.ActiveSession.Index);
            Assert.IsFalse(plugin.SessionFor(Robot("left")).HasRollout);
            Assert.AreEqual(leftWrites, models["left"].Writes);
            Assert.AreEqual(thirdWrites, models["third"].Writes);
            // The file names the joints as the ROS side does; this robot knows them with its prefix.
            CollectionAssert.Contains(plugin.ActiveSession.Tracks.LocalJointNames, "right_j1");
            Assert.AreEqual(plugin.ActiveSession.Tracks.Duration, plugin.Duration);
        }

        [Test]
        public void NextAndPrevious_StepThroughTheLibrary_AndWrapAround()
        {
            plugin.Load(0);

            plugin.Next();
            Assert.AreEqual(1, plugin.ActiveSession.Index);
            plugin.Previous();
            plugin.Previous();
            // The third file is not a rollout: it is refused and the one before stays.
            Assert.AreEqual(0, plugin.ActiveSession.Index);
            Assert.AreEqual(1, refusals.Count);
            StringAssert.Contains("'broken' cannot be replayed", refusals[0].Reason);
        }

        [UnityTest]
        public IEnumerator TheFirstRollout_IsShownWhenTheSceneStarts()
        {
            // Nothing asked for it: the plugin shows the first rollout by itself, a frame after it registered.
            yield return null;
            yield return null;

            Assert.IsTrue(plugin.ActiveSession.HasRollout);
            Assert.AreEqual("first", plugin.ActiveSession.Tracks.Rollout.id);
            Assert.AreSame(robots.Active, plugin.ActiveSession.Robot);
        }

        // --- pushing and saving --------------------------------------------------------

        [Test]
        public void HoldingTheEndEffector_OfAReplayThatPlays_IsAPush_MeasuredFromWhereItWasTakenHoldOf()
        {
            plugin.Load(0);
            CorrectionSession session = plugin.ActiveSession;
            session.Player.SeekStep(30);
            session.Player.Play();
            Vector3 handle = session.Robot.Model.EndEffector.position + new Vector3(0.003f, 0f, 0f);   // not exactly on the link

            plugin.TrackPush(session, true, handle);
            Assert.IsTrue(session.IsPushing);
            Assert.IsTrue(session.Player.IsPlaying);
            StringAssert.Contains("Pushing", plugin.Status);
            plugin.TrackPush(session, true, handle + new Vector3(0f, 0.06f, 0f));
            Frames(session, 0.5f);
            plugin.TrackPush(session, false, Vector3.zero);
            Assert.IsTrue(session.HasLivePush, "let go of, and easing back");
            Assert.IsFalse(session.IsPushing);
            Frames(session, 1.1f);

            Assert.AreEqual(1, session.Pushes.Count);
            Assert.AreEqual(31, session.Pushes[0].Step);
            Assert.That(Vector3.Distance(session.Pushes[0].Displacement, new Vector3(0f, 0.06f, 0f)), Is.LessThan(1e-4f));
            StringAssert.StartsWith("1 push.", plugin.Status);
        }

        [Test]
        public void DraggingTheEndEffector_OfAReplayThatStandsStill_MovesTheToolInPlace()
        {
            plugin.Load(0);
            CorrectionSession session = plugin.ActiveSession;
            session.Player.SeekStep(40);
            Vector3 handle = session.Robot.Model.EndEffector.position;
            var move = new Vector3(0.05f, 0.03f, -0.04f);   // well inside the arm's reach

            plugin.TrackPush(session, true, handle);
            Assert.IsTrue(session.IsAdjusting);
            Assert.IsFalse(session.Player.IsPlaying, "the replay stays where it was paused");
            StringAssert.Contains("Moving the tool", plugin.Status);
            // A few frames with the hand held there: the arm arrives.
            for (int frame = 0; frame < 4; frame++) plugin.TrackPush(session, true, handle + move);
            Assert.That(Vector3.Distance(session.Robot.Model.EndEffector.position, handle + move), Is.LessThan(0.002f));
            plugin.TrackPush(session, false, Vector3.zero);

            Assert.IsFalse(session.IsAdjusting);
            Assert.IsFalse(session.Player.IsPlaying);
            Assert.AreEqual(0, session.Pushes.Count);
            Assert.AreEqual(1, session.Adjustments.Count);
            Assert.AreEqual(40, session.Adjustments[0].Step);
            Assert.That(Vector3.Distance(session.Adjustments[0].Displacement, move), Is.LessThan(0.002f));
            StringAssert.StartsWith("1 adjustment.", plugin.Status);
        }

        [Test]
        public void AReplayThatTheGrabItselfStopped_IsStillPushed_NotAdjusted()
        {
            plugin.Load(0);
            CorrectionSession session = plugin.ActiveSession;
            session.Player.SeekStep(30);
            session.Player.Play();
            Frames(session, 0.1f);
            Vector3 handle = session.Robot.Model.EndEffector.position;

            // What the app does when the hand closes on the handle of a replay that plays: the
            // frame before, it played; the grab stops it; then the drag is seen.
            typeof(CorrectionPlugin).GetMethod("LateUpdate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(plugin, null);
            session.Robot.Model.BeginInteraction();
            Assert.IsFalse(session.Player.IsPlaying);
            plugin.TrackPush(session, true, handle);

            Assert.IsTrue(session.IsPushing);
            Assert.IsTrue(session.Player.IsPlaying);
            Assert.IsFalse(session.IsAdjusting);
        }

        [Test]
        public void TakingHoldWhileTheReplayPlays_PushesFromWhereItStood_AndTheReplayGoesOn()
        {
            plugin.Load(0);
            CorrectionSession session = plugin.ActiveSession;
            plugin.TogglePlay();
            session.Player.Tick(1.52f);   // between steps 30 and 31
            Vector3 handle = session.Robot.Model.EndEffector.position;

            plugin.TrackPush(session, true, handle);
            plugin.TrackPush(session, true, handle + new Vector3(0f, 0.06f, 0f));
            Frames(session, 0.5f);

            Assert.IsTrue(session.Player.IsPlaying);
            Assert.That(session.Player.Time, Is.EqualTo(2.02f).Within(1e-3f));
            plugin.TrackPush(session, false, Vector3.zero);
            Frames(session, 1.1f);
            Assert.AreEqual(31, session.Pushes[0].Step, "the first step after the hand took hold");
        }

        [Test]
        public void PausingFromTheTab_EndsAPushThere()
        {
            plugin.Load(0);
            CorrectionSession session = plugin.ActiveSession;
            session.Player.SeekStep(30);
            session.Player.Play();
            Vector3 handle = session.Robot.Model.EndEffector.position;
            plugin.TrackPush(session, true, handle);
            plugin.TrackPush(session, true, handle + new Vector3(0f, 0.06f, 0f));
            Frames(session, 0.5f);

            plugin.TogglePlay();

            Assert.IsFalse(session.Player.IsPlaying);
            Assert.IsFalse(session.HasLivePush);
            Assert.AreEqual(1, session.Pushes.Count);
        }

        [Test]
        public void Save_IsRefused_UntilSomethingWasCorrected()
        {
            plugin.Load(0);

            Assert.IsFalse(plugin.Save(robots.Active));

            Assert.AreEqual(1, refusals.Count);
            StringAssert.Contains("Nothing has been corrected yet", refusals[0].Reason);
            Assert.AreEqual(0, bus.CountOn("/left/correction"));
            Assert.IsFalse(Directory.Exists(folder));
        }

        [Test]
        public void Save_PublishesOnTheRobotsBus_AndWritesTheSameTextToAFile()
        {
            robots.SetActive(Robot("right"));
            plugin.Load(0);
            PushActive(new Vector3(0.04f, 0.05f, 0f));

            Assert.IsTrue(plugin.Save(robots.Active));

            Assert.AreEqual(1, bus.CountOn("/right/correction"));
            Assert.AreEqual(0, bus.CountOn("/left/correction") + bus.CountOn("/third/correction") + bus.CountOn("/correction"));
            string published = ((StringMsg)bus.PublishedOn("/right/correction").Single()).data;
            Assert.IsTrue(File.Exists(plugin.LastSavedFile));
            Assert.AreEqual(published, File.ReadAllText(plugin.LastSavedFile));
            StringAssert.StartsWith("first__", Path.GetFileName(plugin.LastSavedFile));
            StringAssert.StartsWith("Saved and published", plugin.Status);
        }

        [Test]
        public void Save_WithoutAConnection_SaysTheCorrectionIsOnThisDeviceOnly()
        {
            plugin.Load(0);
            PushActive(new Vector3(0.04f, 0.05f, 0f));
            bus.HasConnectionError = true;

            Assert.IsTrue(plugin.Save(robots.Active));

            StringAssert.StartsWith("Saved on this device only", plugin.Status);
            Assert.IsTrue(File.Exists(plugin.LastSavedFile));
        }

        [Test]
        public void TheSavedCorrection_HoldsTheRecordedAndTheCorrectedRollout_InTheRecordingsFrame()
        {
            plugin.Load(0);
            CorrectionSession session = plugin.ActiveSession;
            PushActive(new Vector3(0.04f, 0.05f, -0.02f));
            session.Player.Pause();
            vase.transform.position += new Vector3(0.1f, 0f, 0f);
            session.ObserveObjects(0f);
            session.ObserveObjects(1f);
            // And, standing still at 3.1 s, the tool is turned 30 degrees about the frame's x.
            session.BeginAdjust();
            session.UpdateAdjust(Vector3.zero, Quaternion.AngleAxis(30f, Vector3.right));
            session.EndAdjust();

            string json = CorrectionRecord.ToJson(session, new DateTime(2026, 12, 2, 10, 30, 0, DateTimeKind.Utc));
            Saved saved = JsonUtility.FromJson<Saved>(json);

            Assert.AreEqual(CorrectionRecord.Format, saved.format);
            Assert.AreEqual(1, saved.version);
            Assert.AreEqual("2026-12-02T10:30:00Z", saved.saved_at);
            Assert.AreEqual("first", saved.rollout.id);
            Assert.AreEqual("Keep the cup away from the vase.", saved.rollout.note);
            Assert.AreEqual("left", saved.robot.id);
            Assert.AreEqual("j1", saved.robot.joint_names[0], "the ROS side's names, not Unity's");
            Assert.AreEqual(TestRollouts.Steps, saved.steps);
            Assert.AreEqual(TestRollouts.Rate, saved.rate_hz);

            Assert.AreEqual(1, saved.takes.Length);
            Assert.AreEqual(1.5f, saved.takes[0].from_time_s, 1e-4f);
            StringAssert.EndsWith("Z", saved.takes[0].started_at);

            Assert.AreEqual(1, saved.pushes.Length);
            Assert.AreEqual(31, saved.pushes[0].start_step);
            Assert.AreEqual(1.55f, saved.pushes[0].start_time_s, 1e-4f);
            Assert.AreEqual(40, saved.pushes[0].release_step);
            Assert.AreEqual(2f, saved.pushes[0].release_time_s, 1e-4f);
            Assert.AreEqual(59, saved.pushes[0].end_step);
            Assert.AreEqual(CorrectionSession.DefaultRecoverySeconds, saved.pushes[0].recovery_s);
            // Unity's (x, y, z) is the recording's (x, z, y): up is z there.
            Assert.AreEqual(0.04f, saved.pushes[0].peak_displacement_base[0], 0.002f);
            Assert.AreEqual(-0.02f, saved.pushes[0].peak_displacement_base[1], 0.002f);
            Assert.AreEqual(0.05f, saved.pushes[0].peak_displacement_base[2], 0.002f);

            Assert.AreEqual(1, saved.adjustments.Length);
            Assert.AreEqual(62, saved.adjustments[0].step);
            Assert.AreEqual(3.1f, saved.adjustments[0].time_s, 1e-4f);
            Assert.AreEqual(1f, saved.adjustments[0].blend_s);
            StringAssert.EndsWith("Z", saved.adjustments[0].made_at);
            Assert.AreEqual(0f, saved.adjustments[0].displacement_base[0], 0.002f);
            // qw, qx, qy, qz of the recording's frame. Unity turns the other way round an axis.
            Assert.AreEqual(Mathf.Cos(15f * Mathf.Deg2Rad), saved.adjustments[0].rotation_base[0], 1e-3f);
            Assert.AreEqual(-Mathf.Sin(15f * Mathf.Deg2Rad), saved.adjustments[0].rotation_base[1], 1e-3f);
            Assert.AreEqual(0f, saved.adjustments[0].rotation_base[2], 1e-3f);
            Assert.AreEqual(0f, saved.adjustments[0].rotation_base[3], 1e-3f);

            Assert.AreEqual(1, saved.moved_objects.Length);
            Assert.AreEqual(TestRollouts.Vase, saved.moved_objects[0].id);
            Assert.AreEqual("vase", saved.moved_objects[0].name);
            Assert.AreEqual(0.1f, saved.moved_objects[0].to_pose_base[0] - saved.moved_objects[0].from_pose_base[0], 1e-4f);

            foreach (string part in new[] { "\"planned\":{\"joints\":[[", "\"corrected\":{\"joints\":[[", "\"tool_pose_base\":[[",
                                           "\"cup\":{\"id\":\"TestCup\",\"planned_pose_base\":[[", "\"corrected_pose_base\":[[" })
                StringAssert.Contains(part, json);
            Assert.AreEqual("first__20261202T103000Z.json",
                CorrectionRecord.FileName(session.Tracks.Rollout, new DateTime(2026, 12, 2, 10, 30, 0, DateTimeKind.Utc)));
        }

        [Test]
        public void Reset_ForgetsTheCorrection()
        {
            plugin.Load(0);
            PushActive(new Vector3(0.04f, 0.05f, 0f));

            plugin.ResetCorrection();

            Assert.IsFalse(plugin.ActiveSession.HasCorrection);
            Assert.IsFalse(plugin.Save(robots.Active));
        }

        [Test]
        public void TheRecoveryTime_IsKeptInsideItsRange_AndGivenToEverySession()
        {
            plugin.RecoverySeconds = 100f;
            Assert.AreEqual(CorrectionPlugin.LongestRecovery, plugin.RecoverySeconds);
            plugin.RecoverySeconds = 1.5f;
            foreach (CorrectionSession session in plugin.Sessions) Assert.AreEqual(1.5f, session.RecoverySeconds);
        }

        [Test]
        public void Save_DuringTheWayBack_SavesTheWholePush()
        {
            plugin.Load(0);
            CorrectionSession session = plugin.ActiveSession;
            session.Player.SeekStep(30);
            session.Player.Play();
            Vector3 handle = session.Robot.Model.EndEffector.position;
            plugin.TrackPush(session, true, handle);
            plugin.TrackPush(session, true, handle + new Vector3(0f, 0.06f, 0f));
            Frames(session, 0.5f);
            plugin.TrackPush(session, false, Vector3.zero);
            Frames(session, 0.2f);   // a fifth of the way back

            Assert.IsTrue(plugin.Save(robots.Active));

            Assert.IsFalse(session.HasLivePush);
            Assert.AreEqual(59, session.Pushes[0].LastStep, "the rest of the way back was worked out for the file");
        }

        // --- the tab and the path ------------------------------------------------------

        private RolloutsTab BuildTab()
        {
            var canvas = UiBuilder.CreateWorldCanvas("Canvas", null, new Vector2(600, 900));
            canvasGo = canvas.gameObject;
            return new RolloutsTab(plugin, UiBuilder.CreatePanel("Content", canvas.transform, Color.clear));
        }

        [Test]
        public void Tab_StaysWithinTheInteractiveBudget()
        {
            RolloutsTab tab = BuildTab();

            Assert.LessOrEqual(tab.InteractiveElementCount, 7);
            Assert.AreEqual(7, tab.InteractiveElementCount);
            tab.Dispose();
        }

        [Test]
        public void Tab_ShowsWhatTheReplayIsDoing_AndOffersSaveOnceThereIsACorrection()
        {
            RolloutsTab tab = BuildTab();
            plugin.Load(0);

            Assert.IsFalse(tab.SaveButton.interactable);
            // The tab was built before a rollout was loaded: the label has the loaded rollout's length.
            Assert.AreEqual("Time: 0.0 s of 4.0 s", tab.TimeSlider.GetComponentInChildren<TMPro.TextMeshProUGUI>().text);
            plugin.TogglePlay();
            Assert.AreEqual("Pause", tab.PlayButton.GetComponentInChildren<TMPro.TextMeshProUGUI>().text);
            plugin.TogglePlay();
            Assert.AreEqual("Play", tab.PlayButton.GetComponentInChildren<TMPro.TextMeshProUGUI>().text);

            plugin.Seek(2f);
            Assert.AreEqual(2f / plugin.Duration, tab.TimeSlider.value, 1e-4f);
            Assert.IsFalse(plugin.ActiveSession.Player.IsPlaying);

            // Moving the slider is asking for a time.
            tab.TimeSlider.value = 0.25f;
            Assert.AreEqual(0.25f * plugin.Duration, plugin.ActiveSession.Player.Time, 1e-4f);

            PushActive(new Vector3(0.04f, 0.05f, 0f));
            Assert.IsTrue(tab.SaveButton.interactable);
            tab.Dispose();
        }

        [Test]
        public void ThePathWidget_DrawsTheRecordedPath_AndTheCorrectedOneOnceThereIsAPush()
        {
            plugin.Load(0);
            var widget = (RolloutPathWidget)ui.Widgets.Single(w => w.Id == "rollout-path-left");

            Assert.IsTrue(widget.GameObject.activeSelf);
            Assert.AreEqual(TestRollouts.Steps, widget.PointCount);
            Assert.IsFalse(widget.ShowsCorrection);

            PushActive(new Vector3(0.04f, 0.05f, 0f));
            Assert.IsTrue(widget.ShowsCorrection);
        }

        // --- the tilt rings ------------------------------------------------------------

        [Test]
        public void TheAngleOfARingDrag_IsHowFarThePointerWentRoundTheAxis()
        {
            Vector3 center = new Vector3(1f, 2f, 3f), axis = Vector3.up;
            Ray Down(Vector3 fromCenter) => new Ray(center + fromCenter + Vector3.up, Vector3.down);

            Assert.IsTrue(TiltRings.TryAngle(center, axis, Down(Vector3.right * 0.14f), Down(Vector3.forward * 0.3f), out float quarter));
            Assert.AreEqual(Vector3.SignedAngle(Vector3.right, Vector3.forward, Vector3.up), quarter, 1e-3f);
            Assert.AreEqual(90f, Mathf.Abs(quarter), 1e-3f);

            Vector3 turned = Quaternion.AngleAxis(20f, axis) * Vector3.right * 0.14f;
            Assert.IsTrue(TiltRings.TryAngle(center, axis, Down(Vector3.right * 0.14f), Down(turned), out float twenty));
            Assert.AreEqual(20f, twenty, 1e-3f);

            // Seen edge-on, the ring tells nothing.
            var along = new Ray(center + Vector3.right, Vector3.left);
            Assert.IsFalse(TiltRings.TryAngle(center, axis, Down(Vector3.right * 0.14f), along, out _));
        }

        [UnityTest]
        public IEnumerator TheRings_AreThereWhileTheReplayStandsStill_AndGoneWhileItPlays()
        {
            yield return null;
            yield return null;   // the first rollout is shown
            var tilt = (TiltRings)ui.Widgets.Single(w => w.Id == "tilt-rings-left");
            CorrectionSession session = plugin.ActiveSession;
            session.Player.SeekStep(30);
            yield return null;

            Assert.IsTrue(tilt.Visible);
            Assert.That(Vector3.Distance(tilt.Center, session.ToolPointWorld), Is.LessThan(1e-4f));
            Assert.IsFalse(((TiltRings)ui.Widgets.Single(w => w.Id == "tilt-rings-right")).Visible, "a robot without a rollout has no rings");

            plugin.TogglePlay();
            yield return null;
            Assert.IsFalse(tilt.Visible);
        }

        [UnityTest]
        public IEnumerator DraggingARing_TurnsTheToolAboutItsAxis_WhereItStands()
        {
            yield return null;
            yield return null;
            var tilt = (TiltRings)ui.Widgets.Single(w => w.Id == "tilt-rings-left");
            CorrectionSession session = plugin.ActiveSession;
            session.Player.SeekStep(30);
            yield return null;
            Physics.SyncTransforms();
            Vector3 center = tilt.Center;
            Pose before = session.Tracks.CorrectedTool[30];

            // A pointer above the ring that lies flat (the one that turns about the frame's y), taken
            // 20 degrees round it in the direction this arm can follow with its tool point held.
            var sample = new InteractionSample(Modality.Mouse, 1f, 0.0, Pose.identity, "test");
            Ray Above(float degrees) =>
                new Ray(center + Quaternion.AngleAxis(degrees, Vector3.up) * Vector3.right * tilt.Radius + Vector3.up * 0.3f, Vector3.down);
            // Away from where it crosses the other two rings.
            Assert.IsTrue(Physics.Raycast(Above(30f), out RaycastHit hit, 1f, ~0, QueryTriggerInteraction.Collide), "the ring is there to be hit");
            Assert.IsTrue(tilt.TryGetAxis(hit.collider, out Vector3 axis));
            Assert.That(Vector3.Angle(axis, Vector3.up), Is.LessThan(0.01f));

            plugin.BeginTurn(new InteractionIntent(IntentKind.BeginDrag, sample, Above(30f), true, hit, Vector2.zero));
            Assert.IsTrue(session.IsAdjusting);
            StringAssert.Contains("Turning the tool", plugin.Status);
            for (int frame = 0; frame < 4; frame++)
            {
                plugin.Turn(new InteractionIntent(IntentKind.Drag, sample, Above(10f), false, default, Vector2.zero));
                yield return null;
            }
            Assert.That(Vector3.Distance(session.ToolPointWorld, center), Is.LessThan(0.002f), "the tool turns about its tool point");
            plugin.EndTurn(new InteractionIntent(IntentKind.EndDrag, sample, Above(10f), false, default, Vector2.zero));

            Assert.IsFalse(session.IsAdjusting);
            Assert.AreEqual(1, session.Adjustments.Count);
            Assert.AreEqual(20f, Quaternion.Angle(Quaternion.identity, session.Adjustments[0].Rotation), 0.05f);
            Pose after = session.Tracks.CorrectedTool[30];
            Assert.AreEqual(20f, Quaternion.Angle(before.rotation, after.rotation), 0.5f);
            Assert.That(Vector3.Distance(before.position, after.position), Is.LessThan(0.0015f));
            Assert.IsFalse(session.Player.IsPlaying);
        }

        // --- leaving -------------------------------------------------------------------

        [Test]
        public void Unregistering_PutsTheRobotBack_AndTakesTheTabAway()
        {
            ChainModel left = models["left"];
            left.ApplyJointState(new[] { "left_j1" }, new[] { 0.33 });
            plugin.Load(0);
            plugin.ActiveSession.Player.SeekStep(40);

            ((IEruptPlugin)plugin).OnUnregister(context);

            left.TryGetJointAngle("left_j1", out float j1);
            Assert.AreEqual(0.33f, j1, 1e-6f);
            CollectionAssert.DoesNotContain(ui.Tabs, CorrectionPlugin.TabId);
            Assert.IsNull(plugin.Sessions);
        }
    }

    /// <summary>One robot in the root namespace: the plain topic name, and no prefix on anything.</summary>
    public class SingleRobotCorrectionTests
    {
        [Test]
        public void ASingleRobot_PublishesOnTheRootTopic()
        {
            var bus = new FakeRosBus();
            var model = new ChainModel();
            RobotRegistry robots = FakeRobots.Single(bus, model);
            var library = ScriptableObject.CreateInstance<RolloutLibrary>();
            library.Set(new[] { TestRollouts.Asset(TestRollouts.For(model, null)) });
            var go = new GameObject("CorrectionPlugin");
            var plugin = go.AddComponent<CorrectionPlugin>();
            plugin.Library = library;
            string folder = Path.Combine(Application.temporaryCachePath, "correction-tests-" + Guid.NewGuid().ToString("N"));
            plugin.SaveFolder = folder;
            var context = new EruptContext { Ros = bus, Robots = robots, Undo = new UndoStack() };   // no UI, no router
            ((IEruptPlugin)plugin).OnRegister(context);

            try
            {
                CollectionAssert.Contains(bus.RegisteredPublishers, "/correction");
                Assert.IsTrue(plugin.Load(0));
                CorrectionSession session = plugin.ActiveSession;
                session.Player.SeekStep(40);
                session.BeginPush();
                session.UpdatePush(new Vector3(0.05f, 0f, 0.03f));
                for (int frame = 0; frame < 10; frame++)
                {
                    session.Player.Tick(0.05f);
                    session.StepLivePush();
                }
                session.EndPush();

                Assert.IsTrue(plugin.Save(robots.Active));
                Assert.AreEqual(1, bus.CountOn("/correction"));
            }
            finally
            {
                ((IEruptPlugin)plugin).OnUnregister(context);
                UnityEngine.Object.DestroyImmediate(go);
                FakeRobots.DestroyAll(robots);
                model.Destroy();
                UnityEngine.Object.DestroyImmediate(library);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }
    }
}
