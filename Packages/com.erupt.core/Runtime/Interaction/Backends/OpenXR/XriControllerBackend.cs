using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Haptics;
using Erupt.Interaction;

namespace Erupt.Interaction.Backends
{
    /// <summary>
    /// OpenXR controller backend: trigger selects, grip drags, thumbstick Y jogs, the Menu
    /// button and the face button nearest the thumb activate.
    /// </summary>
    /// <remarks>
    /// This is the only class in the migrated path that touches input actions. It applies
    /// no deadzone and no smoothing — both are Router policy per Guidelines Part 3, and
    /// the Controller profile carries the 0.18 deadzone the old script applied inline so
    /// the feel is unchanged.
    ///
    /// Activate has two buttons because the first is hard to reach for someone who has never
    /// held the controller. The Menu button is small and flush, cannot be seen with the
    /// headset on, and has no touch sensor, so the hand drawn on the controller cannot show
    /// a thumb on it. The lower face button (X on the left controller) is raised, is the one
    /// nearest the resting thumb, and has a touch sensor: the user is told to move the thumb
    /// until they see it on the button, and to press. The upper one is left to the scene.
    /// </remarks>
    public class XriControllerBackend : InteractionSourceBehaviour, IHapticOutput
    {
        [Header("Identity")]
        [Tooltip("Stable id carried on every sample. Use \"left\" or \"right\".")]
        [SerializeField] private string sourceId = "right";

        [Header("Pose")]
        [Tooltip("Transform the ray originates from. Defaults to this transform.")]
        [SerializeField] private Transform rayOrigin;

        [Header("Input Actions")]
        [SerializeField] private InputActionProperty selectAction;
        [SerializeField] private InputActionProperty gripAction;
        [SerializeField] private InputActionProperty axisAction;
        [SerializeField] private InputActionProperty activateAction;

        [Tooltip("Also raise Activate on the lower face button of the controller the activate action is bound to: X on the left controller, A on the right. " +
                 "The Menu button is small, flush and has no touch sensor; the face button is found by feel, and the hand drawn on the controller shows the thumb on it. " +
                 "A backend without an activate action gets no second button. Off = the activate action only.")]
        [SerializeField] private bool activateOnFaceButton = true;

        [Header("Haptics")]
        [Tooltip("This controller's haptic output. Empty = the \"Haptic Device\" action of the map the select action's map " +
                 "extends (\"XRI Right Interaction\" -> \"XRI Right\"), which is how the XRI default input actions are laid out.")]
        [SerializeField] private InputActionProperty hapticAction;

        private HapticControlActionManager hapticManager;
        private InputAction resolvedHapticAction;
        private bool hapticActionResolved;

        private InputAction faceButtonAction;

        private bool wasSelectPressed;
        private bool wasGripPressed;
        private bool isDragging;

        public override Modality Modality => Modality.Controller;

        public override Capability Capabilities =>
            Capability.Ray | Capability.Grip | Capability.Thumbstick | Capability.Haptics | Capability.Precision;

        public override InteractionSample Current => BuildSample();

        private Transform Origin => rayOrigin != null ? rayOrigin : transform;

        /// <summary>The id on every sample this controller emits ("left" or "right").</summary>
        public string SourceId => sourceId;

        /// <summary>Also raise Activate on the lower face button (X, or A) of the activate action's controller.</summary>
        public bool ActivateOnFaceButton
        {
            get => activateOnFaceButton;
            set
            {
                if (activateOnFaceButton == value) return;
                activateOnFaceButton = value;
                if (isActiveAndEnabled) BindFaceButton();
            }
        }

        /// <summary>The action that raises Activate (a scene wires it in the inspector; a test here).</summary>
        internal InputActionProperty ActivateAction
        {
            get => activateAction;
            set
            {
                activateAction = value;
                if (isActiveAndEnabled)
                {
                    EnableAction(activateAction);
                    BindFaceButton();
                }
            }
        }

        /// <summary>
        /// The lower face button of the controller an action is bound to, as a binding path:
        /// the control with the PrimaryButton usage (X on a left Touch controller, A on a
        /// right one) on the hand the action's first hand-specific binding names. Null when
        /// the action names no hand: there is then no telling which controller is meant, and
        /// a button on both would raise Activate twice.
        /// </summary>
        internal static string FaceButtonPath(InputAction activate)
        {
            if (activate == null) return null;
            foreach (InputBinding binding in activate.bindings)
            {
                string path = binding.effectivePath;
                if (string.IsNullOrEmpty(path)) continue;
                if (path.Contains("{LeftHand}")) return "<XRController>{LeftHand}/{PrimaryButton}";
                if (path.Contains("{RightHand}")) return "<XRController>{RightHand}/{PrimaryButton}";
            }
            return null;
        }

        private void Awake()
        {
            // A refusal caused by this controller is answered on this controller.
            if (GetComponent<RefusalHaptics>() == null) gameObject.AddComponent<RefusalHaptics>();
        }

