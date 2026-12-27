using System.Text.RegularExpressions;
using Majorsilence.Forms;
using SkiaSharp;

namespace Majorsilence.Shell
{
    /// <summary>The desktop's stylesheet, which is <c>Theme.css</c> and whatever the person adds to it.</summary>
    internal static partial class Look
    {
        private static Palette? _applied;

        /// <summary>Applies it to this program's forms, in the colours of <paramref name="palette"/>.</summary>
        public static void Apply (Palette? palette = null)
        {
            palette ??= Palette.Current;
            if (_applied == palette)
                return;

            _applied = Palette.Current = palette;
            using var built = typeof (Look).Assembly.GetManifestResourceStream ("Theme.css")!;
            using var reader = new StreamReader (built);
            Load (palette.Css () + reader.ReadToEnd ());

            var home = Environment.GetEnvironmentVariable ("XDG_CONFIG_HOME") is { Length: > 0 } configured
                ? configured : Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".config");
            var own = Path.Combine (home, "majorsilence", "theme.css");
            if (!File.Exists (own))
                return;

            try {
                Load (File.ReadAllText (own));
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidOperationException) {
                Console.Error.WriteLine ($"{own} was not applied: {ex.Message}");
            }
        }

        // Where the system has no font to offer, naming one in a stylesheet gets text an empty face, which
        // cannot be drawn: the panel and the lock screen would stop. Left unnamed, the toolkit's own font is used.
        private static void Load (string css)
        {
            using var system = SKTypeface.FromFamilyName (null);
            Theme.LoadFromCss (system is { GlyphCount: > 0 } ? css : FontChoice ().Replace (css, ""));
        }

        [GeneratedRegex (@"(?<![-\w])font-(family|weight)\s*:[^;}]*;?")]
        private static partial Regex FontChoice ();
    }
}
