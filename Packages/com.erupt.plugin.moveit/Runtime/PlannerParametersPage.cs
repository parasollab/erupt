using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using Erupt.Ui;
using RosMessageTypes.EruptInterfaces;

namespace Erupt.Plugins.MoveIt
{
    /// <summary>
    /// A planner's parameters, shown in the place of a tab's other controls: a button for a
    /// flag, a slider where the planner suggests a usable range, else a button that opens a
    /// keypad. Seven interactive elements (Part 8): back, one control of the tab that owns the
    /// page, three parameters, more, reset. The page knows values, not where they are kept:
    /// the owner is told of each change.
    /// </summary>
    public sealed class PlannerParametersPage : MonoBehaviour
    {
        public const int RowsPerPage = 3;
        // A finer range cannot be aimed at on a slider of this size.
        private const double MostSliderSteps = 200;
        private static readonly Vector2 RowSize = new(420f, 64f);

        private Action<Transform> head;
        private Action<string, string> changed;
        private Action reset, back;
        private IReadOnlyList<PlannerParamMsg> parameters = Array.Empty<PlannerParamMsg>();
        private string message = "";
        private int page;
        private PlannerParamMsg editing;
        private string entry = "";
        private TMPro.TextMeshProUGUI readout;

        public bool IsOpen => gameObject.activeSelf;
        /// <summary>Whether the keypad has the page to itself.</summary>
        public bool KeypadOpen => editing != null;
        public string Message => message;

        /// <param name="head">Builds the owner's one control, under the back button.</param>
        /// <param name="changed">Called with a parameter's name and new value.</param>
        /// <param name="reset">Puts every parameter back to its default and shows them again.</param>
        public static PlannerParametersPage Create(RectTransform parent, Action<Transform> head,
                                                   Action<string, string> changed, Action reset, Action back)
        {
            var column = UiBuilder.CreateColumn("PlannerParameters", parent, 8f);
            UiBuilder.Stretch(column.GetComponent<RectTransform>());
            column.gameObject.SetActive(false);
            var created = column.gameObject.AddComponent<PlannerParametersPage>();
            created.head = head;
            created.changed = changed;
            created.reset = reset;
            created.back = back;
            return created;
        }

        public void Open() => gameObject.SetActive(true);
        public void Close() => gameObject.SetActive(false);

        private void OnEnable() => Rebuild();

        // A keypad does not wait behind a closed panel or another tab.
        private void OnDisable() => editing = null;

        /// <summary>List these parameters; <paramref name="note"/> stands under them (why there are none).</summary>
        public void Show(IReadOnlyList<PlannerParamMsg> list, string note = "")
        {
            parameters = list;
            message = note ?? "";
            page = Mathf.Clamp(page, 0, PageCount - 1);
            editing = null;
            if (isActiveAndEnabled) Rebuild();
        }

        private int PageCount => Mathf.Max(1, (parameters.Count + RowsPerPage - 1) / RowsPerPage);

        private void Rebuild()
        {
            foreach (Transform child in transform)
            {
                child.gameObject.SetActive(false);   // Destroy waits for the end of the frame
                Destroy(child.gameObject);
            }
            readout = null;
            if (editing != null) BuildKeypad();
            else BuildList();
            if (message.Length > 0) UiBuilder.FitText(UiBuilder.CreateLabel("Message", transform, message, 20f), sideMargin: 12f, wraps: true);
        }

        private void BuildList()
        {
            UiBuilder.CreateButton("Back", transform, "Back", RowSize, () => back());
            head(transform);
            for (int i = page * RowsPerPage; i < Mathf.Min(parameters.Count, (page + 1) * RowsPerPage); i++) BuildRow(parameters[i]);
            if (PageCount > 1)
                UiBuilder.CreateButton("More", transform, $"More ({page + 1}/{PageCount})", RowSize, () =>
                {
                    page = (page + 1) % PageCount;
                    Rebuild();
                });
            if (parameters.Count > 0) UiBuilder.CreateButton("ResetParameters", transform, "Reset to defaults", RowSize, () => reset());
        }

