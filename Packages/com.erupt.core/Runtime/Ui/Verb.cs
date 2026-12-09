using System;

namespace Erupt.Ui
{
    /// <summary>Whether a verb can actually be invoked yet.</summary>
    public enum VerbAvailability
    {
        /// <summary>Backed by working code.</summary>
        Available,

        /// <summary>
        /// In the Part 2 table but not implemented. Shown disabled rather than hidden, so
        /// the menu reflects the intended vocabulary instead of quietly shrinking to
        /// whatever happens to be built.
        /// </summary>
        NotYetImplemented
    }

    /// <summary>Where a verb came from, so deviations from the guidelines stay visible.</summary>
    public enum VerbOrigin
    {
        /// <summary>Listed in the Guidelines Part 2 tier 2 table.</summary>
        Guidelines,

        /// <summary>Existing ERUPT functionality with no row in the Part 2 table.</summary>
        EruptAddition,
        /// <summary>Contributed by a plugin at registration; <see cref="Verb.PluginId"/> says which.</summary>
        Plugin
    }

    /// <summary>
    /// A value the user sets on a contextual menu, where the other entries are actions: the
    /// entry is drawn as a slider (<see cref="UiBuilder.CreateSlider"/>) in the place of a
    /// button. For a quantity that belongs to the selected thing and is changed while looking
    /// at it (how fast a plan's preview plays); what configures the app stays in tier 3.
    /// </summary>
    public sealed class VerbSlider
    {
        public readonly float Min, Max, Step;
        /// <summary>The value now; read whenever the menu is built.</summary>
        public readonly Func<float> Get;
        /// <summary>Called with the new value each time the user moves the slider.</summary>
        public readonly Action<float> Set;
        /// <summary>How the value reads next to the label; two decimals when null.</summary>
        public readonly Func<float, string> Format;

        /// <param name="step">The value moves in steps of this size from <paramref name="min"/>; zero leaves it continuous.</param>
        public VerbSlider(float min, float max, Func<float> get, Action<float> set, float step = 0f, Func<float, string> format = null)
        {
            Min = min;
            Max = max;
            Step = step;
            Get = get ?? throw new ArgumentNullException(nameof(get));
            Set = set ?? throw new ArgumentNullException(nameof(set));
            Format = format;
        }
    }

    /// <summary>One entry on a contextual menu.</summary>
    public readonly struct Verb
    {
        public readonly string Id;
        public readonly string Label;
        public readonly VerbAvailability Availability;
        public readonly VerbOrigin Origin;
        /// <summary>Owning plugin for <see cref="VerbOrigin.Plugin"/> verbs; null otherwise.</summary>
        public readonly string PluginId;
        /// <summary>Set for an entry that is a value to set and not an action; null for every other verb.</summary>
        public readonly VerbSlider Slider;

        public Verb(string id, string label, VerbAvailability availability, VerbOrigin origin = VerbOrigin.Guidelines, string pluginId = null,
                    VerbSlider slider = null)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Label = label;
            Availability = availability;
            Origin = origin;
            PluginId = pluginId;
            Slider = slider;
        }

        public bool IsAvailable => Availability == VerbAvailability.Available;
        /// <summary>True for an entry drawn as a slider (<see cref="Slider"/>).</summary>
        public bool IsSlider => Slider != null;
    }
}
