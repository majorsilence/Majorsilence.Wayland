using System.ComponentModel;
using System.Diagnostics;
using Majorsilence.Shell;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor.Hardware
{
    /// <summary>
    /// A compositor on the machine's own monitors, keyboard and pointer, with no desktop underneath. All of it
    /// runs from the compositor's event loop.
    /// </summary>
    internal sealed class HardwareBackend : IScreenModes, IGamma, IDisposable
    {
        private readonly ISession _session;
        private readonly DrmCard _card;
        // In the order they lie, the main one first.
        private readonly List<DrmDisplay> _displays = new ();
        private readonly Dictionary<DrmDisplay, Output> _outputs = new ();
        // Set if the card draws for its monitors.
        private EglGpu? _composer;
        // What a night light asked of the main monitor, for those that come later.
        private ushort[]? _ramps;
        private readonly List<IDisposable> _owned = new ();
        private readonly Backlight _backlight = new ();
        // Who the play and skip keys are for.
        private MediaPlayers? _players;
        private Action? _woken;
        private Func<string, DisplayMode, bool>? _use;
        private Action<Preferences>? _apply;
        // What it was started with, and what has been chosen since.
        private readonly double _scale;
        private Preferences _chosen = new ();

        public HardwareBackend (ISession session, double scale, bool useGpu = true, InputSettings? settings = null)
        {
            _session = session;
            try {
                _card = DrmCard.Open (session);
            } catch {
                session.Dispose ();
                throw;
            }

            try {
                foreach (var monitor in _card.Scan ())
                    if (Drive (monitor) is { } display)
                        _displays.Add (display);
                if (_displays.Count == 0)
                    throw new IOException ("No monitor could be used.");

                // The card that drives the monitors draws for them too, if it is a real one.
                var gpu = useGpu ? EglGpu.TryCreate (_card.Path, _card.Descriptor) : null;
                var composes = gpu is { IsHardware: true } && Main.TryUse (gpu);
                if (composes)
                    _composer = gpu;
                if (useGpu && gpu is null)
                    gpu = EglGpu.TryCreate ();
                _scale = scale;
                Compositor = new Compositor (Logical (Main, Main.Width), Logical (Main, Main.Height), scale, gpu, composes,
                    new SKSizeI (Main.Width, Main.Height));
                Console.WriteLine (composes ? "Drawing on the GPU" : "Drawing in memory");
                Compositor.PrimaryOutput.Describe (Main.Name, Main.Refresh);
                Connect (Main, Compositor.PrimaryOutput);
                foreach (var display in _displays.Skip (1))
                    Join (display, at: null);
                var seat = Compositor.Seat;
                seat.DrawsPointer = true;
                settings ??= new InputSettings ();
                var usual = InputSettings.SystemLines ();
                var keymap = DefaultKeymap.Load (settings.Names (usual, Environment.GetEnvironmentVariable));
                seat.SetKeymap (keymap);
                var keyboard = new Keyboard (seat, keymap);
                _owned.Add (keyboard);
                // Not while locked: leaving could hand the console it was started from to whoever is there.
                keyboard.QuitRequested += () => {
                    if (!Compositor.IsLocked)
                        QuitRequested?.Invoke ();
                };
                var input = new InputDevices (session, seat, keyboard, Compositor, settings);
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

                    if (wanted.Scale != inForce.Scale || wanted.Scales != inForce.Scales) {
                        _chosen = wanted;
                        Compositor.SetScale (output => ScaleOf (_displays.First (d => _outputs[d] == output)));
                        input.ScreensChanged ();
                    }

                    if (wanted.Screens != inForce.Screens) {
                        Arrange (wanted.Screens);
                        input.ScreensChanged ();
                        Compositor.ScreenWasChanged ();
                    }

                    if (wanted.Modes != inForce.Modes)
                        foreach (var display in _displays)
                            if (Chosen (wanted.Modes, display) is { } mode && mode != display.Mode && display.Use (mode))
                                Fit (display);

                    Compositor.SharpX11 = wanted.SharpX11 ?? true;
                    keyboard.Sticky = wanted.StickyKeys == true;
                    inForce = wanted;
                };
                void Rescan ()
                {
                    changed = false;
                    Look (_card.Scan (), inForce.Modes);
                    Arrange (inForce.Screens);
                    input.ScreensChanged ();
                    foreach (var display in _displays)
                        display.Apply ();
                    Console.WriteLine (Main.Disconnected ? "No monitor is connected" : $"Now showing on {Description}");
                    Compositor.ScreenWasChanged ();
                }

                // Everything made to fit the monitor's mode, and put on it.
                void Fit (DrmDisplay display)
                {
                    Resize (display);
                    input.ScreensChanged ();
                    display.Apply ();
                }

                _use = (monitor, mode) => {
                    if (_displays.Find (d => d.Name == monitor) is not { } display || !display.Use (mode))
                        return false;

                    Fit (display);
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
                        foreach (var display in _displays)
                            display.Resume ();
                        input.Resume ();
                        if (changed)
                            Rescan ();
                    } else {
                        foreach (var display in _displays)
                            display.Suspend ();
                        input.Suspend ();
                    }
                };
                if (session.Descriptor >= 0)
                    Watch (session.Descriptor, session.Dispatch);

                Compositor.BlankedChanged += () => {
                    foreach (var display in _displays)
                        display.Power (!Compositor.IsBlanked);
                };
                Compositor.Presented += () => {
                    foreach (var display in _displays)
                        display.Show ();
                };
                Compositor.Gamma = this;
                Compositor.ReportsFrames = true;
                foreach (var display in _displays)
                    display.Apply ();
                Watch (_card.Descriptor, () => _card.Dispatch (_displays));
                Watch (input.Descriptor, input.Dispatch);
                Watch (hotplug.Descriptor, hotplug.Dispatch);
                input.Dispatch ();
            } catch {
                Dispose ();
                throw;
            }
        }

        public Compositor Compositor { get; } = null!;

        // The first screen's.
        private DrmDisplay Main => _displays[0];

        // What it started with may be finer than hundredths.
        private double ScaleOf (DrmDisplay display)
            => _chosen.ScaleOf (display.Name) is { } percent && percent != Machine.Scale ? percent / 100.0 : _scale;

        private int Logical (DrmDisplay display, int pixels) => (int) Math.Round (pixels / ScaleOf (display));

        // The mode saved, if it was chosen for this monitor.
        private static DisplayMode? Chosen (string? saved, DrmDisplay display)
            => PerScreen.Of (saved, display.Name) is { } mode ? DisplayMode.Parse (mode) : null;

        // One that cannot be used must not keep the others from being.
        private DrmDisplay? Drive (DrmDisplay.Monitor monitor)
        {
            try {
                return new DrmDisplay (_card.Descriptor, monitor);
            } catch (IOException ex) {
                Console.Error.WriteLine (ex.Message);
                return null;
            }
        }

        // Has a display show an output.
        private void Connect (DrmDisplay display, Output output)
        {
            _outputs[display] = output;
            display.Picture = () => Compositor.PictureOf (output);
            Compositor.Painted += (painted, part) => {
                if (painted == output)
                    display.Changed (part);
            };
            display.Paint = canvas => Compositor.Paint (output, canvas, cursor: true);
            display.Sent += () => Compositor.FrameSent (output);
            // The time, then how it is known: in step with the screen, and by the hardware's own clock.
            display.Shown += (seconds, microseconds, sequence) => Compositor.FrameShown (output, seconds, microseconds * 1000, sequence,
                WpPresentationFeedbackKind.Vsync | WpPresentationFeedbackKind.HwClock | WpPresentationFeedbackKind.HwCompletion);
        }

        // Gives another display a screen of its own, so many from the left.
        private void Join (DrmDisplay display, int? at)
        {
            // Without the card's help its picture is fetched from the card and copied.
            if (_composer is not null && !display.TryUse (_composer))
                Console.Error.WriteLine ($"The GPU cannot draw for {display.Name}.");
            if (_ramps is not null)
                display.SetGamma (Fitted (_ramps, display.GammaSize));
            Connect (display, Compositor.AddOutput (display.Name, Logical (display, display.Width), Logical (display, display.Height), ScaleOf (display), display.Refresh,
                new SKSizeI (display.Width, display.Height), at));
            // A monitor may drop off and come back for having been switched off.
            if (Compositor.IsBlanked)
                display.Power (false);
        }

        // Its screen takes the size of its mode.
        private void Resize (DrmDisplay display)
        {
            var output = _outputs[display];
            output.Describe (display.Name, display.Refresh);
            Compositor.Resize (output, Logical (display, display.Width), Logical (display, display.Height), new SKSizeI (display.Width, display.Height));
        }

        // Brings the displays in line with the monitors there now are. With none, one display waits for its own to
        // come back, or for another.
        private void Look (List<DrmDisplay.Monitor> monitors, string? mode)
        {
            // First, as those that come may need their controllers.
            var gone = _displays.Where (d => monitors.All (m => m.Connector != d.Connector)).ToList ();
            foreach (var display in gone)
                display.Unplug ();
            foreach (var display in _displays)
                if (monitors.FindIndex (m => m.Connector == display.Connector) is >= 0 and var i) {
                    display.Take (monitors[i]);
                    Resize (display);
                }

            for (var i = 0; i < monitors.Count; i++) {
                if (_displays.Any (d => d.Connector == monitors[i].Connector) || Drive (monitors[i]) is not { } display)
                    continue;

                if (Chosen (mode, display) is { } chosen)
                    display.Use (chosen);
                // After those that come before it.
                var at = _displays.Count (d => monitors.FindIndex (m => m.Connector == d.Connector) is >= 0 and var other && other < i);
                Join (display, at);
                _displays.Insert (at, display);
            }

            foreach (var display in gone) {
                if (_displays.Count == 1)
                    break;

                _displays.Remove (display);
                _outputs.Remove (display, out var output);
                Compositor.RemoveOutput (output!);
                display.ReleaseScreen ();
                display.Dispose ();
            }
        }

        // Puts the screens in the order chosen, and those it does not name after them as they are.
        private void Arrange (string? order)
        {
            var arranged = InOrder (_displays, d => d.Name, order);
            if (arranged.SequenceEqual (_displays))
                return;

            _displays.Clear ();
            _displays.AddRange (arranged);
            Compositor.Reorder (_displays.Select (d => _outputs[d]).ToList ());
        }

        internal static List<T> InOrder<T> (IEnumerable<T> screens, Func<T, string> name, string? order)
        {
            var named = order?.Split (' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
            return screens.OrderBy (s => Array.IndexOf (named, name (s)) is >= 0 and var at ? at : named.Length).ToList ();
        }

        // Colours are bent alike on every monitor, by ramps for the main one.
        public int GammaSize => Main.GammaSize;

        public bool SetGamma (ReadOnlySpan<ushort> ramps)
        {
            _ramps = ramps.ToArray ();
            foreach (var display in _displays.Skip (1))
                display.SetGamma (Fitted (_ramps, display.GammaSize));
            return Main.SetGamma (ramps);
        }

        public void ResetGamma ()
        {
            _ramps = null;
            foreach (var display in _displays)
                display.ResetGamma ();
        }

        /// <summary>The same three ramps with another number of steps.</summary>
        internal static ushort[] Fitted (ushort[] ramps, int size)
        {
            var steps = ramps.Length / 3;
            if (size == steps || size < 2)
                return ramps;

            var fitted = new ushort[size * 3];
            for (var i = 0; i < fitted.Length; i++)
                fitted[i] = ramps[i / size * steps + (int) Math.Round (i % size * (steps - 1.0) / (size - 1))];
            return fitted;
        }

        public IReadOnlyList<MonitorState> Monitors => _displays.Select (d => new MonitorState (d.Name, d.Modes, d.Mode)).ToArray ();

        public bool Use (string monitor, DisplayMode mode) => _use?.Invoke (monitor, mode) == true;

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

        public string Description => string.Join (" and ", _displays.Select (d => $"{d.Name} at {d.Width}x{d.Height}"));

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
            // The GPU draws through the card: it lets go of the monitors, then goes, then the card is closed.
            foreach (var display in _displays)
                display.ReleaseScreen ();
            Compositor?.Dispose ();
            foreach (var display in _displays)
                display.Dispose ();
            _card.Dispose ();
            _session.Dispose ();
        }

        // Owned by the server, which removes it when it goes.
        private void Watch (int descriptor, Action ready)
            => Compositor.Server.WatchDescriptor (descriptor, WaylandDescriptorEvents.Readable, _ => ready ());
    }
}