        /// <summary>Pulse this controller. Does nothing when it has no haptic action.</summary>
        public void SendHapticImpulse(float amplitude, float seconds)
        {
            InputAction action = HapticAction();
            if (action == null) return;
            hapticManager ??= new HapticControlActionManager();
            hapticManager.GetChannelGroup(action)?.GetChannel()?.SendHapticImpulse(amplitude, seconds);
        }

        private InputAction HapticAction()
        {
            if (hapticActionResolved) return resolvedHapticAction;
            hapticActionResolved = true;

            if (hapticAction.reference != null || (hapticAction.action != null && hapticAction.action.bindings.Count > 0))
                return resolvedHapticAction = hapticAction.action;

            // The XRI default actions keep a controller's haptic output in the map its
            // interaction map is named after: "XRI Right Interaction" next to "XRI Right".
            InputActionMap map = selectAction.action?.actionMap;
            InputActionAsset asset = map?.asset;
            if (asset == null) return null;
            foreach (InputActionMap candidate in asset.actionMaps)
            {
                if (candidate == map || !map.name.StartsWith(candidate.name, System.StringComparison.Ordinal)) continue;
                InputAction found = candidate.FindAction("Haptic Device") ?? candidate.FindAction("Haptic");
                if (found != null) return resolvedHapticAction = found;
            }
            return null;
        }

        private void OnEnable()
        {
            EnableAction(selectAction);
            EnableAction(gripAction);
            EnableAction(axisAction);
            EnableAction(activateAction);
            BindFaceButton();
        }

        // The second button is made here and not wired in a scene, so that every rig with an
        // activate action has it, and a rig that binds Activate to another hand gets that hand's.
        private void BindFaceButton()
        {
            faceButtonAction?.Dispose();
            faceButtonAction = null;
            if (!activateOnFaceButton) return;

            string path = FaceButtonPath(activateAction.action);
            if (path == null) return;
            faceButtonAction = new InputAction("Activate (face button)", InputActionType.Button, path);
            faceButtonAction.Enable();
        }

        private void OnDisable()
        {
            DisableAction(selectAction);
            DisableAction(gripAction);
            DisableAction(axisAction);
            DisableAction(activateAction);
            faceButtonAction?.Dispose();
            faceButtonAction = null;

            // A disabled backend must not leave an interactable mid-drag.
            if (isDragging)
            {
                EmitRaw(IntentKind.EndDrag, BuildSample(), CurrentRay());
                isDragging = false;
            }

            wasSelectPressed = false;
            wasGripPressed = false;
        }

        private void Update()
        {
            InteractionSample sample = BuildSample();
            Ray ray = CurrentRay();

            bool selectPressed = ReadPressed(selectAction);
            bool gripPressed = ReadPressed(gripAction);

            if (selectPressed && !wasSelectPressed)
                EmitRaw(IntentKind.Select, sample, ray);

            if (gripPressed && !wasGripPressed)
            {
                EmitRaw(IntentKind.BeginDrag, sample, ray);
                isDragging = true;
            }
            else if (isDragging && gripPressed)
            {
                EmitRaw(IntentKind.Drag, sample, ray);
            }
            else if (isDragging && !gripPressed)
            {
                EmitRaw(IntentKind.EndDrag, sample, ray);
                isDragging = false;
            }

            // Either button; both in one frame is still one Activate.
            if (ReadPressedThisFrame(activateAction) || (faceButtonAction != null && faceButtonAction.WasPressedThisFrame()))
                EmitRaw(IntentKind.Activate, sample, ray);

            // Raw axis. The deadzone the old script applied here now lives in the Router.
            Vector2 axis = ReadAxis(axisAction);
            if (axis != Vector2.zero)
                EmitRawAxis(sample, ray, axis);

            wasSelectPressed = selectPressed;
            wasGripPressed = gripPressed;
        }

        private InteractionSample BuildSample()
        {
            Transform origin = Origin;
            var pose = new Pose(origin.position, origin.rotation);
            // Controllers are either tracked or absent; there is no partial confidence.
            return new InteractionSample(Modality.Controller, 1f, Time.unscaledTimeAsDouble, pose, sourceId);
        }

        private Ray CurrentRay()
        {
            Transform origin = Origin;
            return new Ray(origin.position, origin.forward);
        }

        private static void EnableAction(InputActionProperty property) => property.action?.Enable();
        private static void DisableAction(InputActionProperty property) => property.action?.Disable();

        // IsPressed uses the actuation threshold and works for both the Button-typed
        // Activate action and the Value-typed Select (grip) action, whose
        // expectedControlType is empty in the XRI default asset.
        private static bool ReadPressed(InputActionProperty property) =>
            property.action != null && property.action.IsPressed();

        private static bool ReadPressedThisFrame(InputActionProperty property) =>
            property.action != null && property.action.WasPressedThisFrame();

        private static Vector2 ReadAxis(InputActionProperty property) =>
            property.action != null ? property.action.ReadValue<Vector2>() : Vector2.zero;
    }
}
