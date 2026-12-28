namespace Majorsilence.Compositor
{
    /// <summary>How the keyboard and touchpad are to behave, where this compositor reads them itself.</summary>
    /// <param name="Layout">XKB layouts, such as <c>us</c> or <c>us,de</c>; null for the system's.</param>
    /// <param name="Variant">Their variants, in the same order.</param>
    /// <param name="Options">XKB options, such as <c>ctrl:nocaps</c>.</param>
    /// <param name="Tap">A tap on the touchpad is a click.</param>
    /// <param name="NaturalScroll">The contents move the way the fingers do.</param>
    /// <param name="Speed">Of the pointer, from -1 (slowest) to 1; null to leave it.</param>
    internal sealed record InputSettings (
        string? Layout = null, string? Variant = null, string? Options = null,
        bool Tap = true, bool NaturalScroll = false, double? Speed = null)
    {
        /// <summary>Where Debian and its relations keep the keyboard chosen at installation.</summary>
        public const string SystemKeyboard = "/etc/default/keyboard";

        /// <summary>Where Fedora and others do, in the same form among other things.</summary>
        public const string ConsoleKeyboard = "/etc/vconsole.conf";

        /// <summary>The lines of whichever of those is there.</summary>
        public static string[] SystemLines (string debian = SystemKeyboard, string others = ConsoleKeyboard)
            => File.Exists (debian) ? File.ReadAllLines (debian) : File.Exists (others) ? File.ReadAllLines (others) : [];

        /// <summary>
        /// The names to compile a keymap from. What is asked for comes first, then the <c>XKB_DEFAULT_*</c>
        /// variables (which libxkbcommon reads itself, for a name left null), then the system's choice.
        /// </summary>
        /// <param name="system">The lines of <see cref="SystemKeyboard"/>.</param>
        /// <param name="variable">Reads an environment variable.</param>
        public (string? Model, string? Layout, string? Variant, string? Options) Names (IEnumerable<string> system, Func<string, string?> variable)
        {
            var file = new Dictionary<string, string> (StringComparer.Ordinal);
            foreach (var line in system)
                if (line.Trim ().Split ('=', 2) is [var key, var value] && key.StartsWith ("XKB", StringComparison.Ordinal))
                    file[key] = value.Trim ('"', '\'');

            string? Usual (string variableName, string fileName)
                => variable (variableName) is { Length: > 0 } ? null : file.GetValueOrDefault (fileName) is { Length: > 0 } found ? found : null;

            var layout = Layout ?? Usual ("XKB_DEFAULT_LAYOUT", "XKBLAYOUT");
            // A variant belongs to its layout: another layout does not take the system's along.
            var variant = Variant ?? (Layout is null ? Usual ("XKB_DEFAULT_VARIANT", "XKBVARIANT") : string.Empty);
            var options = Options ?? Usual ("XKB_DEFAULT_OPTIONS", "XKBOPTIONS");
            // Several layouts are no use without a way between them.
            var several = (layout ?? variable ("XKB_DEFAULT_LAYOUT"))?.Contains (',') ?? false;
            if (several && !(options ?? variable ("XKB_DEFAULT_OPTIONS") ?? string.Empty).Contains ("grp:", StringComparison.Ordinal))
                options = string.IsNullOrEmpty (options) ? "grp:win_space_toggle" : options + ",grp:win_space_toggle";

            return (Usual ("XKB_DEFAULT_MODEL", "XKBMODEL"), layout, variant, options);
        }
    }
}
