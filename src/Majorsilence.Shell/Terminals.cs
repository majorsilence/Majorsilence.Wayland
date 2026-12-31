namespace Majorsilence.Shell
{
    /// <summary>The terminals there are, and how each is given something to run.</summary>
    internal static class Terminals
    {
        /// <summary>foot where it is, as it is small and quick; else the suite's; else any other.</summary>
        /// <param name="installed">Whether there is such a program.</param>
        public static string Find (Suite? suite, Func<string, bool> installed)
            => (suite?.Terminals ?? []).Prepend ("foot").Concat (Suites.All.SelectMany (s => s.Terminals))
                .Concat (["alacritty", "kitty", "x-terminal-emulator", "xterm"])
                .FirstOrDefault (installed) ?? "foot";

        public static bool OnPath (string program)
            => (Environment.GetEnvironmentVariable ("PATH") ?? string.Empty).Split (':', StringSplitOptions.RemoveEmptyEntries)
                .Any (f => File.Exists (Path.Combine (f, program)));

        /// <summary>What goes between a terminal and the command it is to run.</summary>
        public static IReadOnlyList<string> Before (string terminal) => Path.GetFileName (terminal) switch {
            "gnome-terminal" or "ptyxis" or "kgx" or "io.elementary.terminal" => ["--"],
            "xfce4-terminal" or "mate-terminal" => ["-x"],
            "konsole" or "qterminal" or "cosmic-term" or "tilix" or "alacritty" or "xterm" or "x-terminal-emulator" => ["-e"],
            _ => []
        };
    }
}
