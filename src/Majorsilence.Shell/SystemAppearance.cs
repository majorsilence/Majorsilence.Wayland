using System.ComponentModel;
using System.Diagnostics;

namespace Majorsilence.Shell
{
    /// <summary>What the system says of light, dark and accent, which other programs go by.</summary>
    internal interface ISystemAppearance
    {
        /// <summary>As GNOME has it: "default", "prefer-light" or "prefer-dark". Null where it cannot be told.</summary>
        string? ColorScheme { get; set; }

        void SetAccent (string name);

        void SetHighContrast (bool on);

        /// <summary>Raised, on any thread, when <see cref="ColorScheme"/> is changed by anyone.</summary>
        event Action? Changed;
    }

    /// <summary>
    /// GNOME's settings, which are where GTK programs and browsers look, directly or through the desktop portal.
    /// </summary>
    internal sealed class GnomeAppearance : ISystemAppearance, IDisposable
    {
        private const string Schema = "org.gnome.desktop.interface";

        private Process? _watch;

        private Action? _changed;

        /// <summary>Whether KDE's programs are kept in step, too.</summary>
        public bool WithKde { get; init; }

        // Watched for only by someone who asks to hear: the lock screen looks once.
        public event Action? Changed {
            add {
                _changed += value;
                if (_watch is not null || (_watch = Run ("monitor", Schema, "color-scheme")) is not { } watch)
                    return;

                watch.OutputDataReceived += (_, e) => {
                    if (e.Data is not null)
                        _changed?.Invoke ();
                };
                watch.BeginOutputReadLine ();
            }
            remove => _changed -= value;
        }

        public string? ColorScheme {
            get {
                using var asked = Run ("get", Schema, "color-scheme");
                var said = asked?.StandardOutput.ReadToEnd ().Trim ().Trim ('\'');
                return said is { Length: > 0 } ? said : null;
            }
            set {
                if (value is null)
                    return;

                Set ("color-scheme", value);
                if (WithKde)
                    KdeColours.Follow (value);
            }
        }

        public void SetAccent (string name) => Set ("accent-color", name);

        public void SetHighContrast (bool on)
        {
            using var done = Run ("set", "org.gnome.desktop.a11y.interface", "high-contrast", on ? "true" : "false");
            done?.WaitForExit (2000);
        }

        public void Dispose ()
        {
            try {
                _watch?.Kill ();
            } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) {
                // Already gone.
            }

            _watch?.Dispose ();
            _watch = null;
        }

        private static void Set (string key, string value)
        {
            using var done = Run ("set", Schema, key, value);
            done?.WaitForExit (2000);
        }

        // Null where there is no gsettings, as on a system without GNOME's libraries.
        private static Process? Run (params string[] arguments)
        {
            try {
                return Process.Start (new ProcessStartInfo ("gsettings", arguments) {
                    RedirectStandardOutput = true, RedirectStandardError = true
                });
            } catch (Exception ex) when (ex is Win32Exception or IOException) {
                return null;
            }
        }
    }
}
