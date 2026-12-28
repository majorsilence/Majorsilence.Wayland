using Majorsilence.Forms.Backends;

namespace Majorsilence.Shell
{
    /// <summary>
    /// Keeps what the panel knows of sound and radios up to date, off the thread that draws, and carries what
    /// is chosen back. Used from that thread, which is also where <see cref="Changed"/> is raised.
    /// </summary>
    internal sealed class StatusMonitor (ISystemControls controls)
    {
        private bool _looking, _again;
        private int _ticks;
        private Task _doing = Task.CompletedTask;

        public VolumeState? Volume { get; private set; }

        public IReadOnlyList<SoundDevice> SoundDevices { get; private set; } = [];

        public WifiState? Wifi { get; private set; }

        public BluetoothState? Bluetooth { get; private set; }

        public event Action? Changed;

        /// <summary>Called each second: the volume, which keys change too, is looked at more often than the rest.</summary>
        public void Tick ()
        {
            _ticks++;
            if (_ticks % 10 == 1)
                Look (all: true);
            else if (_ticks % 2 == 1)
                Look (all: false);
        }

        public void SetVolume (int percent)
        {
            // Shown at once; the machine follows.
            if (Volume is { } volume)
                Volume = volume with { Percent = Math.Clamp (percent, 0, 100) };
            Changed?.Invoke ();
            Do (() => controls.SetVolume (percent));
        }

        public void SetMuted (bool muted)
        {
            if (Volume is { } volume)
                Volume = volume with { Muted = muted };
            Changed?.Invoke ();
            Do (() => controls.SetMuted (muted));
        }

        public void UseSoundDevice (int id) => Do (() => controls.UseSoundDevice (id));

        public void SetWifi (bool on) => Do (() => controls.SetWifi (on));

        public void SetBluetooth (bool on) => Do (() => controls.SetBluetooth (on));

        public void Connect (string address, bool connected) => Do (() => controls.Connect (address, connected));

        public async Task<bool> JoinAsync (string network, string? password)
        {
            var joined = await Task.Run (() => controls.Join (network, password));
            Platform.Backend.Post (() => Look (all: true));
            return joined;
        }

        // One after another, in the order they were asked for: a slider sends many.
        private void Do (Action action)
        {
            var backend = Platform.Backend;
            _doing = _doing.ContinueWith (_ => {
                action ();
                backend.Post (() => Look (all: true));
            }, TaskScheduler.Default);
        }

        private async void Look (bool all)
        {
            // A slow answer is waited for rather than asked for twice.
            if (_looking) {
                _again |= all;
                return;
            }

            _looking = true;
            var backend = Platform.Backend;
            var (volume, sounds, wifi, bluetooth) = await Task.Run (() => (controls.Volume (), all ? controls.SoundDevices () : [],
                all ? controls.Wifi () : null, all ? controls.Bluetooth () : null));
            backend.Post (() => {
                _looking = false;
                var changed = volume != Volume;
                Volume = volume;
                if (all) {
                    changed |= !sounds.SequenceEqual (SoundDevices) || !Same (wifi, Wifi) || !Same (bluetooth, Bluetooth);
                    (SoundDevices, Wifi, Bluetooth) = (sounds, wifi, bluetooth);
                }

                if (changed)
                    Changed?.Invoke ();
                if (_again) {
                    _again = false;
                    Look (all: true);
                }
            });
        }

        private static bool Same (WifiState? one, WifiState? other)
            => one?.Enabled == other?.Enabled && (one?.Networks ?? []).SequenceEqual (other?.Networks ?? []);

        private static bool Same (BluetoothState? one, BluetoothState? other)
            => one?.Powered == other?.Powered && (one?.Devices ?? []).SequenceEqual (other?.Devices ?? []);
    }
}
