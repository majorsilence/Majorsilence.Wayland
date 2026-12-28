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
    internal sealed class HardwareBackend : IScreenModes, IDisposable
    {
        private readonly ISession _session;
        private readonly DrmDisplay _display;
        private readonly List<IDisposable> _owned = new ();
        private readonly Backlight _backlight = new ();
        // Who the play and skip keys are for.
        private MediaPlayers? _players;
        private Action? _woken;
        private Func<DisplayMode, bool>? _use;
        private Action<Preferences>? _apply;
        private double _scale;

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
                _scale = scale;
                int Logical (int pixels) => (int) Math.Round (pixels / _scale);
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
                var (applied, layout) = (settings, settings.Names (usual, Environment.GetEnvironmentVariable).Layout ?? "us");
                Machine = new Preferences {
                    Layout = layout, Tap = settings.Tap, NaturalScroll = settings.NaturalScroll,
                    Speed = (int) Math.Round ((settings.Speed ?? 0) * Preferences.FastestPointer),
                    Scale = (int) Math.Round (scale * 100), SharpX11 = true, StickyKeys = false
                };
                var (asStarted, inForce) = (settings, Machine);
                _apply = wanted => {
                    if (wanted.Layout is { } named && named != inForce.Layout) {
                        // The one it started with keeps its variant.
                        var next = named == Machine.Layout ? asStarted : asStarted with { Layout = named };
                        var map = DefaultKeymap.Load (next.Names (usual, Environment.GetEnvironmentVariable));
                        keyboard.SetKeymap (map);
                        seat.SetKeymap (map);
                    }

                    var behaves = applied with {
                        Tap = wanted.Tap ?? applied.Tap, NaturalScroll = wanted.NaturalScroll ?? applied.NaturalScroll,
                        // The speed it started with may be none at all, which leaves each device its own.
                        Speed = wanted.Speed is { } speed && speed != Machine.Speed
                            ? speed / (double) Preferences.FastestPointer : asStarted.Speed ?? (inForce.Speed != Machine.Speed ? 0 : null)
                    };
                    if (behaves != applied) {
                        applied = behaves;
                        input.Configure (behaves, active);
                    }

                    if (wanted.Scale is { } percent && percent != inForce.Scale) {
                        // What it started with may be finer than hundredths.
                        _scale = percent == Machine.Scale ? scale : percent / 100.0;
                        Compositor.SetScale (_scale);
                        input.Resize (Compositor.Output.Width, Compositor.Output.Height);
                    }

                    if (wanted.Mode != inForce.Mode && Chosen (wanted.Mode) is { } mode)
                        Use (mode);

                    Compositor.SharpX11 = wanted.SharpX11 ?? true;
                    keyboard.Sticky = wanted.StickyKeys == true;
                    inForce = wanted;
                };
                void Rescan ()
                {
                    changed = false;
                    _display.Rescan ();
                    // Back to what was chosen for this monitor, which looking again forgets.
                    if (Chosen (inForce.Mode) is { } mode)
                        _display.Use (mode);
                    Reshow ();
                    Console.WriteLine (_display.Disconnected ? "No monitor is connected" : $"Now showing on {Description}");
                    Compositor.ScreenWasChanged ();
                }

                // The mode saved, if it was chosen for the monitor in use.
                DisplayMode? Chosen (string? saved)
                    => saved?.Split (' ') is [var monitor, var mode] && monitor == _display.Name ? DisplayMode.Parse (mode) : null;

                // Everything made to fit the monitor's mode, and put on it.
                void Reshow ()
                {
                    Compositor.Output.Describe (_display.Name, _display.Refresh);
                    Compositor.Resize (Logical (_display.Width), Logical (_display.Height), new SKSizeI (_display.Width, _display.Height));
                    input.Resize (Compositor.Output.Width, Compositor.Output.Height);
                    _display.Apply ();
                }

                _use = mode => {
                    if (!_display.Use (mode))
                        return false;

                    Reshow ();
                    return true;
                };
                Compositor.ScreenModes = this;

                hotplug.Changed += () => {
                    if (active)
                        Rescan ();
                    else
                        changed = true;
                };

                _players = MediaPlayers.TryStart (Environment.GetEnvironmentVariable ("DBUS_SESSION_BUS_ADDRESS"));
                if (_players is not null)
                    _owned.Add (_players);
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

        public string Name => _display.Name;

        public IReadOnlyList<DisplayMode> Modes => _display.Modes;

        public DisplayMode Mode => _display.Mode;

        public bool Use (DisplayMode mode) => _use?.Invoke (mode) == true;

        /// <summary>The keyboard, pointer and screen as they were started with.</summary>
        public Preferences Machine { get; private set; } = new ();

        /// <summary>
        /// Puts the machine to sleep for being left alone, unless music or a video is playing: heard is not
        /// left alone, though nothing on screen says so.
        /// </summary>
        public void Suspend ()
        {
            var playing = _players?.IsPlayingAsync () ?? Task.FromResult (false);
            _ = playing.ContinueWith (found => {
                if (found.Result)
                    return;

                try {
                    Process.Start (new ProcessStartInfo ("systemctl", ["suspend"]))?.Dispose ();
                } catch (System.ComponentModel.Win32Exception ex) {
                    Console.Error.WriteLine ($"The machine could not be put to sleep: {ex.Message}");
                }
            }, TaskScheduler.Default);
        }

        /// <summary>Changes them; a null leaves that one be. On the compositor's thread.</summary>
        public void Apply (Preferences wanted) => _apply?.Invoke (wanted);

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
                case MediaKey.PlayPause or MediaKey.Play or MediaKey.Pause or MediaKey.Stop or MediaKey.Next or MediaKey.Previous:
                    _players?.Send (Enum.Parse<PlayerCommand> (key.ToString ()));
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
