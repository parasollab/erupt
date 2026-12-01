using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Erupt.Ui;

namespace Erupt.App.Guide
{
    /// <summary>
    /// The guide's card: which step the user is at, what to do, with which control, and the
    /// button that starts the demonstration over. A world-space panel that stands beside the
    /// robot and turns to face the user. It only shows what <see cref="DemoGuide"/> gives it.
    /// </summary>
    /// <remarks>
    /// Built in code with <see cref="UiBuilder"/> like the tiers, and registered with the tier UI
    /// as a world widget, so it is hidden with them. Except for <b>Restart demo</b> it is a
    /// readout; its plate still takes the ray, so a press on the card never selects (or clears)
    /// what is behind it.
    /// </remarks>
    public class GuideCard : MonoBehaviour, IWorldWidget
    {
        public const string WidgetId = "erupt.app.guide-card";
        public const string RestartLabel = "Restart demo", ConfirmLabel = "Press again to restart";

        /// <summary>The card's size in canvas units (a thousandth of a metre each).</summary>
        public static readonly Vector2 Size = new(660f, 506f);

        /// <summary>The colour of everything that says "look here": the step marks, the key, the pointer.</summary>
        public static readonly Color Accent = new(1f, 0.78f, 0.24f, 1f);
        private static readonly Color Plate = new(0.09f, 0.10f, 0.12f, 0.94f);
        private static readonly Color Dim = new(1f, 1f, 1f, 0.28f);
        private static readonly Color BodyColor = new(0.86f, 0.88f, 0.92f, 1f);
        private static readonly Color NoticeColor = new(1f, 0.55f, 0.45f, 1f);
        private const float Margin = 26f;

        private Canvas canvas;
        private TextMeshProUGUI counter, title, body, key, how, note;
        private Image keyPlate;
        private readonly Image[] marks = new Image[GuideSteps.Count];
        private string laidOutKey;
        private float confirmUntil = float.NegativeInfinity;
        private bool confirmFirst;

        string IWorldWidget.Id => WidgetId;
        GameObject IWorldWidget.GameObject => gameObject;

        public Canvas Canvas => canvas;
        /// <summary>The button that starts the demonstration over.</summary>
        public Button RestartButton { get; private set; }
        /// <summary>Raised when the user has asked for the demonstration to start over (after the second press, where one is asked for).</summary>
        public event System.Action RestartRequested;

        public string Title => title != null ? title.text : "";
        public string Body => body != null ? body.text : "";
        public string Counter => counter != null ? counter.text : "";
        public string Key => key != null && keyPlate.gameObject.activeSelf ? key.text : "";
        public string How => how != null ? how.text : "";
        /// <summary>The line under the instruction: something that went wrong, a hint, the help line. Empty when there is none.</summary>
        public string Note => note != null ? note.text : "";

        private void Awake()
        {
            canvas = UiBuilder.CreateWorldCanvas("Guide", transform, Size);
            RectTransform plate = UiBuilder.CreatePanel("Plate", canvas.transform, Plate);
            UiBuilder.Stretch(plate);

            // A coloured edge along the top, so the card reads as the guide's and not as a menu.
            RectTransform edge = UiBuilder.CreatePanel("Edge", plate, Accent);
            Place(edge, 0f, 0f, Size.x, 8f);
            edge.GetComponent<Image>().raycastTarget = false;

            float y = 8f + 18f;
            counter = Text("Counter", plate, 25f, Accent, Margin, y, 280f, 34f);
            counter.fontStyle = FontStyles.Bold;
            // One mark per numbered step, at the right of the same row.
            const float markWidth = 34f, markGap = 8f;
            float marksLeft = Size.x - Margin - GuideSteps.Count * markWidth - (GuideSteps.Count - 1) * markGap;
            for (int i = 0; i < marks.Length; i++)
            {
                RectTransform mark = UiBuilder.CreatePanel($"Step {i + 1}", plate, Dim);
                Place(mark, marksLeft + i * (markWidth + markGap), y + 12f, markWidth, 10f);
                marks[i] = mark.GetComponent<Image>();
                marks[i].raycastTarget = false;
            }

            y += 34f + 10f;
            title = Text("Title", plate, 46f, Color.white, Margin, y, Size.x - 2f * Margin, 58f);
            title.fontStyle = FontStyles.Bold;

            y += 58f + 8f;
            body = Text("Body", plate, 30f, BodyColor, Margin, y, Size.x - 2f * Margin, 122f);
            body.enableWordWrapping = true;
            body.alignment = TextAlignmentOptions.TopLeft;

            y += 122f + 10f;
            RectTransform keyRect = UiBuilder.CreatePanel("Key", plate, Accent);
            Place(keyRect, Margin, y, 166f, 44f);
            keyPlate = keyRect.GetComponent<Image>();
            keyPlate.raycastTarget = false;
            key = UiBuilder.CreateLabel("Label", keyRect, "", 24f);
            UiBuilder.Stretch(key.rectTransform);
            key.color = new Color(0.10f, 0.08f, 0.02f, 1f);
            key.fontStyle = FontStyles.Bold;
            key.raycastTarget = false;
            how = Text("How", plate, 25f, Color.white, Margin + 166f + 14f, y - 10f, Size.x - 2f * Margin - 180f, 64f);
            how.enableWordWrapping = true;
            how.alignment = TextAlignmentOptions.MidlineLeft;

            y += 54f + 10f;
            note = Text("Note", plate, 25f, Accent, Margin, y, Size.x - 2f * Margin, 66f);
            note.enableWordWrapping = true;
            note.alignment = TextAlignmentOptions.TopLeft;

            var buttonSize = new Vector2(300f, 56f);
            RestartButton = UiBuilder.CreateButton("restart", plate, RestartLabel, buttonSize, OnRestartPressed);
            var rect = RestartButton.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0f);
            rect.anchoredPosition = new Vector2(-Margin, 20f);
            rect.sizeDelta = buttonSize;
            RestartButton.GetComponentInChildren<TextMeshProUGUI>().fontSize = 26f;
        }

