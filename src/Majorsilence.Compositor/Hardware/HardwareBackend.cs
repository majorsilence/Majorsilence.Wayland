using Majorsilence.Wayland.Server;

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

        public HardwareBackend (ISession session, int scale, bool useGpu = true)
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
                Compositor = new Compositor (_display.Width / scale, _display.Height / scale, scale, gpu, composes);
                Console.WriteLine (composes ? "Drawing on the GPU" : "Drawing in memory");
                _display.Picture = () => Compositor.Picture;
                _display.Paint = canvas => Compositor.Paint (canvas, cursor: true);
                Compositor.Output.Describe (_display.Name, _display.Refresh);
                var seat = Compositor.Seat;
                seat.DrawsPointer = true;
                var keyboard = new Keyboard (seat, DefaultKeymap.Load ());
                _owned.Add (keyboard);
                // Not while locked: leaving could hand the console it was started from to whoever is there.
                keyboard.QuitRequested += () => {
                    if (!Compositor.IsLocked)
                        QuitRequested?.Invoke ();
                };
                var input = new InputDevices (session, seat, keyboard, Compositor.Output.Width, Compositor.Output.Height);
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
                    Compositor.Resize (_display.Width / scale, _display.Height / scale);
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

                Compositor.Presented += _display.Show;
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
