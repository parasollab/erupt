using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Erupt.Ui
{
    /// <summary>
    /// Constructs world-space uGUI hierarchies in code.
    /// </summary>
    /// <remarks>
    /// Everything is world-space uGUI with TextMeshPro: screen-space canvases do not
    /// render in a headset, and UI Toolkit is not used.
    ///
    /// Text keeps TextMeshPro's default SDF material; nothing here assigns one.
    /// </remarks>
    public static class UiBuilder
    {
        public const float PixelsPerUnit = 1000f;

        /// <summary>
        /// Raised for every world canvas built here, so a platform backend can add the
        /// raycaster its input needs (XRI's tracked-device raycaster on OpenXR) without
        /// this assembly knowing about it.
        /// </summary>
        public static event System.Action<Canvas> CanvasCreated;

        public static Canvas CreateWorldCanvas(string name, Transform parent, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            if (parent != null) go.transform.SetParent(parent, false);

            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;

            var scaler = go.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = PixelsPerUnit / 10f;

            // A GraphicRaycaster is enough for mouse and for tests. XR ray interaction
            // additionally needs a tracked-device raycaster, which lives in the OpenXR
            // backend so this assembly stays platform-agnostic.
            go.AddComponent<GraphicRaycaster>();

            var rect = go.GetComponent<RectTransform>();
            rect.sizeDelta = size;
            rect.localScale = Vector3.one / PixelsPerUnit;

            // A thin collider on the UI layer, so the interaction router's physics ray
            // sees the panel and consumes the press instead of selecting (or clearing)
            // whatever the world has behind it. The router rejects UI-layer hits by design.
            var collider = go.AddComponent<BoxCollider>();
            collider.size = new Vector3(size.x, size.y, 1f);
            collider.isTrigger = true;
            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0) go.layer = uiLayer;

            CanvasCreated?.Invoke(canvas);
            return canvas;
        }

        /// <summary>
        /// Give a canvas made by <see cref="CreateWorldCanvas"/> another size (canvas units),
        /// and its press-consuming collider with it, whatever the canvas's pivot.
        /// </summary>
        public static void ResizeWorldCanvas(Canvas canvas, Vector2 size)
        {
            if (canvas == null) return;
            var rect = canvas.GetComponent<RectTransform>();
            rect.sizeDelta = size;
            if (!canvas.TryGetComponent(out BoxCollider collider)) return;
            collider.size = new Vector3(size.x, size.y, 1f);
            // The rect's centre in its own space: zero for a centred pivot.
            collider.center = new Vector3((0.5f - rect.pivot.x) * size.x, (0.5f - rect.pivot.y) * size.y, 0f);
        }

        /// <summary>
        /// The mark that says "this is where the panel is carried by": two columns of dots, as
        /// on the grip of a drawer. It takes no presses. Put it in the panel's title bar and
        /// hand both to <see cref="MakeMovable"/>.
        /// </summary>
        public static RectTransform CreateGrip(Transform parent)
        {
            const float dot = 5f, gap = 4f;
            var go = new GameObject("Grip", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(2f * dot + gap, 3f * dot + 2f * gap);
            for (int column = 0; column < 2; column++)
                for (int row = 0; row < 3; row++)
                {
                    RectTransform mark = CreatePanel("Dot", rect, Color.white);
                    mark.GetComponent<Image>().raycastTarget = false;
                    mark.anchorMin = mark.anchorMax = mark.pivot = Vector2.zero;
                    mark.sizeDelta = new Vector2(dot, dot);
                    mark.anchoredPosition = new Vector2(column * (dot + gap), row * (dot + gap));
                }
            return rect;
        }

        /// <summary>
        /// A long thin mark for a title bar that is nothing but a grip (the bar along the top of
        /// the tier 3 panel). It takes no presses.
        /// </summary>
        public static RectTransform CreateGripBar(Transform parent, Vector2 size)
        {
            RectTransform bar = CreatePanel("Grip", parent, Color.white);
            bar.GetComponent<Image>().raycastTarget = false;
            bar.anchorMin = bar.anchorMax = bar.pivot = new Vector2(0.5f, 0.5f);
            bar.sizeDelta = size;
            return bar;
        }

        /// <summary>
        /// Let the user carry a canvas made by <see cref="CreateWorldCanvas"/> by its title bar
        /// (<see cref="PanelMover"/>): with the drag every input source has, on the title bar
        /// and not on a control in it. Call it again with the new title bar when the panel is
        /// built anew; what the user has moved it by is kept.
        /// </summary>
        /// <param name="titleBar">The part of the panel it is carried by.</param>
        /// <param name="grip">The marks on it (<see cref="CreateGrip"/>), drawn brighter while a pointer is on the title bar.</param>
        public static PanelMover MakeMovable(Canvas canvas, RectTransform titleBar, RectTransform grip = null)
        {
            if (canvas == null) return null;
            if (!canvas.TryGetComponent(out PanelMover mover)) mover = canvas.gameObject.AddComponent<PanelMover>();
            mover.SetHandle(titleBar, grip != null ? grip.GetComponentsInChildren<Graphic>(true) : null);
            return mover;
        }

        /// <summary>
        /// A world-space canvas that only shows something: no raycaster and no collider, so
        /// rays pass through it to whatever is behind, and <see cref="CanvasCreated"/> is not
        /// raised for it. For readouts such as the refusal toast.
        /// </summary>
        public static Canvas CreateWorldReadout(string name, Transform parent, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            if (parent != null) go.transform.SetParent(parent, false);

            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;

            var scaler = go.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = PixelsPerUnit / 10f;

            var rect = go.GetComponent<RectTransform>();
            rect.sizeDelta = size;
            rect.localScale = Vector3.one / PixelsPerUnit;
            return canvas;
        }

        public static RectTransform CreatePanel(string name, Transform parent, Color background)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);

            var image = go.AddComponent<Image>();
            image.color = background;

            return go.GetComponent<RectTransform>();
        }

        public static HorizontalLayoutGroup CreateRow(string name, Transform parent, float spacing = 8f)
        {
            var rect = CreatePanel(name, parent, Color.clear);
            var layout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = spacing;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
            layout.childAlignment = TextAnchor.MiddleCenter;
            return layout;
        }

        public static VerticalLayoutGroup CreateColumn(string name, Transform parent, float spacing = 6f)
        {
            var rect = CreatePanel(name, parent, Color.clear);
            var layout = rect.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = spacing;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            layout.childAlignment = TextAnchor.UpperCenter;
            return layout;
        }

        public static TextMeshProUGUI CreateLabel(string name, Transform parent, string text, float fontSize = 28f)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);

            var label = go.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = fontSize;
            label.alignment = TextAlignmentOptions.Center;
            label.enableWordWrapping = false;

            return label;
        }

        /// <summary>The smallest a line of text is drawn before it is cut short (<see cref="FitText"/>).</summary>
        public const float SmallestFittedText = 12f;

        /// <summary>
        /// Keep text inside the room its label has. Text that is too long (the name of an
        /// object, a planner's name, a message from somewhere else) is drawn at the largest
        /// size at which it fits, down to <paramref name="smallest"/>, and only when it does
        /// not fit even then is it cut short, with an ellipsis. Text that fits is drawn as it
        /// was. Use it on every label whose text is not known when the label is made.
        /// </summary>
        /// <remarks>
        /// With <paramref name="wraps"/> the text may also go onto as many lines as the label
        /// is high enough for, which keeps a long name at a size that can be read: one line
        /// made small enough to hold forty characters cannot. The label needs a height of its
        /// own for that (a header, a button's plate); a label that takes its height from its
        /// text has nothing to fit into and simply wraps. Give a name its places to break with
        /// <see cref="Breakable"/>.
        /// </remarks>
        /// <param name="sideMargin">Room kept free at both ends, for a label whose plate it would otherwise touch; leaves a margin that is already set alone.</param>
        /// <param name="wraps">Whether the text may go onto further lines before it is drawn smaller.</param>
        public static void FitText(TextMeshProUGUI label, float smallest = SmallestFittedText, float sideMargin = 0f, bool wraps = false)
        {
            if (label == null) return;
            // The size the label has now is the size it has when its text fits.
            if (!label.enableAutoSizing) label.fontSizeMax = label.fontSize;
            label.fontSizeMin = Mathf.Min(smallest, label.fontSizeMax);
            label.enableAutoSizing = true;
            label.enableWordWrapping = wraps;
            label.overflowMode = TextOverflowModes.Ellipsis;
            if (sideMargin > 0f && label.margin == Vector4.zero) label.margin = new Vector4(sideMargin, 0f, sideMargin, 0f);
        }

        // A place where a line may be broken that shows nothing (a zero-width space).
        private const char BreakHere = '\u200B';

        /// <summary>
        /// A name with places to break it: text is broken at spaces and hyphens, and the names
        /// of objects have neither (<c>Workbench_Combined_low_1</c>). This puts an invisible
        /// break after every underscore and slash, so that a name which does not fit on one
        /// line goes onto the next between its parts and not in the middle of one. For what is
        /// shown; <see cref="Unbroken"/> gives the name back.
        /// </summary>
        public static string Breakable(string name)
        {
            if (string.IsNullOrEmpty(name) || (name.IndexOf('_') < 0 && name.IndexOf('/') < 0)) return name;
            var text = new System.Text.StringBuilder(name.Length + 8);
            for (int i = 0; i < name.Length; i++)
            {
                text.Append(name[i]);
                if ((name[i] == '_' || name[i] == '/') && i < name.Length - 1) text.Append(BreakHere);
            }
            return text.ToString();
        }

        /// <summary>A text as it was before <see cref="Breakable"/> gave it places to break.</summary>
        public static string Unbroken(string text) => string.IsNullOrEmpty(text) ? text : text.Replace(BreakHere.ToString(), "");

        // How far the text of a button stays from the ends of its plate once it is fitted.
        private const float ButtonTextMargin = 8f;

        /// <summary>The plate of a tier control: buttons, toggles, sliders.</summary>
        public static readonly Color ControlColor = new(0.16f, 0.17f, 0.20f, 0.94f);

        // A slider: the groove its handle runs in, the part of it up to the handle, the handle.
        private static readonly Color SliderGrooveColor = new(0.07f, 0.08f, 0.10f, 1f);
        private static readonly Color SliderFillColor = new(0.36f, 0.48f, 0.66f, 1f);
        private static readonly Color SliderHandleColor = new(0.92f, 0.94f, 0.97f, 1f);
        private const float SliderHandleWidth = 18f;

        public static Button CreateButton(string name, Transform parent, string text,
                                          Vector2 size, System.Action onClick = null)
        {
            var rect = CreatePanel(name, parent, ControlColor);
            rect.sizeDelta = size;

            var element = rect.gameObject.AddComponent<LayoutElement>();
            element.preferredWidth = size.x;
            element.preferredHeight = size.y;

            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = rect.GetComponent<Image>();

            var label = CreateLabel("Label", rect, text);
            Stretch(label.rectTransform);

            if (onClick != null) button.onClick.AddListener(() => onClick());
            return button;
        }

        /// <summary>
        /// A button that cycles through fixed choices, rendered as "label: value". One
        /// interactive element instead of a dropdown, which world-space uGUI lacks and
        /// which would cost two (open + pick).
        /// </summary>
        public static Button CreateCycle(string name, Transform parent, string label, string[] choices, int initial,
                                         Vector2 size, System.Action<int> onChanged)
        {
            int index = choices.Length == 0 ? -1 : Mathf.Clamp(initial, 0, choices.Length - 1);
            Button button = null;
            button = CreateButton(name, parent, Render(), size, () =>
            {
                if (choices.Length == 0) return;
                index = (index + 1) % choices.Length;
                SetButtonText(button, Render());
                onChanged?.Invoke(index);
            });
            // A choice may be any length (a planner's name).
            FitText(button.GetComponentInChildren<TextMeshProUGUI>(), sideMargin: ButtonTextMargin, wraps: true);
            return button;

            string Render() => index < 0 ? $"{label}: —" : $"{label}: {choices[index]}";
        }

        /// <summary>A two-state button, rendered as "label: on/off".</summary>
        public static Button CreateToggle(string name, Transform parent, string label, bool initial,
                                          Vector2 size, System.Action<bool> onChanged)
        {
            bool on = initial;
            Button button = null;
            button = CreateButton(name, parent, Render(), size, () =>
            {
                on = !on;
                SetButtonText(button, Render());
                onChanged?.Invoke(on);
            });
            return button;

            string Render() => $"{label}: {(on ? "on" : "off")}";
        }

        /// <summary>The keypad's key that takes back the last character.</summary>
        public const string KeypadDelete = "Del";
        private static readonly string[] KeypadKeys = { "1", "2", "3", "4", "5", "6", "7", "8", "9", ".", "0", KeypadDelete };

        /// <summary>The name of a keypad's button: <c>prefix_7</c>, <c>prefix_dot</c>, <c>prefix_delete</c>.</summary>
        public static string KeypadKeyName(string prefix, string key) =>
            key == "." ? $"{prefix}_dot" : key == KeypadDelete ? $"{prefix}_delete" : $"{prefix}_{key}";

        /// <summary>Twelve keys in four rows: the digits, a point and <see cref="KeypadDelete"/>. One entry control (Part 8).</summary>
        public static void CreateKeypad(string prefix, Transform column, System.Action<string> onKey)
        {
            for (int row = 0; row < KeypadKeys.Length / 3; row++)
            {
                Transform line = CreateRow($"{prefix}s{row + 1}", column).transform;
                for (int i = 0; i < 3; i++)
                {
                    string key = KeypadKeys[row * 3 + i];
                    CreateButton(KeypadKeyName(prefix, key), line, key, new Vector2(120f, 56f), () => onKey(key));
                }
            }
        }

        /// <summary>
        /// A slider for a value in a range, on one plate like a button: "label: value" above
        /// the groove the handle runs in. One interactive element (one <see cref="Selectable"/>).
        /// It is a uGUI <see cref="Slider"/>, so whatever presses and drags uGUI works it: the
        /// XR ray with the trigger held, a poke, the desktop mouse. A press anywhere on the
        /// plate puts the handle under the pointer; a drag moves it.
        /// </summary>
        /// <param name="format">How the value reads next to the label; two decimals when null.</param>
        /// <param name="step">The value moves in steps of this size from <paramref name="min"/>; zero leaves it continuous.</param>
        /// <param name="onChanged">Called with the new value each time it changes (never for the initial one).</param>
        public static Slider CreateSlider(string name, Transform parent, string label, float min, float max, float initial,
                                          Vector2 size, System.Action<float> onChanged,
                                          System.Func<float, string> format = null, float step = 0f)
        {
            var rect = CreatePanel(name, parent, ControlColor);
            rect.sizeDelta = size;

            var element = rect.gameObject.AddComponent<LayoutElement>();
            element.preferredWidth = size.x;
            element.preferredHeight = size.y;

            // The upper part reads "label: value"; the lower part is the groove.
            const float split = 0.44f;
            var text = CreateLabel("Label", rect, "", 24f);
            text.raycastTarget = false;
            text.rectTransform.anchorMin = new Vector2(0f, split);
            text.rectTransform.anchorMax = Vector2.one;
            text.rectTransform.offsetMin = Vector2.zero;
            text.rectTransform.offsetMax = Vector2.zero;

            var groove = CreatePanel("Groove", rect, SliderGrooveColor);
            groove.anchorMin = Vector2.zero;
            groove.anchorMax = new Vector2(1f, split);
            groove.offsetMin = new Vector2(16f, 8f);
            groove.offsetMax = new Vector2(-16f, -2f);

            var fillArea = CreateArea("Fill Area", groove);
            var fill = CreatePanel("Fill", fillArea, SliderFillColor);
            fill.sizeDelta = Vector2.zero;

            // Inset by half a handle, so the handle stays inside the groove at both ends.
            var handleArea = CreateArea("Handle Slide Area", groove);
            handleArea.offsetMin = new Vector2(SliderHandleWidth * 0.5f, 0f);
            handleArea.offsetMax = new Vector2(-SliderHandleWidth * 0.5f, 0f);
            var handle = CreatePanel("Handle", handleArea, SliderHandleColor);
            handle.sizeDelta = new Vector2(SliderHandleWidth, 6f);

            var slider = rect.gameObject.AddComponent<Slider>();
            slider.fillRect = fill;
            slider.handleRect = handle;
            slider.targetGraphic = handle.GetComponent<Image>();
            slider.direction = Slider.Direction.LeftToRight;
            // No keyboard or stick navigation: the desktop's arrow keys turn the view, they do not move a slider.
            slider.navigation = new Navigation { mode = Navigation.Mode.None };
            slider.minValue = Mathf.Min(min, max);
            slider.maxValue = Mathf.Max(min, max);

            float Snap(float v)
            {
                if (step > 0f) v = slider.minValue + Mathf.Round((v - slider.minValue) / step) * step;
                return Mathf.Clamp(v, slider.minValue, slider.maxValue);
            }
            string Render(float v) => $"{label}: {(format != null ? format(v) : v.ToString("0.00"))}";

            float reported = Snap(initial);
            slider.SetValueWithoutNotify(reported);
            text.text = Render(reported);
            slider.onValueChanged.AddListener(raw =>
            {
                float value = Snap(raw);
                if (!Mathf.Approximately(value, raw)) slider.SetValueWithoutNotify(value);
                text.text = Render(value);
                if (Mathf.Approximately(value, reported)) return;
                reported = value;
                onChanged?.Invoke(value);
            });
            return slider;
        }

        private static RectTransform CreateArea(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            Stretch(rect);
            return rect;
        }

        /// <summary>Grey out a slider without hiding it; its value stays readable.</summary>
        public static void SetInteractable(Slider slider, bool interactable)
        {
            slider.interactable = interactable;
            var label = slider.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null) label.color = interactable ? Color.white : new Color(1f, 1f, 1f, 0.35f);
            if (slider.fillRect != null && slider.fillRect.TryGetComponent(out Image fill))
                fill.color = interactable ? SliderFillColor : new Color(SliderFillColor.r, SliderFillColor.g, SliderFillColor.b, 0.35f);
        }

        /// <summary>Interactive elements under a root: what Part 8's "~7 visible" counts.</summary>
        public static int CountInteractive(Transform root) =>
            root == null ? 0 : root.GetComponentsInChildren<UnityEngine.UI.Selectable>(false).Length;

        /// <summary>
        /// Give a button another text. A text that is set while the app runs may be any length,
        /// so from then on it is kept inside the button's plate (<see cref="FitText"/>).
        /// </summary>
        public static void SetButtonText(Button button, string text)
        {
            var label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label == null) return;
            if (!label.enableAutoSizing) FitText(label, sideMargin: ButtonTextMargin, wraps: true);
            label.text = text;
        }

        /// <summary>Grey out a control without hiding it — disabled verbs stay visible.</summary>
        public static void SetInteractable(Button button, bool interactable)
        {
            button.interactable = interactable;

            var label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
                label.color = interactable ? Color.white : new Color(1f, 1f, 1f, 0.35f);
        }

        public static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }
    }
}
