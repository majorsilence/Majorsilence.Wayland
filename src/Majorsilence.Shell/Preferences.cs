using System.Globalization;

namespace Majorsilence.Shell
{
    /// <summary>
    /// How the screen, the pointer and the keyboard behave. As a choice, one left null stays as the session was
    /// started; as what a machine has in force, one left null cannot be changed here.
    /// </summary>
    internal sealed record Preferences
    {
        public const int SmallestScale = 100, LargestScale = 200, ScaleStep = 25, FastestPointer = 10;

        /// <summary>XKB layout names, several with commas between them.</summary>
        public string? Layout { get; init; }

        /// <summary>A tap on the touchpad clicks.</summary>
        public bool? Tap { get; init; }

        public bool? NaturalScroll { get; init; }

        /// <summary>From -10, slowest, to 10.</summary>
        public int? Speed { get; init; }

        /// <summary>How large everything is drawn, in hundredths, on monitors without a choice of their own.</summary>
        public int? Scale { get; init; }

        /// <summary>The same for each monitor, as <see cref="PerScreen"/> has it.</summary>
        public string? Scales { get; init; }

        /// <summary>How large everything is drawn on a monitor.</summary>
        public int? ScaleOf (string screen) => ParseScale (PerScreen.Of (Scales, screen)) ?? Scale;

        public static int? ParseScale (string? text)
            => int.TryParse (text, NumberStyles.None, CultureInfo.InvariantCulture, out var scale) && scale is >= SmallestScale and <= LargestScale
                ? scale : null;

        /// <summary>X11 programs are given the screen's own pixels and told how large to draw, rather than stretched.</summary>
        public bool? SharpX11 { get; init; }

        /// <summary>The mode chosen for each monitor, such as "eDP-1 1280x720@60", as <see cref="PerScreen"/> has it.</summary>
        public string? Modes { get; init; }

        /// <summary>
        /// The monitors from left to right, such as "DVI-D-1 HDMI-A-1"; the first is the main one. Any not named come
        /// after these.
        /// </summary>
        public string? Screens { get; init; }

        /// <summary>Minutes left alone before the screen goes dark; 0 for never.</summary>
        public int? BlankAfter { get; init; }

        /// <summary>Minutes left alone before the screen locks; 0 for never.</summary>
        public int? LockAfter { get; init; }

        /// <summary>Minutes left alone, running on the battery, before the machine sleeps; 0 for never.</summary>
        public int? SuspendOnBattery { get; init; }

        /// <summary>The same when plugged in.</summary>
        public int? SuspendPluggedIn { get; init; }

        /// <summary>Modifier keys may be pressed one after another.</summary>
        public bool? StickyKeys { get; init; }

        /// <summary>These, with <paramref name="otherwise"/> where nothing is chosen.</summary>
        public Preferences Over (Preferences otherwise) => new () {
            Layout = Layout ?? otherwise.Layout,
            Tap = Tap ?? otherwise.Tap,
            NaturalScroll = NaturalScroll ?? otherwise.NaturalScroll,
            Speed = Speed ?? otherwise.Speed,
            Scale = Scale ?? otherwise.Scale,
            SharpX11 = SharpX11 ?? otherwise.SharpX11,
            Scales = Scales ?? otherwise.Scales,
            Modes = Modes ?? otherwise.Modes,
            Screens = Screens ?? otherwise.Screens,
            BlankAfter = BlankAfter ?? otherwise.BlankAfter,
            LockAfter = LockAfter ?? otherwise.LockAfter,
            SuspendOnBattery = SuspendOnBattery ?? otherwise.SuspendOnBattery,
            SuspendPluggedIn = SuspendPluggedIn ?? otherwise.SuspendPluggedIn,
            StickyKeys = StickyKeys ?? otherwise.StickyKeys
        };
    }
}
