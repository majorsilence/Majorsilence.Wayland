using System.Globalization;

namespace Majorsilence.Shell
{
    internal enum PanelPosition { Top, Bottom, Left, Right }

    /// <summary>
    /// What the person has chosen for the desktop, kept as "name = value" lines in
    /// <c>~/.config/majorsilence/settings</c>.
    /// </summary>
    internal sealed record Settings
    {
        public const int SmallestPanel = 28, LargestPanel = 64, FaintestPanel = 30;

        public PanelPosition Position { get; init; } = PanelPosition.Top;

        /// <summary>The panel's thickness.</summary>
        public int Size { get; init; } = 36;

        /// <summary>How solid the panel is, in hundredths.</summary>
        public int Opacity { get; init; } = 100;

        /// <summary>Held off the screen's edges, with its corners rounded.</summary>
        public bool Floating { get; init; }

        /// <summary>The command the clock runs; empty for the system's calendar application.</summary>
        public string Calendar { get; init; } = string.Empty;

        /// <summary>What each shortcut's keys are. One that is not here has none.</summary>
        public IReadOnlyDictionary<Shortcut, Chord> Keys { get; init; } = Shortcuts.Defaults ();

        /// <summary>These, with <paramref name="keys"/> doing <paramref name="does"/> and nothing else.</summary>
        public Settings Bind (Shortcut does, Chord? keys)
        {
            var bound = Keys.Where (k => k.Key != does && k.Value != keys).ToDictionary ();
            if (keys is { } chord)
                bound[does] = chord;
            return this with { Keys = bound };
        }

        public static string DefaultPath ()
        {
            var home = Environment.GetEnvironmentVariable ("XDG_CONFIG_HOME") is { Length: > 0 } configured
                ? configured : System.IO.Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".config");
            return System.IO.Path.Combine (home, "majorsilence", "settings");
        }

        /// <summary>What the file says, and the rest as they come. A line that makes no sense is passed over.</summary>
        public static Settings Load (string path)
        {
            var settings = new Settings ();
            try {
                if (!File.Exists (path))
                    return settings;

                var keys = Shortcuts.Defaults ();
                foreach (var line in File.ReadLines (path)) {
                    var equals = line.IndexOf ('=', StringComparison.Ordinal);
                    if (equals < 0 || line.StartsWith ('#'))
                        continue;

                    var (name, value) = (line[..equals].Trim (), line[(equals + 1)..].Trim ());
                    bool Number (out int number) => int.TryParse (value, NumberStyles.None, CultureInfo.InvariantCulture, out number);
                    if (name == "panel.position" && Enum.TryParse<PanelPosition> (value, ignoreCase: true, out var position) && Enum.IsDefined (position))
                        settings = settings with { Position = position };
                    else if (name == "panel.size" && Number (out var size))
                        settings = settings with { Size = Math.Clamp (size, SmallestPanel, LargestPanel) };
                    else if (name == "panel.opacity" && Number (out var opacity))
                        settings = settings with { Opacity = Math.Clamp (opacity, FaintestPanel, 100) };
                    else if (name == "panel.floating" && bool.TryParse (value, out var floating))
                        settings = settings with { Floating = floating };
                    else if (name == "calendar")
                        settings = settings with { Calendar = value };
                    else if (name.StartsWith ("shortcut.", StringComparison.Ordinal)
                        && Enum.TryParse<Shortcut> (name["shortcut.".Length..], ignoreCase: true, out var does) && Enum.IsDefined (does)) {
                        if (value.Length == 0)
                            keys.Remove (does);
                        else if (Chord.Parse (value) is { } chord)
                            keys[does] = chord;
                    }
                }

                return settings with { Keys = keys };
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Console.Error.WriteLine ($"{path} could not be read: {ex.Message}");
                return settings;
            }
        }

        public void Save (string path)
        {
            var lines = new List<string> {
                "panel.position = " + Position.ToString ().ToLowerInvariant (),
                "panel.size = " + Size.ToString (CultureInfo.InvariantCulture),
                "panel.opacity = " + Opacity.ToString (CultureInfo.InvariantCulture),
                "panel.floating = " + (Floating ? "true" : "false"),
                "calendar = " + Calendar.ReplaceLineEndings (" ")
            };
            // Every one, so that one taken away stays away.
            lines.AddRange (Shortcuts.Listed.Select (s => $"shortcut.{s.ToString ().ToLowerInvariant ()} = {(Keys.TryGetValue (s, out var c) ? c : string.Empty)}"));
            Directory.CreateDirectory (System.IO.Path.GetDirectoryName (path)!);
            // Whole or not at all.
            File.WriteAllLines (path + ".new", lines);
            File.Move (path + ".new", path, overwrite: true);
        }
    }
}
