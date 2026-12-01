using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Erupt.Interaction;
using Erupt.Plugins;
using Erupt.Plugins.MoveIt;
using Erupt.Robot;
using Erupt.Ui;

namespace Erupt.App.Guide
{
    /// <summary>
    /// Leads a first-time user through planning one motion: a card beside the robot says what
    /// to do next and with which control, and a pointer shows where. The tour ends when the
    /// plan is there. <b>Restart demo</b> on the card is for whoever runs the demonstration:
    /// it puts everything back for the next person, and the card never asks the user for it.
    /// </summary>
    /// <remarks>
    /// The guide only watches. Each frame it reads what the app's state amounts to
    /// (<see cref="GuideSignals"/>: the selection, the start and the goal MoveIt holds, the plan)
    /// and shows the step that follows from it (<see cref="GuideSteps.Resolve"/>).
    /// It presses nothing, blocks nothing and counts nothing, so whatever the user does, in any
    /// order, the card is right about where they are; and the app works the same with the guide
    /// switched off (the Settings tab, <b>Guide: on / off</b>).
    ///
    /// The one thing it does to the user is where they stand: in a headset it puts them in
    /// front of the robot when it starts, close enough to read the menus (the scene's rig
    /// starts across the room). That happens again after every restart, for the next person.
    ///
    /// It needs no wiring: it finds the ERUPT root, the tier UI and the MoveIt plugin in its own
    /// scene, guides for the robot the user is working with, and takes the words for its
    /// instructions from the input in use (controller, tracked hand or mouse).
    ///
    /// Restarting sends the robot back to its profile's initial pose through MoveIt (a planned
    /// motion, like any other) and then loads the scene again, which takes the user's obstacles
    /// out of the planning scene and puts the kitchen back. With the ROS side away, the scene
    /// is loaded again all the same.
    /// </remarks>
    public class DemoGuide : MonoBehaviour
    {
        public const string SettingsSection = "guide";
        /// <summary>The key the user's choice of having the guide is kept under (<see cref="UserSettings"/>).</summary>
        public const string EnabledKey = "erupt.app.guide.enabled";

        [Tooltip("Whether the guide shows when the user has not chosen (the Settings tab's \"Guide: on / off\").")]
        [SerializeField] private bool showGuide = true;

        [Header("Card")]
        [Tooltip("Where the card's centre stands, in metres from the robot's base as the user sees it: to the side (the side the arm is not reaching to), up, toward them.")]
        [SerializeField] private Vector3 cardOffset = new(0.82f, 0.52f, 0.05f);
        [Tooltip("The card stays where it stands until the place it should stand in has moved this far (the user walked round the robot), in metres.")]
        [SerializeField, Min(0f)] private float cardFollowDistance = 0.3f;
        [Tooltip("Seconds the card takes to glide to a new place.")]
        [SerializeField, Min(0.01f)] private float cardGlideSeconds = 0.35f;

        [Header("Where the user stands")]
        [Tooltip("In a headset, put the user in front of the robot when the guide starts, facing it. Off leaves them where the scene's rig stands. " +
                 "The editor's view is the desktop controls' either way.")]
        [SerializeField] private bool placeUser = true;
        [Tooltip("How far from the robot's base the user is put, in metres: close enough to read the menus, far enough to be out of the arm's way.")]
        [SerializeField, Min(0.3f)] private float userDistance = 1.25f;

        [Header("Steps")]
        [Tooltip("How far the hand has to be carried before it counts as moved, in metres.")]
        [SerializeField, Min(0.01f)] private float minimumMove = 0.08f;
        [Tooltip("Seconds on one step before the card adds a hint.")]
        [SerializeField, Min(1f)] private float hintSeconds = 30f;
        [Tooltip("Seconds on one step before the card says whom to ask.")]
        [SerializeField, Min(1f)] private float helpSeconds = 75f;

