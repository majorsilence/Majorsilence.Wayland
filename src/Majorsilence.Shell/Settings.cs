using System.Globalization;

namespace Majorsilence.Shell
{
    internal enum PanelPosition { Top, Bottom, Left, Right }

    /// <summary>When the screen's colours are warmed.</summary>
    internal enum NightLight { Off, On, Evenings }

    /// <summary>
    /// What the person has chosen for the desktop, kept as "name = value" lines in
    /// <c>~/.config/majorsilence/settings</c>.
    /// </summary>
    internal sealed record Settings
    {
        public const int SmallestPanel = 28, LargestPanel = 64, FaintestPanel = 30;
        public const int WarmestNight = 6, EveningBegins = 20, EveningEnds = 7;

        public PanelPosition Position { get; init; } = PanelPosition.Top;

        /// <summary>The panel's thickness.</summary>
        public int Size { get; init; } = 36;

        /// <summary>How solid the panel is, in hundredths.</summary>
        public int Opacity { get; init; } = 100;

        /// <summary>Held off the screen's edges, with its corners rounded.</summary>
        public bool Floating { get; init; }

        /// <summary>Light, dark or as the system has it; null until chosen, which looks dark.</summary>
        public Appearance? Appearance { get; init; }

        /// <summary>The name of an <see cref="Shell.Accent"/>; null until one is chosen.</summary>
        public string? Accent { get; init; }

        /// <summary>What the system's colour scheme was before light or dark was chosen over it.</summary>
        public string? SystemScheme { get; init; }

        /// <summary>Only urgent notifications are shown.</summary>
        public bool DoNotDisturb { get; init; }

        public NightLight NightLight { get; init; }

        /// <summary>How warm the night light is, from 1 to <see cref="WarmestNight"/>.</summary>
        public int Warmth { get; init; } = 3;

        public bool HighContrast { get; init; }

        /// <summary>The picture behind everything, or empty for what the session was started with.</summary>
        public string Wallpaper { get; init; } = string.Empty;

        /// <summary>The first-run welcome has been shown.</summary>
        public bool Welcomed { get; init; }

        /// <summary>The panel has a button for the on-screen keyboard.</summary>
        public bool KeyboardButton { get; init; }

        /// <summary>The Desktop folder is shown over the wallpaper.</summary>
        public bool DesktopIcons { get; init; } = true;

        /// <summary>Windows laid out to fill the screen by themselves.</summary>
        public Tiling Tiling { get; init; } = new ();

        /// <summary>The colour temperature to warm the screen to at a time of day, or 0 not to.</summary>
        public int Kelvin (DateTime now)
            => NightLight == NightLight.On || NightLight == NightLight.Evenings && (now.Hour >= EveningBegins || now.Hour < EveningEnds)
                ? 6000 - 500 * Warmth : 0;

        /// <summary>The command the clock runs; empty for the system's calendar application.</summary>
        public string Calendar { get; init; } = string.Empty;

        /// <summary>The <see cref="Shell.Suite.Id"/> of the desktop whose tools are used; null to go by what there is.</summary>
        public string? Suite { get; init; }

        /// <summary>What each shortcut's keys are. One that is not here has none.</summary>
        public IReadOnlyDictionary<Shortcut, Chord> Keys { get; init; } = Shortcuts.Defaults ();

        /// <summary>What has been chosen for the screen, pointer and keyboard.</summary>
        public Preferences Preferences { get; init; } = new ();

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

