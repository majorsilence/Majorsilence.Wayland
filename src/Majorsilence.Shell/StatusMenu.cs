using System.Globalization;
using Majorsilence.Forms;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    internal enum StatusKind { Sound, Wifi, Bluetooth }

    /// <summary>What opens from the panel's sound, Wi-Fi and Bluetooth buttons.</summary>
    internal sealed class StatusMenu : Form
    {
        public const int Width_ = 280;
        private const int Row = 34, Pad = 8, Networks = 8;

        private readonly Panel _card = new ();
        private readonly StatusMonitor _status;
        private readonly Action? _more;
        private readonly IBluetoothPairing? _pairing;
        private bool _searching;
        private string? _asking, _trouble;
        private int _top;
        private IReadOnlyList<SoundDevice> _shown = [];

        /// <param name="more">Opens the full settings for this, if there is a program for that.</param>
        public StatusMenu (StatusKind kind, StatusMonitor status, Action? more, IBluetoothPairing? pairing = null)
        {
            _pairing = kind == StatusKind.Bluetooth ? pairing : null;
            Kind = kind;
            _status = status;
            _more = more;
            Text = kind.ToString ();
            KeyPreview = true;
            BackColor = System.Drawing.Color.Transparent;
            _card.StyleClasses.Add ("card");
            Controls.Add (_card);
            Fill ();
            _status.Changed += Refresh_;
            FormClosed += (_, _) => _status.Changed -= Refresh_;
            if (_pairing is { } finding) {
                // Heard on the bus's threads.
                var here = Majorsilence.Forms.Backends.Platform.Backend;
                void Heard () => here.Post (() => {
                    if (!IsDisposed)
                        Fill ();
                });
                finding.Changed += Heard;
                FormClosed += (_, _) => {
                    finding.Changed -= Heard;
                    if (_searching)
                        finding.Search (false);
                };
            }
            KeyDown += OnKey;
        }

        public StatusKind Kind { get; }

        /// <summary>The lines that can be chosen, top first.</summary>
        public List<Button> Items { get; } = new ();

        /// <summary>The level, in the sound menu.</summary>
        public Slider? Slider { get; private set; }

        /// <summary>Where a new network's password is typed, once it is wanted.</summary>
        public TextBox? Password { get; private set; }

        private void Refresh_ ()
        {
            // Not from under someone typing, nor the slider from under the finger on it.
            if (IsDisposed || _asking is not null)
                return;

            if (Kind == StatusKind.Sound && Slider is { } slider && _status.Volume is { } volume && _shown.SequenceEqual (_status.SoundDevices)) {
                if (!slider.Dragging)
                    slider.Value = volume.Percent;
                Items[0].Text = volume.Muted ? "Unmute" : "Mute";
                return;
            }

            Fill ();
        }

        private void Fill ()
        {
            foreach (var old in _card.Controls.ToArray ()) {
                _card.Controls.Remove (old);
                old.Dispose ();
            }

            Items.Clear ();
            (Slider, Password) = (null, null);
            _top = Pad;
            switch (Kind) {
                case StatusKind.Sound:
                    Sound ();
                    break;
                case StatusKind.Wifi:
                    Wifi ();
                    break;
                case StatusKind.Bluetooth:
                    Bluetooth ();
                    break;
            }

            if (_more is not null)
                Line (Kind == StatusKind.Sound ? "Sound settings" : Kind == StatusKind.Wifi ? "Network settings" : "Bluetooth settings", () => {
                    Close ();
                    _more ();
                });

            Size = new Size (Width_, _top + Pad);
            _card.SetBounds (0, 0, Width_, _top + Pad);
        }

        private void Sound ()
        {
            if (_status.Volume is not { } volume)
                return;

            var heading = Say (Percent (volume.Percent), "heading");
            var slider = new Slider { Value = volume.Percent };
            slider.SetBounds (Pad + 10, _top, Width_ - 2 * Pad - 20, 28);
            slider.ValueChanged += () => {
                heading.Text = Percent (slider.Value);
                if (slider.Value != _status.Volume?.Percent)
                    _status.SetVolume (slider.Value);
            };
            _card.Controls.Add (slider);
            Slider = slider;
            _top += 32;
            Line (volume.Muted ? "Unmute" : "Mute", () => _status.SetMuted (_status.Volume?.Muted != true));
            // Only where there is a choice to be made.
            _shown = _status.SoundDevices;
            foreach (var input in (ReadOnlySpan<bool>) [false, true]) {
                var devices = _shown.Where (d => d.Input == input).ToArray ();
                if (devices.Length < 2)
                    continue;

                Say (input ? "Microphone" : "Output", "heading");
                foreach (var device in devices)
                    Line ((device.InUse ? "✓ " : string.Empty) + device.Name, () => {
                        if (!device.InUse)
                            _status.UseSoundDevice (device.Id);
                    });
            }

            static string Percent (int value) => string.Create (CultureInfo.CurrentCulture, $"Volume {value}%");
        }

        private void Wifi ()
        {
            if (_status.Wifi is not { } wifi)
                return;

            Line (wifi.Enabled ? "Turn Wi-Fi off" : "Turn Wi-Fi on", () => {
                // A password being asked for is wanted no longer.
                (_asking, _trouble) = (null, null);
                _status.SetWifi (!wifi.Enabled);
            });
            foreach (var network in wifi.Networks.Take (Networks)) {
                var name = network.Name;
                var text = (network.Connected ? "✓ " : string.Empty) + name;
                var detail = string.Create (CultureInfo.CurrentCulture, $"{(network.Secured && !network.Known ? "locked  " : string.Empty)}{network.Signal}%");
                Line (text, () => {
                    if (network.Connected)
                        return;

                    if (network.Secured && !network.Known) {
                        (_asking, _trouble) = (name, null);
                        Fill ();
                        Password?.Focus ();
                    } else {
                        Join (name, null);
                    }
                }, detail);
                if (_asking == name)
                    Ask (name);
            }

            if (_trouble is not null)
                Say (_trouble, "muted");
        }

        private void Ask (string network)
        {
            var box = new TextBox { PasswordCharacter = '•', Placeholder = "Password, then Enter" };
            box.SetBounds (Pad, _top, Width_ - 2 * Pad, Row - 4);
            box.KeyDown += (_, e) => {
                if (e.KeyCode != Keys.Enter || box.Text.Length == 0)
                    return;

                e.Handled = true;
                Join (network, box.Text);
            };
            _card.Controls.Add (box);
            Password = box;
            _top += Row;
        }

        private async void Join (string network, string? password)
        {
            (_asking, _trouble) = (null, "Connecting…");
            Fill ();
            var joined = await _status.JoinAsync (network, password);
            if (IsDisposed)
                return;

            _trouble = joined ? null : $"Could not connect to {TaskList.Verbatim (network)}.";
            Fill ();
        }

        private void Bluetooth ()
        {
            if (_status.Bluetooth is not { } bluetooth)
                return;

            Line (bluetooth.Powered ? "Turn Bluetooth off" : "Turn Bluetooth on", () => _status.SetBluetooth (!bluetooth.Powered));
            if (!bluetooth.Powered)
                return;

            foreach (var device in bluetooth.Devices)
                Line ((device.Connected ? "✓ " : string.Empty) + device.Name, () => _status.Connect (device.Address, !device.Connected),
                    device.Connected ? "connected" : null);
            if (bluetooth.Devices.Count == 0)
                Say ("No paired devices.", "muted");
            if (_pairing is not null)
                Pairing (_pairing);
        }

        private void Pairing (IBluetoothPairing pairing)
        {
            if (!_searching) {
                Line ("Pair a new device", () => {
                    _searching = true;
                    pairing.Search (true);
                    Fill ();
                });
                return;
            }

            Say (pairing.Status ?? "Looking for devices…", "heading");
            if (pairing.Prompt is { } prompt) {
                Say (prompt.Text, "muted");
                if (prompt.Asks == PairingAsks.YesNo) {
                    Line ("Yes, pair", () => pairing.Answer (true));
                    Line ("No", () => pairing.Answer (false));
                } else if (prompt.Asks == PairingAsks.Code) {
                    var box = new TextBox { Placeholder = "Code, then Enter" };
                    box.SetBounds (Pad, _top, Width_ - 2 * Pad, Row - 4);
                    box.KeyDown += (_, e) => {
                        if (e.KeyCode != Keys.Enter || box.Text.Length == 0)
                            return;

                        e.Handled = true;
                        pairing.Answer (true, box.Text);
                    };
                    _card.Controls.Add (box);
                    Password = box;
                    _top += Row;
                    box.Focus ();
                }

                return;
            }

            foreach (var device in pairing.Found.Take (Networks))
                Line (device.Name, () => pairing.Pair (device.Path));
        }

        private Label Say (string text, string style)
        {
            var label = new Label { Text = text, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            label.StyleClasses.Add (style);
            label.SetBounds (Pad + 10, _top, Width_ - 2 * Pad - 10, Row - 8);
            _card.Controls.Add (label);
            _top += Row - 6;
            return label;
        }

        private void Line (string text, Action act, string? detail = null)
        {
            var room = detail is null ? Width_ - 2 * Pad : Width_ - 2 * Pad - 96;
            var button = new GlyphButton (Glyph.None) {
                Text = TaskList.Verbatim (text), AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding (10, 0, 0, 0)
            };
            button.StyleClasses.Add ("row");
            button.SetBounds (Pad, _top, room, Row - 2);
            button.Click += (_, _) => act ();
            _card.Controls.Add (button);
            Items.Add (button);
            if (detail is not null) {
                var note = new Label { Text = detail, TextAlign = ContentAlignment.MiddleRight };
                note.StyleClasses.Add ("muted");
                note.SetBounds (Pad + room, _top, 90, Row - 2);
                _card.Controls.Add (note);
            }

            _top += Row;
        }

        private void OnKey (object? sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Escape)
                return;

            Close ();
            e.Handled = true;
        }
    }
}
