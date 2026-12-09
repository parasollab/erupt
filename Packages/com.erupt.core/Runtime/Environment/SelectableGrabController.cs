using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit;
using System.Collections;
using Erupt.Interaction;

namespace Erupt.Environment
{
    /// <summary>
    /// Controls whether an object can be grabbed based on its selection state.
    /// Objects can only be grabbed when they are the current SelectionService selection.
    /// Once actively grabbed by an XRI interactor, the interactable stays enabled until
    /// the grab is released, even if the selection is cleared.
    /// </summary>
    public class SelectableGrabController : MonoBehaviour
    {
        private XRGrabInteractable grabInteractable;
        private SelectionService selection;
        private bool isSelected = false;
        private bool isGrabbed = false;
        private bool locked = false;
        private bool suspended = false;

        void Start()
        {
            grabInteractable = GetComponent<XRGrabInteractable>();
            if (grabInteractable == null)
            {
                Debug.LogError("SelectableGrabController requires XRGrabInteractable component");
                return;
            }

            grabInteractable.selectEntered.AddListener(OnGrabEntered);
            grabInteractable.selectExited.AddListener(OnGrabExited);

            // Subscribe to selection events
            selection = FindFirstObjectByType<SelectionService>();
            if (selection != null) selection.SelectionChanged += OnSelectionChanged;
            Erupt.Ui.PanelMover.AnyDraggingChanged += OnPanelCarried;

            // Check if this object is already selected (important for newly created objects)
            // Use coroutine to ensure all components are initialized
            StartCoroutine(CheckInitialSelectionStateNextFrame());
        }

        IEnumerator CheckInitialSelectionStateNextFrame()
        {
            // Wait one frame to ensure all components are fully initialized
            yield return null;
            CheckInitialSelectionState();
        }

        void CheckInitialSelectionState()
        {
            isSelected = IsCurrent();
            UpdateGrabState();
        }

        void OnDestroy()
        {
            // Unsubscribe from events to prevent memory leaks
            if (selection != null) selection.SelectionChanged -= OnSelectionChanged;
            Erupt.Ui.PanelMover.AnyDraggingChanged -= OnPanelCarried;
            if (grabInteractable != null)
            {
                grabInteractable.selectEntered.RemoveListener(OnGrabEntered);
                grabInteractable.selectExited.RemoveListener(OnGrabExited);
            }
        }

        void OnGrabEntered(SelectEnterEventArgs args)
        {
            isGrabbed = true;
            UpdateGrabState();
        }

        void OnGrabExited(SelectExitEventArgs args)
        {
            isGrabbed = false;
            UpdateGrabState();
        }

        void OnSelectionChanged(ISelectable current)
        {
            isSelected = current != null && current.GameObject == gameObject;
            UpdateGrabState();
        }

        void OnPanelCarried()
        {
            if (Erupt.Ui.PanelMover.AnyDragging) isGrabbed = false;   // a grab that began with the same squeeze is dropped
            UpdateGrabState();
        }

        bool IsCurrent() => selection != null && selection.Current != null && selection.Current.GameObject == gameObject;

        void UpdateGrabState()
        {
            if (grabInteractable != null)
            {
                // Keep enabled while selected OR while actively held by an XRI interactor
                // Nor while a menu is being carried: the same squeeze would pick up whatever
                // is behind the menu, which XRI's ray passes through.
                grabInteractable.enabled = !locked && !suspended && !Erupt.Ui.PanelMover.AnyDragging && (isSelected || isGrabbed);
            }
        }

        /// <summary>
        /// While locked the object cannot be grabbed regardless of selection (the robot is
        /// carrying it). Disabling the interactable also drops any grab in progress.
        /// </summary>
        public void SetLocked(bool value)
        {
            locked = value;
            if (locked) isGrabbed = false;
            if (grabInteractable == null) grabInteractable = GetComponent<XRGrabInteractable>();
            UpdateGrabState();
        }

        /// <summary>True while a robot carries the object (<see cref="SetLocked"/>).</summary>
        public bool IsLocked => locked;

        /// <summary>True while something else is moving the object (<see cref="SetSuspended"/>).</summary>
        public bool IsSuspended => suspended;

        /// <summary>
        /// While suspended the object cannot be grabbed, and a grab in progress is dropped:
        /// something else is moving it by a handle (the arrows and rings round it), and the
        /// same squeeze must not also pick the object up. Whoever suspends it ends that again;
        /// the object is then grabbable as its selection says. Separate from
        /// <see cref="SetLocked"/>, so neither undoes the other.
        /// </summary>
        public void SetSuspended(bool value)
        {
            suspended = value;
            if (suspended) isGrabbed = false;
            if (grabInteractable == null) grabInteractable = GetComponent<XRGrabInteractable>();
            UpdateGrabState();
        }

        // Public method to force update grab state (useful for external calls)
        public void RefreshGrabState()
        {
            isSelected = IsCurrent();
            UpdateGrabState();
        }
    }
}