                var (keys, named) = (Shortcuts.Defaults (), new HashSet<Shortcut> ());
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
                    else if (name == "appearance" && Enum.TryParse<Appearance> (value, ignoreCase: true, out var look) && Enum.IsDefined (look))
                        settings = settings with { Appearance = look };
                    else if (name == "accent" && Shell.Accent.All.Any (a => a.Name == value))
                        settings = settings with { Accent = value };
                    else if (name == "appearance.system-was" && value is "default" or "prefer-light" or "prefer-dark")
                        settings = settings with { SystemScheme = value };
                    else if (name == "notifications.do-not-disturb" && bool.TryParse (value, out var quiet))
                        settings = settings with { DoNotDisturb = quiet };
                    else if (name == "night-light" && Enum.TryParse<NightLight> (value, ignoreCase: true, out var night) && Enum.IsDefined (night))
                        settings = settings with { NightLight = night };
                    else if (name == "night-light.warmth" && Number (out var warmth))
                        settings = settings with { Warmth = Math.Clamp (warmth, 1, WarmestNight) };
                    else if (name == "contrast.high" && bool.TryParse (value, out var contrast))
                        settings = settings with { HighContrast = contrast };
                    else if (name == "wallpaper")
                        settings = settings with { Wallpaper = value };
                    else if (name == "welcome.seen" && bool.TryParse (value, out var welcomed))
                        settings = settings with { Welcomed = welcomed };
                    else if (name == "keyboard.on-screen" && bool.TryParse (value, out var onScreen))
                        settings = settings with { KeyboardButton = onScreen };
                    else if (name == "desktop.icons" && bool.TryParse (value, out var icons))
                        settings = settings with { DesktopIcons = icons };
                    else if (name == "tiling" && bool.TryParse (value, out var tiling))
                        settings = settings with { Tiling = settings.Tiling with { On = tiling } };
                    else if (name == "tiling.layout" && Enum.TryParse<TileLayout> (value, ignoreCase: true, out var layout) && Enum.IsDefined (layout))
                        settings = settings with { Tiling = settings.Tiling with { Layout = layout } };
                    else if (name == "tiling.main" && Number (out var main))
                        settings = settings with { Tiling = settings.Tiling with { Main = Math.Clamp (main, Tiling.SmallestMain, Tiling.LargestMain) } };
                    else if (name == "tiling.gap" && Number (out var gap))
                        settings = settings with { Tiling = settings.Tiling with { Gap = Math.Min (gap, Tiling.LargestGap) } };
                    else if (name == "keyboard.layout" && value.Length > 0)
                        settings = settings.With (p => p with { Layout = value });
                    else if (name == "touchpad.tap" && bool.TryParse (value, out var tap))
                        settings = settings.With (p => p with { Tap = tap });
                    else if (name == "touchpad.natural-scroll" && bool.TryParse (value, out var natural))
                        settings = settings.With (p => p with { NaturalScroll = natural });
                    else if (name == "pointer.speed" && int.TryParse (value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var speed))
                        settings = settings.With (p => p with { Speed = Math.Clamp (speed, -Preferences.FastestPointer, Preferences.FastestPointer) });
                    else if (name == "screen.scale" && Number (out var scale))
                        settings = settings.With (p => p with { Scale = Math.Clamp (scale, Preferences.SmallestScale, Preferences.LargestScale) });
                    else if (name == "screen.scales")
                        settings = settings.With (p => p with { Scales = PerScreen.Valid (value, v => Preferences.ParseScale (v) is not null) });
                    else if (name == "screen.mode")
                        settings = settings.With (p => p with { Modes = PerScreen.Valid (value, v => DisplayMode.Parse (v) is not null) });
                    else if (name == "screen.order" && value.Length > 0)
                        settings = settings.With (p => p with { Screens = value });
                    else if (name == "x11.sharp" && bool.TryParse (value, out var sharp))
                        settings = settings.With (p => p with { SharpX11 = sharp });
                    else if (name == "screen.blank-after" && Number (out var blank))
                        settings = settings.With (p => p with { BlankAfter = Math.Min (blank, 1440) });
                    else if (name == "screen.lock-after" && Number (out var locking))
                        settings = settings.With (p => p with { LockAfter = Math.Min (locking, 1440) });
                    else if (name == "power.suspend-on-battery" && Number (out var unplugged))
                        settings = settings.With (p => p with { SuspendOnBattery = Math.Min (unplugged, 1440) });
                    else if (name == "power.suspend-plugged-in" && Number (out var plugged))
                        settings = settings.With (p => p with { SuspendPluggedIn = Math.Min (plugged, 1440) });
                    else if (name == "keyboard.sticky-keys" && bool.TryParse (value, out var sticky))
                        settings = settings.With (p => p with { StickyKeys = sticky });
                    else if (name == "tools" && Suites.All.Any (s => s.Id == value))
                        settings = settings with { Suite = value };
                    else if (name == "calendar")
                        settings = settings with { Calendar = value };
                    else if (name.StartsWith ("shortcut.", StringComparison.Ordinal)
                        && Enum.TryParse<Shortcut> (name["shortcut.".Length..], ignoreCase: true, out var does) && Enum.IsDefined (does)) {
                        named.Add (does);
                        if (value.Length == 0)
                            keys.Remove (does);
                        else if (Chord.Parse (value) is { } chord)
                            keys[does] = chord;
                    }
                }