        [Header("Restart")]
        [Tooltip("Send the robot back to its profile's initial pose before the scene is loaded again.")]
        [SerializeField] private bool returnRobotOnRestart = true;
        [Tooltip("The longest a restart waits for the robot to get back, in seconds.")]
        [SerializeField, Min(1f)] private float restartTimeoutSeconds = 45f;

        private PluginHost host;
        private TierUiRig ui;
        private MoveItPlugin moveIt;
        private SelectionService selection;
        private InteractionRouter router;
        private IRobotRegistry robots;
        private GuideCard card;
        private GuidePointer pointer;
        private bool found, sectionAdded;

        // What was seen of the robot's planning state, to notice when it changes.
        private RobotInstance robot;
        private object seenStart, seenGoal, planStart, planGoal;
        private PlanResult seenPlan;
        private Vector3 startPoint, goalPoint, moveFrom;
        private bool planFailed, restarting;
        private Modality modality = Modality.Controller, lastUsed = Modality.Controller;
        private float offlineSince = -1f;

        private GuideStep step = GuideStep.Unavailable;
        private float stepSince;
        private Vector3 cardTarget, cardVelocity;
        private float cardSide = 1f;
        private bool cardPlaced;

        /// <summary>The step the card shows.</summary>
        public GuideStep Step => step;
        /// <summary>What the app's state amounted to when it was last read.</summary>
        public GuideSignals Signals { get; private set; }
        /// <summary>The card; null before the guide has found the scene's ERUPT root.</summary>
        public GuideCard Card => card;
        /// <summary>The pointer; null before the guide has found the scene's ERUPT root.</summary>
        public GuidePointer Pointer => pointer;
        /// <summary>The robot the guide is for right now.</summary>
        public RobotInstance Robot => robot;
        /// <summary>The input the instructions are worded for.</summary>
        public Modality Modality => modality;
        /// <summary>Whether a restart is under way.</summary>
        public bool IsRestarting => restarting;

        /// <summary>
        /// Loads the scene again at the end of a restart. The default loads the guide's own
        /// scene by name, as the app's reset action does; a test that loaded the scene another
        /// way says how to load it again.
        /// </summary>
        public System.Action ReloadScene { get; set; }

        /// <summary>
        /// The clock the guide times a step by (when the hint comes, when the help line, how
        /// long the ROS side has been away): unscaled seconds. Null, the default, is the app's
        /// own clock; a test puts one here that it moves itself, so that what it checks does not
        /// depend on how fast the machine renders a frame.
        /// </summary>
        public System.Func<float> Clock
        {
            get => clock;
            set
            {
                clock = value;
                // Another clock: what was timed by the old one starts over.
                stepSince = Now;
                offlineSince = -1f;
            }
        }
        private System.Func<float> clock;

        private float Now => clock != null ? clock() : Time.unscaledTime;

        /// <summary>Seconds on one step before the card adds a hint, and before it says whom to ask.</summary>
        public float HintSeconds => hintSeconds;
        public float HelpSeconds => helpSeconds;

        /// <summary>Whether the guide shows. The user's choice, kept between sessions.</summary>
        public bool ShowGuide
        {
            get => showGuide;
            set
            {
                if (showGuide == value) return;
                showGuide = value;
                UserSettings.SetBool(EnabledKey, value);
                UserSettings.Save();
                ApplyVisibility();
            }
        }

        private void Awake()
        {
            showGuide = UserSettings.GetBool(EnabledKey, showGuide);
        }

        private void OnDisable()
        {
            if (pointer != null) pointer.Clear();
        }

        private void OnDestroy()
        {
            if (router != null)
            {
                router.Select -= OnIntent;
                router.BeginDrag -= OnIntent;
            }
            if (moveIt != null) moveIt.PlanFailed -= OnPlanFailed;
            // On the way out with the scene the tier UI is going too.
            if (ui != null && ui.gameObject.scene.isLoaded)
            {
                if (sectionAdded && ui.Settings != null) ui.Settings.RemoveSection(SettingsSection);
                if (card != null) ui.UnregisterWidget(card);
            }
        }

