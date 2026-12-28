using System.Diagnostics;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Tests
{
    public class StatusTests
    {
        private sealed class Fake : ISystemControls
        {
            private VolumeState _volume = new (40, false);
            private bool _wifi = true;

            public List<string> Heard { get; } = new ();

            private void Note (string what)
            {
                lock (Heard)
                    Heard.Add (what);
            }

            public bool Said (string what)
            {
                lock (Heard)
                    return Heard.Contains (what);
            }

            private int _output = 78;

            public VolumeState? Volume () => _volume;

            public IReadOnlyList<SoundDevice> SoundDevices () => [
                new (78, "Speakers", false, _output == 78), new (90, "Headset", false, _output == 90), new (66, "Built-in", true, true)
            ];

            public void UseSoundDevice (int id)
            {
                _output = id;
                Note ($"use {id}");
            }

            public WifiState? Wifi () => new (_wifi, _wifi ? [new ("Home", 80, true, true, true), new ("Cafe", 40, true, false, false)] : []);

            public BluetoothState? Bluetooth () => null;

            public void SetVolume (int percent)
            {
                _volume = _volume with { Percent = percent };
                Note ($"volume {percent}");
            }

            public void SetMuted (bool muted)
            {
                _volume = _volume with { Muted = muted };
                Note (muted ? "mute" : "unmute");
            }

            public void SetWifi (bool on)
            {
                _wifi = on;
                Note (on ? "wifi on" : "wifi off");
            }

            public bool Join (string network, string? password)
            {
                Note ($"join {network} {password}");
                return false;
            }

            public void SetBluetooth (bool on) => Note ("bluetooth");

            public void Connect (string address, bool connected) => Note ("connect");
        }

        [Fact]
        public void SoundDevicesAreReadFromWhatWpctlDraws ()
        {
            var devices = SystemControls.ParseSoundDevices ("""
                Audio
                 ├─ Devices:
                 │      63. Built-in Audio                      [alsa]
                 │  
                 ├─ Sinks:
                 │  *   78. Built-in Audio Analog Stereo        [vol: 0.39]
                 │      90. USB Headset                         [vol: 1.00]
                 │  
                 ├─ Sources:
                 │  *   66. Built-in Audio Analog Stereo        [vol: 1.00 MUTED]
                 │  
                 ├─ Filters:
                 │      41. dummy_source                        [Audio/Source]
                 │  
                 └─ Streams:
                        73. speech-dispatcher-dummy

                Video
                 ├─ Sources:
                 │  *   58. Integrated Camera (V4L2)
                """);

            Assert.Equal ([
                new SoundDevice (78, "Built-in Audio Analog Stereo", false, true), new SoundDevice (90, "USB Headset", false, false),
                new SoundDevice (66, "Built-in Audio Analog Stereo", true, true)
            ], devices);
        }

        [Fact]
        public void ThePanelShowsSoundAndWifiAndItsMenusChangeThem ()
        {
            using var host = new CompositorHost (800, 600);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            var controls = new Fake ();
            using var desktop = new Desktop (Color.Black, null, () => [], _ => { }, controls: controls);
            desktop.Show ();

            void Until (Func<bool> condition)
            {
                var clock = Stopwatch.StartNew ();
                while (!condition ()) {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                    backend.DoEvents ();
                    Thread.Sleep (5);
                }
            }

            void Click (double x, double y) => host.Do (compositor => {
                compositor.Seat.PointerMoved (x, y);
                compositor.Seat.PointerButton (0x110, true);
                compositor.Seat.PointerButton (0x110, false);
            });

            var sound = desktop.Status[StatusKind.Sound];
            var wifi = desktop.Status[StatusKind.Wifi];
            // Asked for on the panel's own clock; there is no Bluetooth here, so no button for it.
            Until (() => sound.Visible && wifi.Visible);
            Assert.False (desktop.Status[StatusKind.Bluetooth].Visible);

            var panel = new SkiaSharp.SKColor (0x14, 0x19, 0x22);
            Until (() => host.Pixel (700, 4) == panel);

            Click (sound.Left + sound.Width / 2, Desktop.PanelHeight / 2);
            Until (() => desktop.StatusOpen?.Kind == StatusKind.Sound);
            // A press at the far end of the slider, wherever the menu came to be.
            var slider = desktop.StatusOpen!.Slider!;
            var frame = desktop.StatusOpen;
            Until (() => host.Invoke (() => host.Compositor.Layers.Any (l => l.IsMapped && l.Surface.Size.Width == StatusMenu.Width_)));
            var origin = host.Invoke (() => host.Compositor.Layers.Last (l => l.IsMapped && l.Surface.Size.Width == StatusMenu.Width_).Origin);
            Click (origin.X + slider.Left + slider.Width - 1, origin.Y + slider.Top + slider.Height / 2);
            Until (() => controls.Said ("volume 100") && frame.Slider!.Value == 100);
            desktop.StatusOpen!.Items[0].PerformClick ();
            Until (() => controls.Said ("mute") && desktop.StatusOpen!.Items[0].Text == "Unmute");
            // Two outputs are offered; the one microphone is no choice at all.
            Until (() => desktop.StatusOpen!.Items.Select (b => b.Text).SequenceEqual (["Unmute", "✓ Speakers", "Headset"]));
            desktop.StatusOpen!.Items[2].PerformClick ();
            Until (() => controls.Said ("use 90") && desktop.StatusOpen!.Items.Any (b => b.Text == "✓ Headset"));

            // Another button's menu takes its place.
            desktop.ToggleStatus (StatusKind.Wifi);
            var menu = desktop.StatusOpen!;
            Assert.Equal (["Turn Wi-Fi off", "✓ Home", "Cafe"], menu.Items.Select (b => b.Text));
            // One not known asks for its password.
            menu.Items[2].PerformClick ();
            Assert.NotNull (menu.Password);
            menu.Password!.Text = "secret";
            menu.Items[0].PerformClick ();
            Until (() => controls.Said ("wifi off") && menu.Items.Count == 1);
            Assert.True (wifi.Struck);

            desktop.ToggleStatus (StatusKind.Wifi);
            Until (() => desktop.StatusOpen is null);
            Assert.Empty (host.Failures);
        }

        [Fact]
        public void TheVolumeIsReadWithWhetherItIsMuted ()
        {
            Assert.Equal (new VolumeState (22, false), SystemControls.ParseVolume ("Volume: 0.22\n"));
            Assert.Equal (new VolumeState (100, true), SystemControls.ParseVolume ("Volume: 1.00 [MUTED]\n"));
            Assert.Null (SystemControls.ParseVolume (null));
            Assert.Null (SystemControls.ParseVolume ("Node not found\n"));
        }

        [Fact]
        public void ANetworkIsListedOnceWithTheOneInUseFirst ()
        {
            var networks = SystemControls.ParseNetworks (
                " :90:WPA2:Loud\n :40:WPA2:Home\n*:55:WPA2:Home\n :70::Cafe\\: open\n :80:WPA2:\n", "Home\nWired connection 1\n");

            Assert.Equal (["Home", "Loud", "Cafe: open"], networks.Select (n => n.Name));
            Assert.Equal (new WifiNetwork ("Home", 55, true, true, true), networks[0]);
            Assert.False (networks[1].Known);
            Assert.False (networks[2].Secured);
        }

        [Fact]
        public void PairedDevicesSayWhetherTheyAreConnected ()
        {
            var devices = SystemControls.ParseDevices (
                "Device 00:11:22:33:44:55 A mouse\nDevice 66:77:88:99:AA:BB Head phones\n", "Device 66:77:88:99:AA:BB Head phones\n");

            Assert.Equal ([new BluetoothDevice ("66:77:88:99:AA:BB", "Head phones", true), new BluetoothDevice ("00:11:22:33:44:55", "A mouse", false)], devices);
        }
    }
}