                // A shortcut newer than the file does not take the keys of one the person has chosen.
                foreach (var does in keys.Keys.Where (k => !named.Contains (k) && named.Any (n => keys.TryGetValue (n, out var taken) && taken == keys[k])).ToArray ())
                    keys.Remove (does);
                return settings with { Keys = keys };
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Console.Error.WriteLine ($"{path} could not be read: {ex.Message}");
                return settings;
            }
        }

        private Settings With (Func<Preferences, Preferences> change) => this with { Preferences = change (Preferences) };

        public void Save (string path)
        {
            var lines = new List<string> {
                "panel.position = " + Position.ToString ().ToLowerInvariant (),
                "panel.size = " + Size.ToString (CultureInfo.InvariantCulture),
                "panel.opacity = " + Opacity.ToString (CultureInfo.InvariantCulture),
                "panel.floating = " + (Floating ? "true" : "false"),
                "calendar = " + Calendar.ReplaceLineEndings (" ")
            };
            // Only what has been chosen: the rest is left to how the session is started.
            void Chosen (string name, IFormattable? value)
            {
                if (value is not null)
                    lines.Add ($"{name} = {value.ToString (null, CultureInfo.InvariantCulture)}");
            }

            void Switch (string name, bool? value)
            {
                if (value is { } on)
                    lines.Add ($"{name} = {(on ? "true" : "false")}");
            }

            if (Appearance is { } appearance)
                lines.Add ("appearance = " + appearance.ToString ().ToLowerInvariant ());
            if (Accent is { } accent)
                lines.Add ("accent = " + accent);
            if (SystemScheme is { } scheme)
                lines.Add ("appearance.system-was = " + scheme);
            if (Suite is { } suite)
                lines.Add ("tools = " + suite);
            if (DoNotDisturb)
                lines.Add ("notifications.do-not-disturb = true");
            if (NightLight != NightLight.Off)
                lines.Add ("night-light = " + NightLight.ToString ().ToLowerInvariant ());
            if (Warmth != 3)
                lines.Add ("night-light.warmth = " + Warmth.ToString (CultureInfo.InvariantCulture));
            if (HighContrast)
                lines.Add ("contrast.high = true");
            if (Wallpaper.Length > 0)
                lines.Add ("wallpaper = " + Wallpaper.ReplaceLineEndings (" "));
            if (Welcomed)
                lines.Add ("welcome.seen = true");
            if (KeyboardButton)
                lines.Add ("keyboard.on-screen = true");
            if (!DesktopIcons)
                lines.Add ("desktop.icons = false");
            // All of it, once any has been chosen.
            if (Tiling != new Tiling ()) {
                Switch ("tiling", Tiling.On);
                lines.Add ("tiling.layout = " + Tiling.Layout.ToString ().ToLowerInvariant ());
                Chosen ("tiling.main", Tiling.Main);
                Chosen ("tiling.gap", Tiling.Gap);
            }

            if (Preferences.Layout is { } layout)
                lines.Add ("keyboard.layout = " + layout.ReplaceLineEndings (" "));
            Switch ("touchpad.tap", Preferences.Tap);
            Switch ("touchpad.natural-scroll", Preferences.NaturalScroll);
            Chosen ("pointer.speed", Preferences.Speed);
            Chosen ("screen.scale", Preferences.Scale);
            Switch ("x11.sharp", Preferences.SharpX11);
            if (Preferences.Scales is { } scales)
                lines.Add ("screen.scales = " + scales.ReplaceLineEndings (" "));
            if (Preferences.Modes is { } modes)
                lines.Add ("screen.mode = " + modes.ReplaceLineEndings (" "));
            if (Preferences.Screens is { } order)
                lines.Add ("screen.order = " + order.ReplaceLineEndings (" "));
            Chosen ("screen.blank-after", Preferences.BlankAfter);
            Chosen ("screen.lock-after", Preferences.LockAfter);
            Chosen ("power.suspend-on-battery", Preferences.SuspendOnBattery);
            Chosen ("power.suspend-plugged-in", Preferences.SuspendPluggedIn);
            Switch ("keyboard.sticky-keys", Preferences.StickyKeys);
            // Every one, so that one taken away stays away.
            lines.AddRange (Shortcuts.Listed.Select (s => $"shortcut.{s.ToString ().ToLowerInvariant ()} = {(Keys.TryGetValue (s, out var c) ? c : string.Empty)}"));
            Directory.CreateDirectory (System.IO.Path.GetDirectoryName (path)!);
            // Whole or not at all.
            File.WriteAllLines (path + ".new", lines);
            File.Move (path + ".new", path, overwrite: true);
        }
    }
}
