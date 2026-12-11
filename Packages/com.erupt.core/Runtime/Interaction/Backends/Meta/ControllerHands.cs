using System;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace Erupt.Interaction.Backends
{
    /// <summary>
    /// Draws the user's hand on each held controller, with fingers that follow the touch
    /// sensors and the buttons, as the Quest home does (Meta calls it Capsense, and in the
    /// SDK "controller-driven hand poses"). Sits on the XR Origin's Camera Offset.
    /// </summary>
    /// <remarks>
    /// This is the one place that turns the feature on. The setting itself lives on
    /// <see cref="OVRManager"/>, and a project has one in every scene or prefab that needs the
    /// Meta SDK; instead of editing each, this component writes the setting while it is
    /// enabled and puts the old value back when it is not. Per scene it is switched off here.
    ///
    /// What it shows is Meta's own: the hand is an instance of a variant of OVRHandPrefab,
    /// which places itself from the runtime's hand pose, and the controller in it is
    /// OVRControllerPrefab at the pose Meta's rig gives it, because the hand is shaped around
    /// that model at that pose. The rig's controller object follows another pose (XRI binds
    /// the pointer pose first), so its visual is hidden while Meta's model is shown and is
    /// back the moment the hand is not. Rays, grabs and the tier 1 anchor stay on the rig's
    /// controller object and are not touched.
    ///
    /// When each thing shows is <see cref="ControllerHandsPolicy"/>. The rig's controller
    /// object, which XRI's XRInputModalityManager deactivates when the user changes to
    /// tracked hands, is the signal for "on the controller": it is the one the hand backend
    /// and the wrist anchor already follow, so the three cannot disagree.
    ///
    /// Nothing here runs in the editor: there is no hand data without the headset.
    /// </remarks>
    [DefaultExecutionOrder(100)] // After OVRManager refreshed the input state and OVRHand read this frame's hand.
    public class ControllerHands : MonoBehaviour
    {
        /// <summary>One side of the rig, and the hand that goes on it.</summary>
        [Serializable]
        public sealed class Side
        {
            [Tooltip("The rig's controller object for this side: the one XRInputModalityManager deactivates when the user changes to tracked hands. No hand is drawn while it is inactive.")]
            public GameObject controller;

            [Tooltip("The rig's own controller model under that object. Hidden while the hand is drawn, so that the controller is not drawn twice. Empty = nothing is hidden.")]
            public GameObject controllerVisual;

            [Tooltip("A variant of Meta's OVRHandPrefab for this side: hand type set, shown only while the controller is held, placing itself from the runtime's root pose. ERUPT > XR Rig > Add Controller Hands creates it.")]
            public GameObject handPrefab;
        }

        [Header("Switch")]
        [Tooltip("Draw a hand on each held controller. Off = this component does nothing, and the rig is as it is without it.")]
        [SerializeField] private bool showControllerHands = true;

        [Tooltip("Conforming: the hand wraps Meta's controller model. Natural: the hand is posed as an empty hand, and no controller is drawn in it.")]
        [SerializeField] private ControllerHandPose pose = ControllerHandPose.ConformingToController;

        [Header("Rig")]
        [Tooltip("Space the headset reports poses in: the XR Origin's Camera Offset. Empty = this transform.")]
        [SerializeField] private Transform trackingSpace;

        [SerializeField] private Side left = new Side();
        [SerializeField] private Side right = new Side();

        [Header("Meta")]
        [Tooltip("Meta's OVRControllerPrefab. The conforming hand is shaped around this model. Empty = the rig's own controller visual stays.")]
        [SerializeField] private GameObject controllerPrefab;

        [Tooltip("The hand needs an OVRManager: it is what refreshes the SDK's input state. When the scene has none, add one with the SDK's defaults. Off = no hand is drawn in such a scene.")]
        [SerializeField] private bool createManagerIfMissing = true;

        [Header("Look")]
        [Tooltip("Draw the hands as a faint fill with a bright outline, so that they hide neither the controller in them nor what is behind them. Off = the hand prefab's own material (Meta's solid hand).")]
        [SerializeField] private bool translucentHands = true;

        [Tooltip("The shader of the translucent hand: ERUPT's \"Erupt/Controller Hand\" (Universal Render Pipeline). Empty, or not supported by the project's render pipeline = the hand prefab's own material.")]
        [SerializeField] private Shader handShader;

        [Tooltip("Colour of the inside of the hand. Alpha is how much the hand covers what is behind it: 0 leaves only the outline.")]
        [SerializeField] private Color fillColor = new Color(0.85f, 0.9f, 1f, 0.06f);

        [Tooltip("Colour of the outline: where the hand's surface turns away from the eye. Alpha is how solid the outline is.")]
        [SerializeField] private Color outlineColor = new Color(1f, 1f, 1f, 0.9f);

        [Tooltip("How quickly the outline fades toward the inside of the hand. Higher = a thinner outline.")]
        [SerializeField, Range(0.5f, 8f)] private float outlineSharpness = 4f;

        [Header("Tuning")]
        [Tooltip("Seconds the hand and its controller stay after the headset last reported the controller held with a hand pose. Covers the frames the answer drops out for.")]
        [SerializeField, Min(0f)] private float hideDelay = 0.25f;

        // How long a state has to last before it is worth a line in the log.
        private const double LogInterval = 1.0;
        private const double SettleSeconds = 3.0;
        private const double ManagerLookInterval = 0.5;

        private sealed class SideState
        {
            public readonly ControllerHandsPolicy policy = new ControllerHandsPolicy();
            public GameObject hand;
            public GameObject controllerAnchor;
            public bool built;
            public Renderer[] handRenderers;
            public Material[] ownMaterials;
            public UnityEngine.Rendering.ShadowCastingMode[] ownShadows;
            public Material look;
            public bool lookSet;
            public bool rigVisualHidden;
            public bool rigVisualWasActive;
            public ControllerHandVisibility shown;
            public ControllerHandState? logged;
            public double nextLogTime;
            public double overlapSince = double.NegativeInfinity;
            public bool overlapWarned;
        }

        private readonly SideState leftState = new SideState();
        private readonly SideState rightState = new SideState();

        private static readonly int FillColorId = Shader.PropertyToID("_FillColor");
        private static readonly int OutlineColorId = Shader.PropertyToID("_OutlineColor");
        private static readonly int OutlineSharpnessId = Shader.PropertyToID("_OutlineSharpness");

        private IControllerHandsDevice device = new MetaControllerHandsDevice();
        private Material translucentMaterial;
        private bool shaderWarned;
        private bool poseTaken;
        private OVRManager.ControllerDrivenHandPosesType poseBefore;
        private double poseAppliedTime = double.NegativeInfinity;
        private bool refusalWarned;
        private bool managerCreated;
        private bool managerWarned;
        private bool managerPresent;
        private double nextManagerLook;
        private double waitingForManagerSince = double.NegativeInfinity;

        /// <summary>Draw a hand on each held controller.</summary>
        public bool ShowControllerHands
        {
            get => showControllerHands;
            set => showControllerHands = value;
        }

        /// <summary>Conforming to the controller, or natural.</summary>
        public ControllerHandPose Pose
        {
            get => pose;
            set => pose = value;
        }

        /// <summary>Meta's OVRControllerPrefab (the editor setup wires it; a test here).</summary>
        public GameObject ControllerPrefab
        {
            get => controllerPrefab;
            set => controllerPrefab = value;
        }

        /// <summary>Add an <see cref="OVRManager"/> when the scene has none.</summary>
        public bool CreateManagerIfMissing
        {
            get => createManagerIfMissing;
            set => createManagerIfMissing = value;
        }

        /// <summary>Draw the hands as a faint fill with a bright outline instead of the prefab's own material.</summary>
        public bool TranslucentHands
        {
            get => translucentHands;
            set => translucentHands = value;
        }

        /// <summary>The shader of the translucent hand (the editor setup wires it; a test here).</summary>
        public Shader HandShader
        {
            get => handShader;
            set => handShader = value;
        }

        /// <summary>Colour of the inside of the translucent hand; alpha is how much it covers.</summary>
        public Color FillColor
        {
            get => fillColor;
            set => fillColor = value;
        }

        /// <summary>Colour of the translucent hand's outline; alpha is how solid it is.</summary>
        public Color OutlineColor
        {
            get => outlineColor;
            set => outlineColor = value;
        }

        /// <summary>How quickly the outline fades toward the inside of the hand.</summary>
        public float OutlineSharpness
        {
            get => outlineSharpness;
            set => outlineSharpness = Mathf.Clamp(value, 0.5f, 8f);
        }

        /// <summary>Seconds the hand stays after it was last reported held.</summary>
        public float HideDelay
        {
            get => hideDelay;
            set => hideDelay = Mathf.Max(0f, value);
        }

        /// <summary>Space the hand and the controller model are placed in.</summary>
        public Transform TrackingSpace
        {
            get => trackingSpace != null ? trackingSpace : transform;
            set => trackingSpace = value;
        }

        /// <summary>What one side shows, and why.</summary>
        public ControllerHandVisibility Shown(Handedness side) => State(side).shown;

        /// <summary>The wiring of one side.</summary>
        public Side Wiring(Handedness side) => side == Handedness.Left ? left : right;

        /// <summary>The hand object of one side, once it was needed. Null before.</summary>
        public GameObject HandObject(Handedness side) => State(side).hand;

        /// <summary>The object that carries Meta's controller model for one side, once it was needed. Null before.</summary>
        public GameObject ControllerObject(Handedness side) => State(side).controllerAnchor;

        /// <summary>Set one side's wiring (the editor setup does; a test here).</summary>
        public void Configure(Handedness side, GameObject controller, GameObject controllerVisual, GameObject handPrefab)
        {
            Side wiring = Wiring(side);
            wiring.controller = controller;
            wiring.controllerVisual = controllerVisual;
            wiring.handPrefab = handPrefab;
        }

        /// <summary>The headset behind the component. A test replaces it; nothing else does.</summary>
        internal IControllerHandsDevice Device
        {
            get => device;
            set => device = value ?? new MetaControllerHandsDevice();
        }

        /// <summary>The Meta SDK's name for a pose.</summary>
        public static OVRManager.ControllerDrivenHandPosesType ToMeta(ControllerHandPose pose) =>
            pose == ControllerHandPose.Natural
                ? OVRManager.ControllerDrivenHandPosesType.Natural
                : OVRManager.ControllerDrivenHandPosesType.ConformingToController;

        private SideState State(Handedness side) => side == Handedness.Left ? leftState : rightState;

        private void Update()
        {
            double now = Time.unscaledTimeAsDouble;
            bool ready = PrepareDevice(now);
            Step(Handedness.Left, ready, now);
            Step(Handedness.Right, ready, now);
        }

        private void OnDisable()
        {
            StandDown(Handedness.Left);
            StandDown(Handedness.Right);
            RestorePose();
        }

        private void OnDestroy()
        {
            DestroyBuilt(leftState);
            DestroyBuilt(rightState);
            if (translucentMaterial != null) Destroy(translucentMaterial);
        }

        // --- The headset ----------------------------------------------------

        // True once there is something to ask: the plugin runs, a manager refreshes the input
        // state, and the manager was told which poses to make.
        private bool PrepareDevice(double now)
        {
            if (!showControllerHands)
            {
                RestorePose();
                return false;
            }

            if (!device.PluginReady) return false;

            if (!device.ManagerReady)
            {
                EnsureManager(now);
                return false;
            }

            ApplyPose(now);
            return true;
        }

        private void EnsureManager(double now)
        {
            // A search of the scene, so not every frame. A manager in the scene initialises
            // itself as soon as the plugin runs; there is nothing to do but wait for it.
            if (now >= nextManagerLook)
            {
                nextManagerLook = now + ManagerLookInterval;
                managerPresent = device.ManagerPresent;
            }

            if (managerPresent)
            {
                if (double.IsNegativeInfinity(waitingForManagerSince)) waitingForManagerSince = now;
                if (!managerWarned && now - waitingForManagerSince > SettleSeconds)
                {
                    managerWarned = true;
                    Debug.LogWarning("[ControllerHands] The scene's OVRManager has not initialised (is its object active and the component enabled?). " +
                                     "No hand is drawn on the controllers until it has.", this);
                }
                return;
            }

            if (createManagerIfMissing)
            {
                if (managerCreated) return;
                managerCreated = true;
                device.CreateManager(transform);
                managerPresent = true;
                Debug.Log("[ControllerHands] The scene has no OVRManager; added one with the SDK's defaults, because the hands on the " +
                          "controllers need the input state it refreshes. Put an OVRManager in the scene to choose its settings.", this);
            }
            else if (!managerWarned)
            {
                managerWarned = true;
                Debug.LogWarning("[ControllerHands] The scene has no OVRManager and this component is set not to add one: " +
                                 "no hand is drawn on the controllers.", this);
            }
        }

        private void ApplyPose(double now)
        {
            if (!poseTaken)
            {
                poseBefore = device.PoseType;
                poseTaken = true;
            }

            OVRManager.ControllerDrivenHandPosesType wanted = ToMeta(pose);
            if (device.PoseType != wanted)
            {
                device.PoseType = wanted;
                poseAppliedTime = now;
                refusalWarned = false;
                Debug.Log($"[ControllerHands] Hand poses from controller data: {wanted} (the manager had {poseBefore}).", this);
            }
            else if (double.IsNegativeInfinity(poseAppliedTime))
            {
                poseAppliedTime = now;
            }

            // The manager passes the setting on in its next Update; a runtime that cannot do
            // this says so only by not having done it.
            if (!refusalWarned && now - poseAppliedTime > SettleSeconds && !device.PosesAccepted)
            {
                refusalWarned = true;
                Debug.LogWarning("[ControllerHands] The runtime does not report hand poses from controller data as on. " +
                                 "This headset, its system software or this way of running the app (the editor over Link, for one) does not support it: " +
                                 "no hand will be drawn on the controllers.", this);
            }
        }

        private void RestorePose()
        {
            if (!poseTaken) return;
            poseTaken = false;
            poseAppliedTime = double.NegativeInfinity;
            if (device.ManagerReady) device.PoseType = poseBefore;
        }

        // --- One side -------------------------------------------------------

        private void Step(Handedness hand, bool ready, double now)
        {
            Side wiring = Wiring(hand);
            SideState state = State(hand);

            var inputs = new ControllerHandInputs
            {
                switchedOn = showControllerHands,
                platformReady = ready,
                pose = pose,
                controllerInUse = wiring.controller != null && wiring.controller.activeInHierarchy,
            };

            if (ready && inputs.controllerInUse)
            {
                inputs.trackedByXrHands = device.TrackedByXrHands(hand);
                inputs.controllerInHand = device.ControllerInHand(hand);
                inputs.handPoseValid = state.hand != null && state.hand.activeInHierarchy && device.HandPoseValid(state.hand);
            }

            state.policy.HideDelay = hideDelay;
            ControllerHandVisibility show = state.policy.Decide(inputs, now);
            Apply(hand, wiring, state, show);
            Report(hand, state, inputs, now);
        }

        private void Apply(Handedness hand, Side wiring, SideState state, ControllerHandVisibility show)
        {
            if (show.runHand && !state.built) Build(hand, wiring, state);

            SetActive(state.hand, show.runHand);
            if (show.runHand) ApplyLook(state);

            bool deviceController = show.deviceController && state.controllerAnchor != null;
            if (deviceController)
            {
                Pose controllerPose = device.ControllerPose(hand);
                state.controllerAnchor.transform.SetLocalPositionAndRotation(controllerPose.position, controllerPose.rotation);
            }
            SetActive(state.controllerAnchor, deviceController);

            // The rig's visual goes only when something stands in for it: Meta's model, or,
            // for a natural hand, the hand itself. A controller that cannot be drawn Meta's
            // way is still better drawn than missing.
            bool standIn = show.hand && (deviceController || !show.deviceController);
            HideRigVisual(wiring, state, !show.rigController && standIn);

            show.deviceController = deviceController;
            show.rigController = !state.rigVisualHidden;
            state.shown = show;
        }

        private void Build(Handedness hand, Side wiring, SideState state)
        {
            state.built = true;
            Transform space = TrackingSpace;

            if (wiring.handPrefab != null)
            {
                // The variant places its own root from the runtime's hand pose, in its parent's space.
                state.hand = Instantiate(wiring.handPrefab, space, false);
                state.hand.name = $"Controller Hand {hand}";

                // What the prefab came with, for a scene that wants Meta's solid hand.
                state.handRenderers = state.hand.GetComponentsInChildren<Renderer>(true);
                state.ownMaterials = new Material[state.handRenderers.Length];
                state.ownShadows = new UnityEngine.Rendering.ShadowCastingMode[state.handRenderers.Length];
                for (int i = 0; i < state.handRenderers.Length; i++)
                {
                    state.ownMaterials[i] = state.handRenderers[i].sharedMaterial;
                    state.ownShadows[i] = state.handRenderers[i].shadowCastingMode;
                }
            }
            else
            {
                Debug.LogWarning($"[ControllerHands] No hand prefab for the {hand.ToString().ToLowerInvariant()} side: " +
                                 "run ERUPT > XR Rig > Add Controller Hands on this rig.", this);
            }

            if (controllerPrefab != null)
            {
                // Built inactive, so that the model learns its side before its first frame.
                state.controllerAnchor = new GameObject($"Controller Hand {hand} Controller");
                state.controllerAnchor.SetActive(false);
                state.controllerAnchor.transform.SetParent(space, false);
                GameObject model = Instantiate(controllerPrefab, state.controllerAnchor.transform, false);
                model.name = controllerPrefab.name;
                device.ConfigureController(model, hand);
            }
        }

        // --- The look -------------------------------------------------------

        // The colours are read every frame, so they can be tuned while the app runs.
        private void ApplyLook(SideState state)
        {
            if (state.hand == null || state.handRenderers == null) return;

            Material wanted = translucentHands ? TranslucentMaterial() : null;
            if (wanted != null)
            {
                wanted.SetColor(FillColorId, fillColor);
                wanted.SetColor(OutlineColorId, outlineColor);
                wanted.SetFloat(OutlineSharpnessId, outlineSharpness);
            }

            if (state.look == wanted && state.lookSet) return;
            state.lookSet = true;
            state.look = wanted;

            for (int i = 0; i < state.handRenderers.Length; i++)
            {
                Renderer handRenderer = state.handRenderers[i];
                if (handRenderer == null) continue;
                handRenderer.sharedMaterial = wanted != null ? wanted : state.ownMaterials[i];

                // A hand that is mostly not there casts no shadow.
                handRenderer.shadowCastingMode = wanted != null ? UnityEngine.Rendering.ShadowCastingMode.Off : state.ownShadows[i];
            }

            // Meta's mesh renderer puts back the material it knows whenever it sees another.
            device.KeepHandMaterial(state.hand, wanted != null ? wanted : (state.ownMaterials.Length > 0 ? state.ownMaterials[0] : null));
        }

        // One material for both hands. Null when there is no shader for this render pipeline.
        private Material TranslucentMaterial()
        {
            if (translucentMaterial != null && translucentMaterial.shader == handShader) return translucentMaterial;

            if (handShader == null || !handShader.isSupported)
            {
                if (!shaderWarned)
                {
                    shaderWarned = true;
                    Debug.LogWarning(handShader == null
                        ? "[ControllerHands] No shader for the translucent hands (run ERUPT > XR Rig > Add Controller Hands): the hand prefab's own material is used."
                        : $"[ControllerHands] The shader '{handShader.name}' is not supported by this project's render pipeline: the hand prefab's own material is used.", this);
                }
                return null;
            }

            if (translucentMaterial != null) Destroy(translucentMaterial);
            translucentMaterial = new Material(handShader) { name = "Controller Hand (translucent)" };
            return translucentMaterial;
        }

        private static void HideRigVisual(Side wiring, SideState state, bool hide)
        {
            if (wiring.controllerVisual == null)
            {
                state.rigVisualHidden = false;
                return;
            }

            if (hide && !state.rigVisualHidden)
            {
                state.rigVisualWasActive = wiring.controllerVisual.activeSelf;
                state.rigVisualHidden = true;
                wiring.controllerVisual.SetActive(false);
            }
            else if (!hide && state.rigVisualHidden)
            {
                state.rigVisualHidden = false;
                wiring.controllerVisual.SetActive(state.rigVisualWasActive);
            }
        }

        private void StandDown(Handedness hand)
        {
            SideState state = State(hand);
            state.policy.Reset();
            SetActive(state.hand, false);
            SetActive(state.controllerAnchor, false);
            HideRigVisual(Wiring(hand), state, false);
            state.shown = new ControllerHandVisibility { rigController = true, state = ControllerHandState.SwitchedOff };
        }

        private static void DestroyBuilt(SideState state)
        {
            if (state.hand != null) Destroy(state.hand);
            if (state.controllerAnchor != null) Destroy(state.controllerAnchor);
            state.hand = null;
            state.controllerAnchor = null;
            state.handRenderers = null;
            state.ownMaterials = null;
            state.ownShadows = null;
            state.look = null;
            state.lookSet = false;
            state.built = false;
        }

        private static void SetActive(GameObject target, bool active)
        {
            if (target != null && target.activeSelf != active) target.SetActive(active);
        }

        // --- The log --------------------------------------------------------

        // None of this can be seen in the editor, so the headset's log has to say why a hand
        // is or is not there: one line per side whenever the reason changes.
        private void Report(Handedness hand, SideState state, in ControllerHandInputs inputs, double now)
        {
            ControllerHandState current = state.shown.state;

            // In the editor the plugin never runs, and a line per play that says so is noise.
            bool nothingToSay = current == ControllerHandState.PlatformNotReady && Application.isEditor && !device.PluginReady;

            if (state.logged != current && now >= state.nextLogTime && !nothingToSay)
            {
                state.logged = current;
                state.nextLogTime = now + LogInterval;
                string detail = inputs.platformReady ? " (" + device.Describe(hand, state.hand) + ")" : string.Empty;
                Debug.Log($"[ControllerHands] {hand}: {Explain(current)}{detail}", this);
            }

            // The case to hear about: with these poses on, XR Hands may start to report the
            // hand on the controller as a tracked hand. The rig would then draw it, and
            // anything that takes "tracked" to mean "a bare hand" would be wrong.
            bool overlap = current == ControllerHandState.DrawnByTrackedHands && inputs.controllerInHand;
            if (!overlap)
            {
                state.overlapSince = double.NegativeInfinity;
            }
            else
            {
                if (double.IsNegativeInfinity(state.overlapSince)) state.overlapSince = now;
                if (!state.overlapWarned && now - state.overlapSince > SettleSeconds)
                {
                    state.overlapWarned = true;
                    Debug.LogWarning($"[ControllerHands] {hand}: XR Hands reports a tracked hand while the controller is held. " +
                                     "The rig's hand visual draws that hand, so this component stands down and draws none. " +
                                     "Hand tracking now also answers for the hand on the controller.", this);
                }
            }
        }

        private static string Explain(ControllerHandState state)
        {
            switch (state)
            {
                case ControllerHandState.SwitchedOff: return "off (the component's switch)";
                case ControllerHandState.PlatformNotReady: return "waiting for the Meta plugin and an OVRManager";
                case ControllerHandState.ControllerNotInUse: return "no hand: the rig is not on this controller";
                case ControllerHandState.DrawnByTrackedHands: return "no hand: XR Hands tracks this hand and the rig draws it";
                case ControllerHandState.ControllerNotInHand: return "no hand: the headset does not report the controller as held";
                case ControllerHandState.NoHandPose: return "no hand: the controller is held, but there is no hand pose to draw";
                default: return "hand shown";
            }
        }
    }
}