        // The plugins register in their own Start, after the host's Awake: look for them until
        // they are there rather than depend on the order the scene's objects start in.
        private bool Find()
        {
            if (found) return true;
            Scene scene = gameObject.scene;
            if (host == null) host = InScene<PluginHost>(scene);
            if (ui == null) ui = InScene<TierUiRig>(scene);
            if (host == null || host.Context == null || ui == null || ui.TierTwo == null) return false;
            if (moveIt == null && !host.TryGet(out moveIt)) return false;

            selection = host.Context.Selection;
            router = host.Context.Router;
            robots = host.Context.Robots;
            if (router != null)
            {
                router.Select += OnIntent;
                router.BeginDrag += OnIntent;
            }
            moveIt.PlanFailed += OnPlanFailed;

            var cardObject = new GameObject("Guide Card");
            cardObject.transform.SetParent(transform, false);
            card = cardObject.AddComponent<GuideCard>();
            card.RestartRequested += Restart;
            ui.RegisterWidget(card);
            var pointerObject = new GameObject("Guide Pointer");
            pointerObject.transform.SetParent(transform, false);
            pointer = pointerObject.AddComponent<GuidePointer>();

            if (ui.Settings != null)
            {
                ui.Settings.AddSection(SettingsSection, BuildSettings);
                sectionAdded = true;
            }
            found = true;
            ApplyVisibility();
            // Only with a headset on: without one the view belongs to the desktop controls.
            if (placeUser && showGuide && UnityEngine.XR.XRSettings.isDeviceActive) StartCoroutine(PlaceUserWhenTracked());
            return true;
        }

