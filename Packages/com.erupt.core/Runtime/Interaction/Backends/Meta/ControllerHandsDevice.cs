using UnityEngine;
using UnityEngine.XR.Hands;

namespace Erupt.Interaction.Backends
{
    /// <summary>
    /// What <see cref="ControllerHands"/> asks of the headset. The one implementation that
    /// ships reads the Meta XR Core SDK; a test supplies its own, because none of this has an
    /// answer in the editor.
    /// </summary>
    internal interface IControllerHandsDevice
    {
        /// <summary>The Meta plugin runs: there is a headset behind the calls below.</summary>
        bool PluginReady { get; }

        /// <summary>An <see cref="OVRManager"/> is initialised. It is what refreshes the SDK's input state every frame.</summary>
        bool ManagerReady { get; }

        /// <summary>The scene holds an <see cref="OVRManager"/>, initialised or not.</summary>
        bool ManagerPresent { get; }

        /// <summary>Add an <see cref="OVRManager"/> with the SDK's defaults under <paramref name="parent"/>.</summary>
        void CreateManager(Transform parent);

        /// <summary>The manager's setting for hand poses made from controller data.</summary>
        OVRManager.ControllerDrivenHandPosesType PoseType { get; set; }

        /// <summary>The runtime reports that it makes hand poses from controller data.</summary>
        bool PosesAccepted { get; }

        /// <summary>The headset reports this side's controller as held.</summary>
        bool ControllerInHand(Handedness side);

        /// <summary>This side's controller in tracking space, as the SDK's own rig places its controller model.</summary>
        Pose ControllerPose(Handedness side);

        /// <summary>The hand object has a pose it would draw this frame.</summary>
        bool HandPoseValid(GameObject hand);

        /// <summary>XR Hands reports this side's hand as tracked.</summary>
        bool TrackedByXrHands(Handedness side);

        /// <summary>Set an instance of the SDK's controller prefab to this side, shown only while held.</summary>
        void ConfigureController(GameObject instance, Handedness side);

        /// <summary>
        /// Tell the hand object which material is its own now. The SDK's mesh renderer puts
        /// back the material it knows whenever the renderer shows another.
        /// </summary>
        void KeepHandMaterial(GameObject hand, Material material);

        /// <summary>The raw answers behind this side's state, for the log.</summary>
        string Describe(Handedness side, GameObject hand);
    }

    /// <summary>The Meta XR Core SDK behind <see cref="IControllerHandsDevice"/>.</summary>
    internal sealed class MetaControllerHandsDevice : IControllerHandsDevice
    {
        private XRHandSubsystem handSubsystem;

        public bool PluginReady => OVRPlugin.initialized;

        public bool ManagerReady => OVRManager.OVRManagerinitialized && OVRManager.instance != null;

        public bool ManagerPresent =>
            OVRManager.instance != null ||
            Object.FindAnyObjectByType<OVRManager>(FindObjectsInactive.Include) != null;

        public void CreateManager(Transform parent)
        {
            var holder = new GameObject("OVRManager (controller hands)");
            holder.transform.SetParent(parent, false);
            holder.AddComponent<OVRManager>();
        }

        public OVRManager.ControllerDrivenHandPosesType PoseType
        {
            get => OVRManager.instance != null
                ? OVRManager.instance.controllerDrivenHandPosesType
                : OVRManager.ControllerDrivenHandPosesType.None;
            set
            {
                // The manager applies a change of this field in its next Update.
                if (OVRManager.instance != null) OVRManager.instance.controllerDrivenHandPosesType = value;
            }
        }

        public bool PosesAccepted => OVRPlugin.IsControllerDrivenHandPosesEnabled();

        public bool ControllerInHand(Handedness side) =>
            OVRInput.GetControllerIsInHandState(Hand(side)) == OVRInput.ControllerInHandState.ControllerInHand;

        public Pose ControllerPose(Handedness side)
        {
            OVRInput.Controller controller = Controller(side);
            return new Pose(OVRInput.GetLocalControllerPosition(controller), OVRInput.GetLocalControllerRotation(controller));
        }

        // What OVRMeshRenderer draws: a valid pose the runtime is confident of. For OVRHand
        // "valid" already includes its show state, here "only while the controller is held".
        public bool HandPoseValid(GameObject hand) =>
            hand != null && hand.TryGetComponent(out OVRHand ovrHand) && ovrHand.IsDataValid && ovrHand.IsDataHighConfidence;

        public bool TrackedByXrHands(Handedness side)
        {
            if (!HandSubsystemLocator.TryGet(ref handSubsystem)) return false;
            return side == Handedness.Left ? handSubsystem.leftHand.isTracked : handSubsystem.rightHand.isTracked;
        }

        public void ConfigureController(GameObject instance, Handedness side)
        {
            var helper = instance.GetComponentInChildren<OVRControllerHelper>(true);
            if (helper == null)
            {
                Debug.LogWarning($"[ControllerHands] '{instance.name}' has no OVRControllerHelper: it is not Meta's OVRControllerPrefab, " +
                                 "and nothing will switch its models to the controller that is held.");
                return;
            }

            helper.m_controller = Controller(side);
            helper.m_showState = OVRInput.InputDeviceShowState.ControllerInHand;
        }

        public void KeepHandMaterial(GameObject hand, Material material)
        {
            if (hand != null && material != null && hand.TryGetComponent(out OVRMeshRenderer meshRenderer))
                meshRenderer.SetMaterial(material);
        }

        public string Describe(Handedness side, GameObject hand)
        {
            OVRHand ovrHand = null;
            if (hand != null) hand.TryGetComponent(out ovrHand);
            string handText = ovrHand == null
                ? "no hand object"
                : $"hand tracked {ovrHand.IsTracked}, valid {ovrHand.IsDataValid}, confident {ovrHand.IsDataHighConfidence}";

            return $"controller connected {OVRInput.IsControllerConnected(Controller(side))}, " +
                   $"in-hand state {OVRInput.GetControllerIsInHandState(Hand(side))}, {handText}, " +
                   $"hand skeleton: runtime {OVRPlugin.HandSkeletonVersion} / project {OVRRuntimeSettings.Instance.HandSkeletonVersion}, " +
                   $"runtime poses from controllers {OVRPlugin.IsControllerDrivenHandPosesEnabled()} " +
                   $"(natural {OVRPlugin.AreControllerDrivenHandPosesNatural()}), " +
                   $"XR Hands tracked {TrackedByXrHands(side)}";
        }

        private static OVRInput.Hand Hand(Handedness side) =>
            side == Handedness.Left ? OVRInput.Hand.HandLeft : OVRInput.Hand.HandRight;

        private static OVRInput.Controller Controller(Handedness side) =>
            side == Handedness.Left ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch;
    }
}
