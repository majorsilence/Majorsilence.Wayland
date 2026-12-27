using System.ComponentModel;
using System.Diagnostics;
using Majorsilence.Shell;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor.Hardware
{
    /// <summary>
    /// A compositor on the machine's own monitor, keyboard and pointer, with no desktop underneath. All of it
    /// runs from the compositor's event loop.
    /// </summary>
    internal sealed class HardwareBackend : IDisposable
    {
        private readonly ISession _session;
        private readonly DrmDisplay _display;
        private readonly List<IDisposable> _owned = new ();
        private readonly Backlight _backlight = new ();
        private Action? _woken;

        public HardwareBackend (ISession session, double scale, bool useGpu = true, InputSettings? settings = null)
        {
            _session = session;
            try {
                _display = DrmDisplay.Open (session);
            } catch {
                session.Dispose ();
                throw;
            }

            try {
                // The card that drives the monitor draws for it too, if it is a real one.
                var gpu = useGpu ? EglGpu.TryCreate (_display.CardPath, _display.Descriptor) : null;
                var composes = gpu is { IsHardware: true } && _display.TryUse (gpu);
                if (useGpu && gpu is null)
                    gpu = EglGpu.TryCreate ();
                int Logical (int pixels) => (int) Math.Round (pixels / scale);
                Compositor = new Compositor (Logical (_display.Width), Logical (_display.Height), scale, gpu, composes,
                    new SKSizeI (_display.Width, _display.Height));
                Console.WriteLine (composes ? "Drawing on the GPU" : "Drawing in memory");
                _display.Picture = () => Compositor.Picture;
                _display.Paint = canvas => Compositor.Paint (canvas, cursor: true);
                Compositor.Output.Describe (_display.Name, _display.Refresh);
                var seat = Compositor.Seat;
                seat.DrawsPointer = true;
                settings ??= new InputSettings ();
                var usual = File.Exists (InputSettings.SystemKeyboard) ? File.ReadAllLines (InputSettings.SystemKeyboard) : [];
                var keymap = DefaultKeymap.Load (settings.Names (usual, Environment.GetEnvironmentVariable));
                seat.SetKeymap (keymap);
                var keyboard = new Keyboard (seat, keymap);
                _owned.Add (keyboard);
                // Not while locked: leaving could hand the console it was started from to whoever is there.
                keyboard.QuitRequested += () => {
                    if (!Compositor.IsLocked)
                        QuitRequested?.Invoke ();
                };
                var input = new InputDevices (session, seat, keyboard, Compositor.Output.Width, Compositor.Output.Height, settings);
                _owned.Add (input);
                var hotplug = new Hotplug ();
                _owned.Add (hotplug);

                // While another console is in front, this waits until it is our turn again.
                var (active, changed) = (true, false);
                void Rescan ()
                {
                    changed = false;
                    _display.Rescan ();
                    Compositor.Output.Describe (_display.Name, _display.Refresh);
                    Compositor.Resize (Logical (_display.Width), Logical (_display.Height), new SKSizeI (_display.Width, _display.Height));
                    input.Resize (Compositor.Output.Width, Compositor.Output.Height);
                    _display.Apply ();
                    Console.WriteLine (_display.Disconnected ? "No monitor is connected" : $"Now showing on {Description}");
                }

                hotplug.Changed += () => {
                    if (active)
                        Rescan ();
                    else
                        changed = true;
                };

                Compositor.Bindings.Media = Media;
                // The monitors may have changed while the machine slept.
                _woken = () => {
                    if (active)
                        Rescan ();
                };

                keyboard.SwitchRequested += session.SwitchTo;
                session.ActiveChanged += now => {
                    active = now;
                    if (active) {
                        _display.Resume ();
                        input.Resume ();
                        if (changed)
                            Rescan ();
                    } else {
                        _display.Suspend ();
                        input.Suspend ();
                    }
                };
                if (session.Descriptor >= 0)
                    Watch (session.Descriptor, session.Dispatch);

                Compositor.BlankedChanged += () => _display.Power (!Compositor.IsBlanked);
                Compositor.Presented += _display.Show;
                Compositor.Gamma = _display;
                Compositor.ReportsFrames = true;
                _display.Sent += Compositor.FrameSent;
                // The time, then how it is known: in step with the screen, and by the hardware's own clock.
                _display.Shown += (seconds, microseconds, sequence) => Compositor.FrameShown (seconds, microseconds * 1000, sequence,
                    WpPresentationFeedbackKind.Vsync | WpPresentationFeedbackKind.HwClock | WpPresentationFeedbackKind.HwCompletion);
                _display.Apply ();
                Watch (_display.Descriptor, _display.Dispatch);
                Watch (input.Descriptor, input.Dispatch);
                Watch (hotplug.Descriptor, hotplug.Dispatch);
                input.Dispatch ();
            } catch {
                Dispose ();
                throw;
            }
        }

        public Compositor Compositor { get; } = null!;

        public string Description => $"{_display.Name} at {_display.Width}x{_display.Height}";

        public event Action? QuitRequested;

        /// <summary>
        /// Uses <paramref name="startLocker"/> to lock when the session is asked to and, unless
        /// <paramref name="beforeSleep"/> is false, before the machine sleeps.
        /// </summary>
        public void LockWith (Action startLocker, bool beforeSleep)
        {
            var guard = new SuspendLock (Compositor, startLocker,
                beforeSleep ? _session.HoldSleep : static () => { }, _session.AllowSleep);
            Compositor.LockWhenIdle = guard.Lock;
            _session.LockAsked += guard.Lock;
            _session.Sleeping += going => {
                if (beforeSleep)
                    guard.Sleeping (going);
                if (!going) {
                    // Opening the lid is somebody being there.
                    Compositor.Activity ();
                    _woken?.Invoke ();
                }
            };
        }

        private void Media (MediaKey key)
        {
            const string speakers = "@DEFAULT_AUDIO_SINK@", microphone = "@DEFAULT_AUDIO_SOURCE@";
            switch (key) {
                case MediaKey.Mute:
                    Sound (LevelKind.Volume, "set-mute", speakers, "toggle");
                    break;
                case MediaKey.VolumeDown:
                    Sound (LevelKind.Volume, "set-volume", speakers, "5%-");
                    break;
                case MediaKey.VolumeUp:
                    // Not beyond full, where it only distorts.
                    Sound (LevelKind.Volume, "set-volume", "-l", "1.0", speakers, "5%+");
                    break;
                case MediaKey.MicrophoneMute:
                    Sound (LevelKind.Microphone, "set-mute", microphone, "toggle");
                    break;
                default:
                    if (_backlight.Step (key == MediaKey.BrightnessUp ? 1 : -1) is var (device, value, percent)) {
                        _session.SetBrightness (device, value);
                        Compositor.Adjust (LevelKind.Brightness, percent);
                    }

                    break;
            }
        }

        // PipeWire's own tool; left to run, and what it has changed told of once it has.
        private void Sound (LevelKind kind, params string[] arguments)
        {
            try {
                var run = new Process { StartInfo = new ProcessStartInfo ("wpctl", arguments), EnableRaisingEvents = true };
                run.Exited += (_, _) => {
                    Compositor.Adjust (kind);
                    run.Dispose ();
                };
                run.Start ();
            } catch (Win32Exception ex) {
                Console.Error.WriteLine ($"Could not change the volume: {ex.Message}");
            }
        }

        public void Dispose ()
        {
            // Input first, so that nothing reaches a compositor on its way out.
            for (var i = _owned.Count - 1; i >= 0; i--)
                _owned[i].Dispose ();
            _owned.Clear ();
            // The GPU draws through the card: it lets go of the monitor, then goes, then the card is closed.
            _display.ReleaseScreen ();
            Compositor?.Dispose ();
            _display.Dispose ();
            _session.Dispose ();
        }

        // Owned by the server, which removes it when it goes.
        private void Watch (int descriptor, Action ready)
            => Compositor.Server.WatchDescriptor (descriptor, WaylandDescriptorEvents.Readable, _ => ready ());
    }
}
