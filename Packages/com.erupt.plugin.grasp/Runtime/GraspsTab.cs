using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Erupt.Ui;

namespace Erupt.Plugins.Grasp
{
    /// <summary>
    /// Tier 3 "Grasps" tab: how many grasps to ask for, how good they have to be, whether the
    /// ones the arm cannot reach are shown, and what the active robot's grasp generator says.
    /// Three interactive elements. Nothing here is needed to grasp: the defaults work, and the
    /// grasps themselves are asked for and chosen on the object's menu.
    /// </summary>
    public sealed class GraspsTab
    {
        private static readonly Vector2 WideSize = new(420f, 56f);
        private static readonly Vector2 SliderSize = new(420f, 72f);

        private readonly GraspPlugin plugin;
        private readonly RectTransform root;
        private readonly TextMeshProUGUI statusLabel, resultLabel;

        public GraspsTab(GraspPlugin plugin, RectTransform content)
        {
            this.plugin = plugin;
            root = content;

            var column = UiBuilder.CreateColumn("Grasps", content, 8f);
            UiBuilder.Stretch(column.GetComponent<RectTransform>());
            Transform t = column.transform;

            statusLabel = Wrapped(UiBuilder.CreateLabel("Status", t, "", 18f));
            NumberSlider = UiBuilder.CreateSlider("Number", t, "Number of grasps",
                GraspPlugin.FewestGrasps, GraspPlugin.MostGrasps, plugin.NumberOfGrasps, SliderSize,
                value => plugin.NumberOfGrasps = Mathf.RoundToInt(value), value => $"{value:0}", 1f);
            ScoreSlider = UiBuilder.CreateSlider("Score", t, "Minimum score", 0f, GraspPlugin.HighestMinimumScore,
                plugin.MinimumScore, SliderSize, value => plugin.MinimumScore = value,
                value => value <= 0f ? "any" : $"{value:0.00}", 0.05f);
            UnreachableToggle = UiBuilder.CreateToggle("Unreachable", t, "Show unreachable grasps", plugin.ShowUnreachable,
                WideSize, on => plugin.ShowUnreachable = on);
            resultLabel = Wrapped(UiBuilder.CreateLabel("Result", t, "", 18f));

            plugin.StateChanged += Refresh;
            Refresh();
        }

        public RectTransform Root => root;
        public Slider NumberSlider { get; }
        public Slider ScoreSlider { get; }
        public Button UnreachableToggle { get; }
        public int InteractiveElementCount => UiBuilder.CountInteractive(root);
        public string Status => statusLabel != null ? statusLabel.text : "";
        public string Result => resultLabel != null ? resultLabel.text : "";

        public void Dispose() => plugin.StateChanged -= Refresh;

        private static TextMeshProUGUI Wrapped(TextMeshProUGUI label)
        {
            label.enableWordWrapping = true;
            return label;
        }

        private void Refresh()
        {
            if (root == null) return;
            statusLabel.text = plugin.GeneratorSummary;
            resultLabel.text = plugin.ResultSummary;
        }
    }
}