        private static T InScene<T>(Scene scene) where T : Component
        {
            foreach (T candidate in FindObjectsByType<T>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (candidate.gameObject.scene == scene) return candidate;
            return null;
        }

        private void BuildSettings(Transform column)
        {
            UiBuilder.CreateToggle("guide", column, "Guide", showGuide, new Vector2(420f, 64f), on => ShowGuide = on);
        }

        private void ApplyVisibility()
        {
            bool visible = showGuide && ui != null && ui.UseTierUi && step != GuideStep.Unavailable;
            if (card != null && card.gameObject.activeSelf != visible) card.gameObject.SetActive(visible);
            if (pointer != null && pointer.gameObject.activeSelf != visible) pointer.gameObject.SetActive(visible);
        }

        // ---- what the app tells the guide by itself ---------------------------------------------------

        // The instructions are in the words of the input the user has in their hands: what is
        // active, and between a controller and a hand that are both there, the one last used.
        private void OnIntent(InteractionIntent intent) => lastUsed = intent.Sample.Modality;

        private Modality CurrentModality()
        {
            bool mouse = false, controller = false, hand = false;
            if (router != null)
                foreach (InteractionSourceBehaviour source in router.Sources)
                {
                    if (source == null || !source.IsActive) continue;
                    switch (source.Modality)
                    {
                        case Modality.Mouse: mouse = true; break;
                        case Modality.Controller: controller = true; break;
                        default: hand = true; break;
                    }
                }
            // The mouse stands down whenever a headset is there, so an active mouse is the editor.
            if (mouse) return Modality.Mouse;
            if (controller != hand) return controller ? Modality.Controller : Modality.Hand;
            return lastUsed == Modality.Mouse ? Modality.Controller : lastUsed;
        }

        private void OnPlanFailed(string message)
        {
            // "Set a start first" is not a failed plan: only a request MoveIt took and could not answer is.
            MoveItRobotSession session = moveIt != null ? moveIt.SessionFor(robot) : null;
            if (session == null || !session.HasStart || !session.HasGoal || !session.Client.IsOnline) return;
            planFailed = true;
            if (robot.Model?.EndEffector != null) moveFrom = robot.Model.EndEffector.position;
        }

        // ---- every frame: read the state, show the step ----------------------------------------------

        private void Update()
        {
            if (!Find()) return;
            modality = CurrentModality();
            Signals = Read();
            GuideStep now = GuideSteps.Resolve(Signals);
            if (now != step)
            {
                step = now;
                stepSince = Now;
                ApplyVisibility();
            }
            if (!showGuide || step == GuideStep.Unavailable) return;

            GuideText text = GuideSteps.Describe(step, Signals, modality);
            float waited = Now - stepSince;
            string note = text.Notice;
            bool isNotice = note != null;
            if (note == null && !text.Waiting)
                note = waited >= helpSeconds ? GuideSteps.HelpLine : waited >= hintSeconds ? text.Hint : null;
            card.Show(text, note, isNotice);
            // Half-way through the tour a stray press on Restart would throw the user's work away.
            card.ConfirmRestart = step != GuideStep.Done && (Signals.HasStart || Signals.HasGoal || Signals.HasPlan);
            card.SetRestartEnabled(!restarting);
            Point(text);
        }

        private GuideSignals Read()
        {
            RobotInstance current = robots != null ? robots.Active : null;
            if (!ReferenceEquals(current, robot)) Forget(current);
            MoveItRobotSession session = robot != null ? moveIt.SessionFor(robot) : null;
            Transform hand = robot != null ? robot.Model?.EndEffector : null;
            var s = new GuideSignals { Available = session != null && hand != null, Restarting = restarting };
            if (!s.Available) return s;

            // The connection takes a moment at the start and may hiccup: only an absence that lasts is one.
            if (session.Client.IsOnline) offlineSince = -1f;
            else if (offlineSince < 0f) offlineSince = Now;
            s.Offline = offlineSince >= 0f && Now - offlineSince >= OfflineSeconds;

            ISelectable selected = selection != null ? selection.Current : null;
            if (SelectionService.IsDestroyed(selected)) selected = null;
            s.HandSelected = selected != null && selected.Kind == SelectionKind.EndEffector
                             && ReferenceEquals(robots.OwnerOf(selected.GameObject), robot);
            s.MenuMinimised = ui.TierTwo.Minimised;

            // A start or a goal that was set again is a new object: where the hand was then is
            // where that start or goal is.
            if (!ReferenceEquals(session.StartState, seenStart))
            {
                seenStart = session.StartState;
                startPoint = moveFrom = hand.position;
                planFailed = false;
            }
            if (!ReferenceEquals(session.GoalState, seenGoal))
            {
                seenGoal = session.GoalState;
                goalPoint = hand.position;
                planFailed = false;
            }
            s.HasStart = session.HasStart;
            s.HasGoal = session.HasGoal;
            s.GoalDiffers = s.HasStart && s.HasGoal && Vector3.Distance(startPoint, goalPoint) >= minimumMove;
            bool dragging = robot.Interaction != null && robot.Interaction.IsDragging;
            s.HandMoved = !dragging && Vector3.Distance(hand.position, moveFrom) >= minimumMove;
            s.PlanFailed = planFailed;
            s.Planning = session.Client.IsPlanning;

            // A plan belongs to the start and the goal it was asked for.
            PlanResult plan = moveIt.LastResultFor(robot);
            if (!ReferenceEquals(plan, seenPlan))
            {
                seenPlan = plan;
                planStart = seenStart;
                planGoal = seenGoal;
                planFailed = false;
            }
            s.HasPlan = plan != null && s.HasStart && s.HasGoal && ReferenceEquals(planStart, seenStart) && ReferenceEquals(planGoal, seenGoal);
            return s;
        }

        // Another robot (or none) is the one the user works with: nothing seen of the last one holds.
        private void Forget(RobotInstance next)
        {
            robot = next;
            seenStart = seenGoal = planStart = planGoal = null;
            seenPlan = null;
            planFailed = false;
            cardPlaced = false;
            Transform hand = robot != null ? robot.Model?.EndEffector : null;
            if (hand != null) startPoint = goalPoint = moveFrom = hand.position;
        }

        // How far to the user's right of the robot's base the hand has to be for the card to go to the left.
        private const float ClearlyToTheSide = 0.15f;

        // How long the ROS side has to be out of reach before the card says so.
        private const float OfflineSeconds = 4f;

        // ---- the pointer and the card's place ---------------------------------------------------------

        private void Point(GuideText text)
        {
            switch (text.Target)
            {
                case GuideTarget.Hand:
                {
                    Transform handle = robot.Interaction != null ? robot.Interaction.Handle : null;
                    if (handle == null) handle = robot.Model.EndEffector;
                    PointAtThing(handle);
                    break;
                }
                case GuideTarget.MenuButton:
                    PointAtButton(ui.TierTwo.ButtonFor(text.Verb));
                    break;
                case GuideTarget.MenuTab:
                    PointAtButton(ui.TierTwo.RestoreButton);
                    break;
                default:
                    pointer.Clear();
                    break;
            }
        }

        // The pointer keeps following a thing it was put on; it is told only when the thing changes.
        private void PointAtThing(Transform thing)
        {
            if (!ReferenceEquals(pointer.WorldTarget, thing) || !pointer.ArrowShowing) pointer.PointAt(thing, RadiusOf(thing));
        }

        // A menu is rebuilt at the end of the frame in which its verbs change; until then the
        // button it will have is not there yet.
        private void PointAtButton(Button button)
        {
            if (button != null && button.gameObject.activeInHierarchy) pointer.PointAt(button);
            else pointer.Clear();
        }

        private static float RadiusOf(Transform target)
        {
            var renderer = target.GetComponentInChildren<Renderer>();
            return renderer != null ? Mathf.Max(renderer.bounds.extents.x, renderer.bounds.extents.z) : 0.03f;
        }

        private void LateUpdate()
        {
            if (!found || card == null || !card.gameObject.activeSelf || robot == null) return;
            Camera cam = Camera.main;
            if (cam == null) return;

            // Beside the robot as the user sees it, so the card is next to what it talks about
            // and never between the user and the arm.
            Vector3 root = robot.transform.position;
            Vector3 eye = cam.transform.position;
            Vector3 toUser = Vector3.ProjectOnPlane(eye - root, Vector3.up);
            toUser = toUser.sqrMagnitude > 1e-6f ? toUser.normalized : -cam.transform.forward;
            Vector3 right = Vector3.Cross(Vector3.up, -toUser);
            Vector3 Wanted(float side) => root + right * (side * cardOffset.x) + Vector3.up * cardOffset.y + toUser * cardOffset.z;

            Vector3 at = card.Canvas.transform.position;
            if (!cardPlaced)
            {
                // To the user's right, unless the arm is reaching there: the card is not put
                // where the user is about to work. Chosen once: a card that changed sides
                // whenever the hand crossed the middle would be chased, not read.
                Transform hand = robot.Model != null ? robot.Model.EndEffector : null;
                cardSide = hand != null && Vector3.Dot(hand.position - root, right) > ClearlyToTheSide ? -1f : 1f;
                cardPlaced = true;
                cardTarget = at = Wanted(cardSide);
                cardVelocity = Vector3.zero;
            }
            else
            {
                // The card stands still while the user does; it follows when they walk round.
                Vector3 wanted = Wanted(cardSide);
                if (Vector3.Distance(wanted, cardTarget) > cardFollowDistance) cardTarget = wanted;
                at = Vector3.SmoothDamp(at, cardTarget, ref cardVelocity, cardGlideSeconds, Mathf.Infinity, Time.unscaledDeltaTime);
            }
            card.Stand(at, eye);
        }

        // ---- where the user stands ------------------------------------------------------------------------

        /// <summary>
        /// Where the guide puts the user: <paramref name="distance"/> in front of the robot's
        /// base, on the side the rig starts on (the side of the scene that was made to be
        /// stood on), looking at the robot. The position is on the floor plane of the rig.
        /// </summary>
        public static Pose UserSpot(Vector3 robotBase, Vector3 robotForward, Vector3 rigStart, float distance)
        {
            Vector3 toUser = Vector3.ProjectOnPlane(rigStart - robotBase, Vector3.up);
            if (toUser.sqrMagnitude < 1e-4f) toUser = Vector3.ProjectOnPlane(robotForward, Vector3.up);
            toUser = toUser.sqrMagnitude < 1e-6f ? Vector3.forward : toUser.normalized;
            Vector3 spot = robotBase + toUser * distance;
            spot.y = rigStart.y;
            return new Pose(spot, Quaternion.LookRotation(-toUser, Vector3.up));
        }

        /// <summary>Put the user in front of the robot now (<see cref="UserSpot"/>). False when the scene has no XR rig or no robot.</summary>
        public bool PlaceUserInFrontOfRobot()
        {
            Unity.XR.CoreUtils.XROrigin rig = InScene<Unity.XR.CoreUtils.XROrigin>(gameObject.scene);
            RobotInstance target = robot != null ? robot : robots != null ? robots.Active : null;
            if (rig == null || rig.Camera == null || target == null) return false;
            Pose spot = UserSpot(target.transform.position, target.transform.forward, rig.transform.position, userDistance);
            rig.MatchOriginUpCameraForward(Vector3.up, spot.rotation * Vector3.forward);
            // The head keeps its height above the floor; only where it stands changes.
            rig.MoveCameraToWorldLocation(new Vector3(spot.position.x, rig.Camera.transform.position.y, spot.position.z));
            return true;
        }

        // On a headset the tracking comes in two stages: first only the floor offset, about a
        // second later (after the boundary's pause and resume) the real pose. Placing the user
        // before that puts the rig, not the head, in front of the robot.
        private IEnumerator PlaceUserWhenTracked()
        {
            Unity.XR.CoreUtils.XROrigin rig = InScene<Unity.XR.CoreUtils.XROrigin>(gameObject.scene);
            if (rig == null) yield break;
            yield return null;
            Vector3 initial = rig.CameraInOriginSpacePos;
            float deadline = Time.unscaledTime + 1.5f;
            while (Vector3.Distance(rig.CameraInOriginSpacePos, initial) <= 0.1f && Time.unscaledTime < deadline) yield return null;
            deadline = Time.unscaledTime + 5f;
            while (rig.CameraInOriginSpacePos.y <= 0.5f && Time.unscaledTime < deadline) yield return null;
            while (robots == null || robots.Active == null) yield return null;
            PlaceUserInFrontOfRobot();
        }

        // ---- starting over -------------------------------------------------------------------------------

        /// <summary>
        /// Start the demonstration over for the next person: the robot goes back to where it
        /// began and the scene is loaded again. What <b>Restart demo</b> on the card does.
        /// </summary>
        public void Restart()
        {
            if (restarting || !isActiveAndEnabled) return;
            StartCoroutine(RestartRoutine());
        }

        private IEnumerator RestartRoutine()
        {
            restarting = true;
            if (selection != null) selection.ClearSelection();

            RobotInstance toReturn = robot;
            string pose = toReturn != null && toReturn.Profile != null ? toReturn.Profile.initialPose : null;
            if (returnRobotOnRestart && moveIt != null && toReturn != null && !string.IsNullOrEmpty(pose) && moveIt.SessionFor(toReturn) != null)
            {
                // The start, the goal and their copies go first: the robot leaves them behind.
                moveIt.ResetPlanningState(toReturn);
                bool ended = false;
                moveIt.MoveToPose(toReturn, pose, status => { if (status.IsTerminal) ended = true; });
                float deadline = Time.realtimeSinceStartup + restartTimeoutSeconds;
                while (!ended && Time.realtimeSinceStartup < deadline) yield return null;
            }
            // One more frame, so what was just said (a refusal, the last joint state) is out.
            yield return null;

            if (ReloadScene != null)
            {
                ReloadScene();
                // Whoever loads the scene another way may leave this guide standing.
                restarting = false;
            }
            else SceneManager.LoadScene(gameObject.scene.name);
        }
    }
}