        /// <summary>Show a step.</summary>
        /// <param name="note">The line under the instruction (a notice, a hint, the help line), or null.</param>
        /// <param name="isNotice">Whether that line says something went wrong (drawn in the warning colour).</param>
        public void Show(GuideText text, string note, bool isNotice)
        {
            if (canvas == null) return;
            counter.text = text.Number > 0 ? $"STEP {text.Number} OF {GuideSteps.Count}" : "";
            for (int i = 0; i < marks.Length; i++)
                marks[i].color = text.Number <= 0 ? Dim : i + 1 < text.Number ? Accent * new Color(1f, 1f, 1f, 0.55f) : i + 1 == text.Number ? Accent : Dim;
            title.text = text.Title ?? "";
            body.text = text.Body ?? "";
            bool hasKey = !string.IsNullOrEmpty(text.Key);
            keyPlate.gameObject.SetActive(hasKey);
            key.text = text.Key ?? "";
            how.text = hasKey ? text.How ?? "" : "";
            if (hasKey && key.text != laidOutKey)
            {
                laidOutKey = key.text;
                // The plate is as wide as the control's name; what to do with it starts after it.
                float width = Mathf.Max(120f, key.GetPreferredValues(key.text).x + 30f);
                RectTransform plate = keyPlate.rectTransform;
                plate.sizeDelta = new Vector2(width, plate.sizeDelta.y);
                RectTransform line = how.rectTransform;
                line.anchoredPosition = new Vector2(Margin + width + 14f, line.anchoredPosition.y);
                line.sizeDelta = new Vector2(Size.x - 2f * Margin - width - 14f, line.sizeDelta.y);
            }
            this.note.text = note ?? "";
            this.note.color = isNotice ? NoticeColor : Accent;
        }

        /// <summary>
        /// Whether the first press on <b>Restart demo</b> only asks for a second one. On while
        /// the user is in the middle of the tour, where a stray press would throw their work
        /// away; off once they are done, or when nothing can be lost.
        /// </summary>
        public bool ConfirmRestart
        {
            get => confirmFirst;
            set
            {
                confirmFirst = value;
                if (!value) EndConfirmation();
            }
        }

        /// <summary>Grey the restart button out (while a restart is under way).</summary>
        public void SetRestartEnabled(bool on)
        {
            if (RestartButton == null) return;
            UiBuilder.SetInteractable(RestartButton, on);
            if (!on) EndConfirmation();
        }

        private void OnRestartPressed()
        {
            if (confirmFirst && Time.unscaledTime > confirmUntil)
            {
                confirmUntil = Time.unscaledTime + 4f;
                UiBuilder.SetButtonText(RestartButton, ConfirmLabel);
                return;
            }
            EndConfirmation();
            RestartRequested?.Invoke();
        }

        private void EndConfirmation()
        {
            confirmUntil = float.NegativeInfinity;
            if (RestartButton != null) UiBuilder.SetButtonText(RestartButton, RestartLabel);
        }

        private void Update()
        {
            // A first press that was not followed up is forgotten.
            if (!float.IsNegativeInfinity(confirmUntil) && Time.unscaledTime > confirmUntil) EndConfirmation();
        }

        /// <summary>Put the card's centre at a point, turned (about the vertical only) to face a viewer.</summary>
        public void Stand(Vector3 centre, Vector3 viewer)
        {
            if (canvas == null) return;
            Vector3 away = Vector3.ProjectOnPlane(centre - viewer, Vector3.up);
            // A world canvas reads correctly when its +Z points away from the viewer.
            Quaternion facing = away.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(away.normalized, Vector3.up) : canvas.transform.rotation;
            canvas.transform.SetPositionAndRotation(centre, facing);
        }

        // ---- layout: every element by its distance from the card's top left corner ------------------

        private static void Place(RectTransform rect, float left, float top, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(left, -top);
            rect.sizeDelta = new Vector2(width, height);
        }

        private static TextMeshProUGUI Text(string name, Transform parent, float size, Color color, float left, float top, float width, float height)
        {
            TextMeshProUGUI label = UiBuilder.CreateLabel(name, parent, "", size);
            label.color = color;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            Place(label.rectTransform, left, top, width, height);
            return label;
        }
    }
}
