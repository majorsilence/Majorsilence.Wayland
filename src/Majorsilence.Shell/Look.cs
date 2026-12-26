using Majorsilence.Forms;

namespace Majorsilence.Shell
{
    /// <summary>The desktop's stylesheet, which is <c>Theme.css</c> and whatever the person adds to it.</summary>
    internal static class Look
    {
        private static bool _applied;

        /// <summary>Applies it, once, to this program's forms.</summary>
        public static void Apply ()
        {
            if (_applied)
                return;

            _applied = true;
            using var built = typeof (Look).Assembly.GetManifestResourceStream ("Theme.css")!;
            using var reader = new StreamReader (built);
            Theme.LoadFromCss (reader.ReadToEnd ());

            var home = Environment.GetEnvironmentVariable ("XDG_CONFIG_HOME") is { Length: > 0 } configured
                ? configured : Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".config");
            var own = Path.Combine (home, "majorsilence", "theme.css");
            if (!File.Exists (own))
                return;

            try {
                Theme.LoadFromCssFile (own);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidOperationException) {
                Console.Error.WriteLine ($"{own} was not applied: {ex.Message}");
            }
        }
    }
}