        private void BuildRow(PlannerParamMsg p)
        {
            string label = p.name.Replace('_', ' ');
            if (p.type == PlannerParamMsg.BOOL)
                UiBuilder.CreateToggle(p.name, transform, label, p.value == "1", RowSize, on => Change(p, on ? "1" : "0"));
            else if (FitsSlider(p, out float value))
                UiBuilder.CreateSlider(p.name, transform, label, (float)p.min, (float)p.max, value, RowSize,
                                       v => Change(p, Text(v)), Text, (float)p.step);
            else
                UiBuilder.CreateButton(p.name, transform, $"{label}: {p.value}", RowSize, () =>
                {
                    editing = p;
                    entry = "";
                    message = "";
                    Rebuild();
                });
        }

        // A slider shows the nearest value it can stand on, so a value between its steps or
        // outside its range is not given one: it would read as something it is not.
        private static bool FitsSlider(PlannerParamMsg p, out float value)
        {
            value = 0f;
            if (!p.has_range || p.step <= 0 || (p.max - p.min) / p.step > MostSliderSteps) return false;
            if (!TryNumber(p.value, out double number) || number < p.min || number > p.max) return false;
            value = (float)number;
            double steps = (number - p.min) / p.step;
            return Math.Abs(steps - Math.Round(steps)) < 1e-2;
        }

        private void BuildKeypad()
        {
            string range = editing.has_range ? $"  ({Text((float)editing.min)} to {Text((float)editing.max)})" : "";
            UiBuilder.CreateButton("CancelEntry", transform, "Cancel", RowSize, () => CloseKeypad());
            UiBuilder.CreateLabel("EntryName", transform, $"{editing.name.Replace('_', ' ')}: {editing.value}{range}", 22f);
            readout = UiBuilder.CreateLabel("Entry", transform, entry + "_", 32f);
            UiBuilder.CreateKeypad("ParamKey", transform, Press);
            UiBuilder.CreateButton("SetEntry", transform, "Set", RowSize, SetEntry);
        }

        private void Press(string key)
        {
            if (key != UiBuilder.KeypadDelete) entry = entry.Length < 12 ? entry + key : entry;
            else if (entry.Length > 0) entry = entry.Substring(0, entry.Length - 1);
            readout.text = entry + "_";
        }

        private void SetEntry()
        {
            string problem = WhyNot(editing, entry);
            if (problem != null)
            {
                message = problem;
                Rebuild();
                return;
            }
            Change(editing, entry);
            CloseKeypad();
        }

        private void CloseKeypad()
        {
            editing = null;
            message = "";
            Rebuild();
        }

        /// <summary>Why a text is not a value for a parameter, or null when it is.</summary>
        public static string WhyNot(PlannerParamMsg p, string text)
        {
            if (!TryNumber(text, out double number)) return "Enter a number.";
            if (p.type == PlannerParamMsg.INTEGER && number != Math.Floor(number)) return "Enter a whole number.";
            if (p.has_range && (number < p.min || number > p.max) && text != p.default_value)
                return $"Enter a number from {Text((float)p.min)} to {Text((float)p.max)}.";
            // MoveIt finds such a path in time and then smooths its thousands of points for
            // minutes, whatever planning time was allowed; nothing else is planned meanwhile.
            if (p.name == "range" && number > 0 && number < p.step)
                return $"Enter 0 (automatic) or at least {Text((float)p.step)}: shorter steps can block MoveIt for minutes.";
            return null;
        }

        private void Change(PlannerParamMsg p, string value)
        {
            p.value = value;
            changed(p.name, value);
        }

        /// <summary>Whether two values are the same to a planner ("0" and "0.0" are).</summary>
        public static bool Same(string a, string b) =>
            a == b || (TryNumber(a, out double x) && TryNumber(b, out double y) && Math.Abs(x - y) <= 1e-6 * Math.Max(1.0, Math.Abs(x)));

        private static bool TryNumber(string text, out double number) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && !double.IsNaN(number);

        private static string Text(float value) => value.ToString("0.#####", CultureInfo.InvariantCulture);
    }
}
