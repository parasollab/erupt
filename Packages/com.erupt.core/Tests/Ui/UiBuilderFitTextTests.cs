using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Erupt.Ui;

namespace Erupt.Ui.Tests
{
    /// <summary>
    /// <see cref="UiBuilder.FitText"/>: a line of text whose length is not known when its label
    /// is made stays inside the room it has. It is drawn smaller first, and cut short with an
    /// ellipsis only when the smallest size is not enough.
    /// </summary>
    public class UiBuilderFitTextTests
    {
        private Canvas canvas;

        [SetUp]
        public void SetUp() => canvas = UiBuilder.CreateWorldCanvas("panel", null, new Vector2(600f, 300f));

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(canvas.gameObject);

        private TextMeshProUGUI Label(string text, float width = 300f)
        {
            TextMeshProUGUI label = UiBuilder.CreateLabel("Name", canvas.transform, text, 24f);
            label.rectTransform.sizeDelta = new Vector2(width, 40f);
            UiBuilder.FitText(label);
            label.ForceMeshUpdate();
            return label;
        }

        [Test]
        public void TextThatFits_IsDrawnAsItWas()
        {
            TextMeshProUGUI label = Label("Resize Cube");
            Assert.AreEqual(24f, label.fontSize, 0.01f);
            Assert.IsFalse(label.isTextTruncated);
        }

        [Test]
        public void TextThatIsTooLong_IsDrawnSmaller_AndIsAllThere()
        {
            const string name = "Resize Workbench_Combined_low_1";
            TextMeshProUGUI label = Label(name);
            Assert.Less(label.fontSize, 24f, "Drawn smaller, so that it fits.");
            Assert.GreaterOrEqual(label.fontSize, UiBuilder.SmallestFittedText);
            Assert.IsFalse(label.isTextTruncated, "Nothing of it is cut off.");
            Assert.AreEqual(name.Length, label.textInfo.characterCount);
            Assert.LessOrEqual(label.textBounds.size.x, 300f + 0.5f, "It stays inside its label.");
        }

        [Test]
        public void TextThatDoesNotFitAtTheSmallestSize_IsCutShortWithAnEllipsis_NotLeftToRunOver()
        {
            TextMeshProUGUI label = Label("Resize " + new string('W', 80));
            Assert.AreEqual(UiBuilder.SmallestFittedText, label.fontSize, 0.01f);
            Assert.IsTrue(label.isTextTruncated);
            Assert.AreEqual(TextOverflowModes.Ellipsis, label.overflowMode);
            Assert.LessOrEqual(label.textBounds.size.x, 300f + 0.5f);
        }

        // One line small enough to hold a long name cannot be read. With room for two lines the
        // name goes onto the second, between its parts, and is drawn much larger.
        [Test]
        public void ALongName_GoesOntoASecondLineBetweenItsParts_AndIsDrawnLargerThanOnOne()
        {
            const string name = "Workbench_Combined_low_1_from_the_scene";
            TextMeshProUGUI oneLine = Label("Resize " + name);

            TextMeshProUGUI twoLines = UiBuilder.CreateLabel("Name", canvas.transform, "Resize " + UiBuilder.Breakable(name), 24f);
            twoLines.rectTransform.sizeDelta = new Vector2(300f, 44f);
            UiBuilder.FitText(twoLines, wraps: true);
            twoLines.ForceMeshUpdate();

            Assert.AreEqual(2, twoLines.textInfo.lineCount);
            Assert.IsFalse(twoLines.isTextTruncated, "All of the name is there.");
            Assert.Greater(twoLines.fontSize, oneLine.fontSize + 3f, "And it can be read.");
            Assert.LessOrEqual(twoLines.textBounds.size.x, 300f + 0.5f);
            Assert.LessOrEqual(twoLines.textBounds.size.y, 44f + 0.5f);
            // The line ends after an underscore, not in the middle of a part of the name.
            TMP_LineInfo first = twoLines.textInfo.lineInfo[0];
            char lastShown = twoLines.textInfo.characterInfo[first.lastVisibleCharacterIndex].character;
            Assert.AreEqual('_', lastShown);

            Assert.AreEqual(name, UiBuilder.Unbroken(UiBuilder.Breakable(name)));
            Assert.AreEqual("Cube", UiBuilder.Breakable("Cube"), "A name with nothing to break at is left as it is.");
            Assert.IsNull(UiBuilder.Breakable(null));

            // A short name is on one line at its own size, as before.
            twoLines.text = "Resize Cube";
            twoLines.ForceMeshUpdate();
            Assert.AreEqual(1, twoLines.textInfo.lineCount);
            Assert.AreEqual(24f, twoLines.fontSize, 0.01f);
        }

        [Test]
        public void ALabelThatWasGivenASize_KeepsItAsItsLargest_AndFittingTwiceChangesNothing()
        {
            TextMeshProUGUI label = UiBuilder.CreateLabel("Name", canvas.transform, "Hide", 20f);
            UiBuilder.FitText(label, sideMargin: 8f);
            UiBuilder.FitText(label, sideMargin: 8f);
            Assert.AreEqual(20f, label.fontSizeMax);
            Assert.AreEqual(new Vector4(8f, 0f, 8f, 0f), label.margin);
            UiBuilder.FitText(label, smallest: 30f);
            Assert.AreEqual(20f, label.fontSizeMin, "Never larger than the label's own size.");
        }

        [Test]
        public void AButtonsText_IsFittedFromTheMomentItIsSetWhileTheAppRuns()
        {
            Button button = UiBuilder.CreateButton("Planner", canvas.transform, "Planner: —", new Vector2(300f, 60f));
            var label = button.GetComponentInChildren<TextMeshProUGUI>();
            Assert.IsFalse(label.enableAutoSizing, "A button that is made with its text is left as it was made.");

            UiBuilder.SetButtonText(button, "Planner: RRTConnectkConfigDefault_with_a_long_suffix");
            label.rectTransform.sizeDelta = Vector2.zero;   // stretched over the plate
            label.ForceMeshUpdate();
            Assert.IsTrue(label.enableAutoSizing);
            Assert.AreEqual(28f, label.fontSizeMax, "Its own size is the largest it is drawn at.");
            Assert.Less(label.fontSize, 28f);
            Assert.LessOrEqual(label.textBounds.size.x, 300f + 0.5f);

            // A cycle's choices may be any length, so its button is fitted from the start.
            Button cycle = UiBuilder.CreateCycle("Pipeline", canvas.transform, "Pipeline", new[] { "ompl", "pilz_industrial_motion_planner" }, 0,
                new Vector2(300f, 60f), _ => { });
            Assert.IsTrue(cycle.GetComponentInChildren<TextMeshProUGUI>().enableAutoSizing);
        }
    }
}
