using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Majorsilence.Shell
{
    internal sealed record VolumeState (int Percent, bool Muted);

    /// <summary>Somewhere sound can come out of, or with <paramref name="Input"/> be taken in by.</summary>
    internal sealed record SoundDevice (int Id, string Name, bool Input, bool InUse);

    internal sealed record WifiNetwork (string Name, int Signal, bool Secured, bool Connected, bool Known);

    internal sealed record WifiState (bool Enabled, IReadOnlyList<WifiNetwork> Networks)
    {
        public WifiNetwork? Current => Networks.FirstOrDefault (n => n.Connected);
    }

    internal sealed record BluetoothDevice (string Address, string Name, bool Connected);

    internal sealed record BluetoothState (bool Powered, IReadOnlyList<BluetoothDevice> Devices);

    /// <summary>
    /// The machine's sound and radios, as the panel shows and changes them. Each state is null on a machine
    /// without the thing or the tool for it. Everything here may take a moment: none of it belongs on the
    /// thread that draws.
    /// </summary>
    internal interface ISystemControls
    {
        VolumeState? Volume ();

        VolumeState? Microphone () => null;

        IReadOnlyList<SoundDevice> SoundDevices () => [];

        /// <summary>Plays, or listens, through this one from now on.</summary>
        void UseSoundDevice (int id) { }

        WifiState? Wifi ();

        BluetoothState? Bluetooth ();

        void SetVolume (int percent);

        void SetMuted (bool muted);

        void SetWifi (bool on);

        /// <summary>False if it did not connect: for a new network, most likely the password.</summary>
        bool Join (string network, string? password);

        void SetBluetooth (bool on);

        void Connect (string address, bool connected);
    }

    /// <summary>Those, by way of <c>wpctl</c>, <c>nmcli</c> and <c>bluetoothctl</c>.</summary>
    internal sealed class SystemControls : ISystemControls
    {
        private const string Sink = "@DEFAULT_AUDIO_SINK@";

        public VolumeState? Volume () => ParseVolume (Run ("wpctl", ["get-volume", Sink]));

        public VolumeState? Microphone () => ParseVolume (Run ("wpctl", ["get-volume", "@DEFAULT_AUDIO_SOURCE@"]));

        public IReadOnlyList<SoundDevice> SoundDevices () => ParseSoundDevices (Run ("wpctl", ["status"]) ?? string.Empty);

        public void UseSoundDevice (int id) => Run ("wpctl", ["set-default", id.ToString (CultureInfo.InvariantCulture)]);

        public WifiState? Wifi ()
        {
            var radio = Run ("nmcli", ["radio", "wifi"])?.Trim ();
            if (radio is not ("enabled" or "disabled"))
                return null;
            // No adapter, no Wi-Fi to speak of, whatever the radio switch says.
            if (Run ("nmcli", ["-t", "-f", "TYPE", "device"])?.Split ('\n').Contains ("wifi") != true)
                return null;

            var on = radio == "enabled";
            var known = Run ("nmcli", ["-t", "-f", "NAME", "connection", "show"]) ?? string.Empty;
            var list = on ? Run ("nmcli", ["-t", "-f", "IN-USE,SIGNAL,SECURITY,SSID", "device", "wifi", "list"]) : null;
            return new WifiState (on, ParseNetworks (list ?? string.Empty, known));
        }

        public BluetoothState? Bluetooth ()
        {
            var show = Run ("bluetoothctl", ["show"]);
            if (show is null || !show.Contains ("Powered:", StringComparison.Ordinal))
                return null;

            var on = show.Contains ("Powered: yes", StringComparison.Ordinal);
            return new BluetoothState (on, ParseDevices (Run ("bluetoothctl", ["devices", "Paired"]) ?? string.Empty,
                on ? Run ("bluetoothctl", ["devices", "Connected"]) ?? string.Empty : string.Empty));
        }

        public void SetVolume (int percent)
            => Run ("wpctl", ["set-volume", Sink, Math.Clamp (percent, 0, 100).ToString (CultureInfo.InvariantCulture) + "%"]);

        public void SetMuted (bool muted) => Run ("wpctl", ["set-mute", Sink, muted ? "1" : "0"]);

        public void SetWifi (bool on) => Run ("nmcli", ["radio", "wifi", on ? "on" : "off"]);

        public bool Join (string network, string? password)
            // Asked for rather than given as an argument, where anyone on the machine could read it.
            => password is null
                ? Run ("nmcli", ["--wait", "20", "device", "wifi", "connect", network], seconds: 25) is not null
                : Run ("nmcli", ["--ask", "--wait", "20", "device", "wifi", "connect", network], password + "\n", seconds: 25) is not null;

        public void SetBluetooth (bool on)
        {
            // Switched off by a key or an aeroplane mode, it will not power up until that is lifted.
            if (on)
                Run ("rfkill", ["unblock", "bluetooth"]);
            Run ("bluetoothctl", ["power", on ? "on" : "off"]);
        }

        public void Connect (string address, bool connected)
            => Run ("bluetoothctl", [connected ? "connect" : "disconnect", address], seconds: 20);

        internal static VolumeState? ParseVolume (string? text)
        {
            // "Volume: 0.22", with "[MUTED]" after it when it is.
            var words = (text ?? string.Empty).Split ((char[]?) null, StringSplitOptions.RemoveEmptyEntries);
            return words.Length >= 2 && words[0] == "Volume:" && double.TryParse (words[1], CultureInfo.InvariantCulture, out var level)
                ? new VolumeState ((int) Math.Round (level * 100), words.Contains ("[MUTED]")) : null;
        }

        /// <summary>The outputs and then the microphones, from the tree <c>wpctl status</c> draws.</summary>
        internal static IReadOnlyList<SoundDevice> ParseSoundDevices (string status)
        {
            var devices = new List<SoundDevice> ();
            var audio = false;
            bool? input = null;
            foreach (var line in status.Split ('\n')) {
                // The headings of the parts, at the left edge.
                if (line.Length > 0 && char.IsLetter (line[0])) {
                    audio = line.TrimEnd () == "Audio";
                    continue;
                }

                var words = line.TrimStart (' ', '│', '├', '└', '─').TrimEnd ();
                if (words.EndsWith (':')) {
                    input = words == "Sinks:" ? false : words == "Sources:" ? true : null;
                    continue;
                }

                if (!audio || input is not { } listens)
                    continue;

                // "*   78. Built-in Audio Analog Stereo        [vol: 0.39]"
                var inUse = words.StartsWith ('*');
                words = words.TrimStart ('*', ' ');
                var dot = words.IndexOf ('.');
                if (dot <= 0 || !int.TryParse (words.AsSpan (0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                    continue;

                var name = words[(dot + 1)..];
                var level = name.LastIndexOf ("[vol:", StringComparison.Ordinal);
                devices.Add (new SoundDevice (id, (level < 0 ? name : name[..level]).Trim (), listens, inUse));
            }

            return devices;
        }

        /// <summary>Each network once, the one in use first and then the strongest.</summary>
        internal static IReadOnlyList<WifiNetwork> ParseNetworks (string list, string known)
        {
            var saved = known.Split ('\n', StringSplitOptions.RemoveEmptyEntries).Select (line => Fields (line)[0]).ToHashSet (StringComparer.Ordinal);
            return list.Split ('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select (Fields)
                // A network that does not give its name cannot be offered.
                .Where (f => f.Count == 4 && f[3].Length > 0)
                .Select (f => new WifiNetwork (f[3], int.TryParse (f[1], CultureInfo.InvariantCulture, out var signal) ? signal : 0,
                    f[2].Length > 0 && f[2] != "--", f[0] == "*", saved.Contains (f[3])))
                .GroupBy (n => n.Name, StringComparer.Ordinal)
                .Select (g => g.OrderByDescending (n => n.Connected).ThenByDescending (n => n.Signal).First ())
                .OrderByDescending (n => n.Connected).ThenByDescending (n => n.Signal)
                .ToArray ();
        }

        internal static IReadOnlyList<BluetoothDevice> ParseDevices (string paired, string connected)
        {
            // "Device AA:BB:CC:DD:EE:FF The name of it"
            static IEnumerable<string[]> Lines (string text)
                => text.Split ('\n', StringSplitOptions.RemoveEmptyEntries).Select (l => l.Split (' ', 3)).Where (p => p.Length == 3 && p[0] == "Device");

            var live = Lines (connected).Select (p => p[1]).ToHashSet (StringComparer.Ordinal);
            return Lines (paired).Select (p => new BluetoothDevice (p[1], p[2], live.Contains (p[1])))
                .OrderByDescending (d => d.Connected).ThenBy (d => d.Name, StringComparer.CurrentCulture).ToArray ();
        }

        // One line of nmcli's terse output, where a colon or a backslash in a value has a backslash before it.
        private static List<string> Fields (string line)
        {
            var fields = new List<string> ();
            var field = new StringBuilder ();
            for (var i = 0; i < line.Length; i++) {
                if (line[i] == '\\' && i + 1 < line.Length) {
                    field.Append (line[++i]);
                } else if (line[i] == ':') {
                    fields.Add (field.ToString ());
                    field.Clear ();
                } else {
                    field.Append (line[i]);
                }
            }

            fields.Add (field.ToString ());
            return fields;
        }

        // What it printed, or null if it is not there, failed or would not finish. Arguments are passed as they
        // are, with no shell between: a network may be named anything.
        private static string? Run (string program, string[] arguments, string? input = null, int seconds = 5)
        {
            var start = new ProcessStartInfo (program) {
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add (argument);
            // The words read back are the English ones.
            start.Environment["LC_ALL"] = "C.UTF-8";
            try {
                using var process = Process.Start (start)!;
                var output = process.StandardOutput.ReadToEndAsync ();
                _ = process.StandardError.ReadToEndAsync ();
                if (input is not null)
                    process.StandardInput.Write (input);
                process.StandardInput.Close ();
                if (!process.WaitForExit (TimeSpan.FromSeconds (seconds))) {
                    process.Kill ();
                    return null;
                }

                return process.ExitCode == 0 ? output.GetAwaiter ().GetResult () : null;
            } catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) {
                return null;
            }
        }
    }
}
