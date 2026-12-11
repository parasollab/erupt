using UnityEngine;

namespace Erupt.Interaction.Backends
{
    /// <summary>How the hand drawn on a held controller is posed.</summary>
    public enum ControllerHandPose
    {
        /// <summary>The hand wraps the controller, and the controller is drawn in it.</summary>
        ConformingToController,

        /// <summary>The hand is posed as an empty hand would be, and no controller is drawn.</summary>
        Natural,
    }

    /// <summary>Why the hand on a controller is shown, or the one thing that keeps it from showing.</summary>
    public enum ControllerHandState
    {
        /// <summary>The switch on the component is off.</summary>
        SwitchedOff,

        /// <summary>The device's hand and controller data is not there: the editor, or a headset that is not ready yet.</summary>
        PlatformNotReady,

        /// <summary>The rig is not on this controller: the user put it down, or works with tracked hands.</summary>
        ControllerNotInUse,

        /// <summary>The hand that XR Hands tracks is this one, so the rig's hand visual already draws it.</summary>
        DrawnByTrackedHands,

        /// <summary>The device does not report the controller as held.</summary>
        ControllerNotInHand,

        /// <summary>The device has no pose for the hand on the controller.</summary>
        NoHandPose,

        /// <summary>The hand is drawn on the controller.</summary>
        Shown,
    }

    /// <summary>What one side's rule is given each frame. Plain facts: the rule reads no device.</summary>
    public struct ControllerHandInputs
    {
        /// <summary>The component's switch.</summary>
        public bool switchedOn;

        /// <summary>The device's hand and controller data can be read.</summary>
        public bool platformReady;

        /// <summary>Conforming to the controller, or natural.</summary>
        public ControllerHandPose pose;

        /// <summary>The rig's controller object is active: XRI has this side on its controller.</summary>
        public bool controllerInUse;

        /// <summary>XR Hands reports this hand as tracked, so the rig's hand visual draws it.</summary>
        public bool trackedByXrHands;

        /// <summary>The device reports the controller as held.</summary>
        public bool controllerInHand;

        /// <summary>The device has a pose for the hand on the controller this frame.</summary>
        public bool handPoseValid;
    }

    /// <summary>What one side shows.</summary>
    public struct ControllerHandVisibility
    {
        /// <summary>The hand object runs. It has to run to learn whether there is a hand to draw.</summary>
        public bool runHand;

        /// <summary>The hand is on show.</summary>
        public bool hand;

        /// <summary>The device maker's controller model is on show, at the pose the hand is shaped around.</summary>
        public bool deviceController;

        /// <summary>The rig's own controller visual is on show. Never together with <see cref="deviceController"/>.</summary>
        public bool rigController;

        /// <summary>Why.</summary>
        public ControllerHandState state;
    }

    /// <summary>
    /// Decides, for one side, whether the hand on the controller is shown and which controller
    /// model goes with it. It holds no device code, so it is the part of the feature that can
    /// be tested without a headset.
    /// </summary>
    /// <remarks>
    /// Three things must never happen, and each is a rule here rather than a consequence of
    /// how the components happen to be wired. Two hands on one side: the hand stands down
    /// when the rig is on tracked hands, and when XR Hands reports the hand it would draw.
    /// Two controllers on one side: the rig's visual and the device maker's model are never
    /// shown together. A hand left hanging where a controller was: without the rig's
    /// controller object nothing is shown at all.
    ///
    /// The device's answers drop out for a frame now and then. Swapping the controller model
    /// for one frame is a flicker, so "held, with a pose" is kept for <see cref="HideDelay"/>
    /// after it was last true. Everything else acts at once.
    /// </remarks>
    public sealed class ControllerHandsPolicy
    {
        private double lastHeldTime = double.NegativeInfinity;

        /// <summary>Seconds the hand stays shown after the device last reported it held with a pose.</summary>
        public float HideDelay { get; set; } = 0.25f;

        /// <summary>Forget that the hand was held, so that the next answer is not carried over a gap.</summary>
        public void Reset() => lastHeldTime = double.NegativeInfinity;

        /// <summary>What to show now. <paramref name="now"/> is a clock in seconds that never runs backward.</summary>
        public ControllerHandVisibility Decide(in ControllerHandInputs inputs, double now)
        {
            // Not this component's business at all: the rig stays exactly as it is without it.
            if (!inputs.switchedOn) return Standing(ControllerHandState.SwitchedOff, false);
            if (!inputs.platformReady) return Standing(ControllerHandState.PlatformNotReady, false);
            if (!inputs.controllerInUse) return Standing(ControllerHandState.ControllerNotInUse, false);

            // The rig's hand visual draws whatever XR Hands tracks, whichever mode XRI is in.
            if (inputs.trackedByXrHands) return Standing(ControllerHandState.DrawnByTrackedHands, false);

            bool held = inputs.controllerInHand && inputs.handPoseValid;
            if (held) lastHeldTime = now;

            if (!held && now - lastHeldTime > Mathf.Max(0f, HideDelay))
            {
                return Standing(inputs.controllerInHand
                    ? ControllerHandState.NoHandPose
                    : ControllerHandState.ControllerNotInHand, true);
            }

            // A natural hand is not shaped around the controller, so none is drawn in it.
            return new ControllerHandVisibility
            {
                runHand = true,
                hand = true,
                deviceController = inputs.pose == ControllerHandPose.ConformingToController,
                rigController = false,
                state = ControllerHandState.Shown,
            };
        }

        private ControllerHandVisibility Standing(ControllerHandState state, bool runHand)
        {
            if (!runHand) Reset();
            return new ControllerHandVisibility { runHand = runHand, rigController = true, state = state };
        }
    }
}
