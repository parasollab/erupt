using UnityEngine;
using UnityEngine.UI;
using Erupt.Ui;

namespace Erupt.Plugins.Correction
{
    /// <summary>
    /// Tier 3 "Rollouts" tab: step through the scene's rollouts, play or pause the one shown,
    /// move through it in time, set how fast the arm returns after a push, save the correction,
    /// start over. Seven interactive elements (Guidelines Part 8: ≤ 7). The correction itself is
    /// not made here: the user holds the robot's end effector, or moves an object, in the scene.
    /// </summary>
    public sealed class RolloutsTab
    {
        private static readonly Vector2 WideSize = new(420f, 56f);
        private static readonly Vector2 HalfSize = new(206f, 56f);
        private static readonly Vector2 SliderSize = new(420f, 72f);

        private readonly CorrectionPlugin plugin;
        private readonly RectTransform root;
        private readonly Button previousButton, nextButton, playButton, saveButton, resetButton;
        private readonly Slider timeSlider, recoverySlider;
        private readonly TMPro.TextMeshProUGUI titleLabel, promptLabel, noteLabel, statusLabel;
        private bool refreshing;
        private float shownDuration = -1f;

        public RolloutsTab(CorrectionPlugin plugin, RectTransform content)
        {
            this.plugin = plugin;
            root = content;

            var column = UiBuilder.CreateColumn("Rollouts", content, 8f);
            UiBuilder.Stretch(column.GetComponent<RectTransform>());
            Transform t = column.transform;

            titleLabel = UiBuilder.CreateLabel("Title", t, "", 22f);
            UiBuilder.FitText(titleLabel, sideMargin: 12f);   // a rollout is called what its file is called
            promptLabel = Wrapped(UiBuilder.CreateLabel("Prompt", t, "", 18f));
            noteLabel = Wrapped(UiBuilder.CreateLabel("Note", t, "", 18f));

            Transform steps = UiBuilder.CreateRow("Step", t).transform;
            previousButton = UiBuilder.CreateButton("Previous", steps, "Previous", HalfSize, plugin.Previous);
            nextButton = UiBuilder.CreateButton("Next", steps, "Next", HalfSize, plugin.Next);

            playButton = UiBuilder.CreateButton("Play", t, "Play", WideSize, plugin.TogglePlay);
            // The slider runs from the start of the rollout to its end; the label gives the seconds.
            timeSlider = UiBuilder.CreateSlider("Time", t, "Time", 0f, 1f, 0f, SliderSize, OnTime,
                share => $"{share * plugin.Duration:0.0} s of {plugin.Duration:0.0} s");
            recoverySlider = UiBuilder.CreateSlider("Recovery", t, "A correction blends back in",
                CorrectionPlugin.ShortestRecovery, CorrectionPlugin.LongestRecovery, plugin.RecoverySeconds, SliderSize,
                seconds => plugin.RecoverySeconds = seconds, seconds => $"{seconds:0.00} s", 0.25f);

            Transform ends = UiBuilder.CreateRow("Finish", t).transform;
            saveButton = UiBuilder.CreateButton("Save", ends, "Save correction", HalfSize, plugin.Save);
            resetButton = UiBuilder.CreateButton("Reset", ends, "Reset", HalfSize, plugin.ResetCorrection);

            statusLabel = Wrapped(UiBuilder.CreateLabel("Status", t, "", 18f));

            plugin.StateChanged += Refresh;
            Refresh();
        }

        public RectTransform Root => root;
        public int InteractiveElementCount => UiBuilder.CountInteractive(root);
        public Button PlayButton => playButton;
        public Button SaveButton => saveButton;
        public Slider TimeSlider => timeSlider;
        public string Status => statusLabel != null ? statusLabel.text : "";

        public void Dispose() => plugin.StateChanged -= Refresh;

        private static TMPro.TextMeshProUGUI Wrapped(TMPro.TextMeshProUGUI label)
        {
            label.enableWordWrapping = true;
            return label;
        }

        private void OnTime(float share)
        {
            // The slider following the replay is not the user asking for a time.
            if (!refreshing) plugin.Seek(share * plugin.Duration);
        }

        private void Refresh()
        {
            if (root == null) return;
            CorrectionSession session = plugin.ActiveSession;
            bool loaded = session != null && session.HasRollout;
            // While a push is held or easing back, the rollout is not to be swapped, saved or reset under it.
            bool busy = loaded && (session.HasLivePush || session.IsAdjusting);
            Rollout rollout = loaded ? session.Tracks.Rollout : null;

            titleLabel.text = loaded
                ? $"{session.Index + 1} of {plugin.RolloutCount}  ·  {rollout.DisplayName}"
                : plugin.RolloutCount > 0 ? $"{plugin.RolloutCount} rollouts" : "No rollouts in this scene";
            promptLabel.text = loaded ? rollout.prompt ?? "" : "";
            noteLabel.text = loaded ? rollout.note ?? "" : "";

            UiBuilder.SetInteractable(previousButton, plugin.RolloutCount > 1 && !busy);
            UiBuilder.SetInteractable(nextButton, plugin.RolloutCount > 1 && !busy);
            UiBuilder.SetButtonText(playButton, loaded && session.Player.IsPlaying ? "Pause" : "Play");
            UiBuilder.SetInteractable(playButton, loaded && !session.IsAdjusting);
            UiBuilder.SetInteractable(timeSlider, loaded && !session.IsAdjusting);
            UiBuilder.SetInteractable(saveButton, loaded && !busy && session.HasCorrection);
            UiBuilder.SetInteractable(resetButton, loaded && !busy && session.HasCorrection);

            refreshing = true;
            float share = loaded && plugin.Duration > 0f ? session.Player.Time / plugin.Duration : 0f;
            // The slider writes its label when its value changes. Another rollout has another
            // length at the same value, so the value is moved away first.
            if (!Mathf.Approximately(shownDuration, plugin.Duration))
            {
                shownDuration = plugin.Duration;
                timeSlider.value = share > 0.5f ? 0f : 1f;
            }
            if (!Mathf.Approximately(timeSlider.value, share)) timeSlider.value = share;
            refreshing = false;

            statusLabel.text = plugin.Status;
        }
    }
}
