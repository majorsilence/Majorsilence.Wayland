using SkiaSharp;

namespace Majorsilence.Compositor.Hardware
{
    /// <summary>
    /// One monitor at its preferred mode, showing a picture through a pair of buffers that are flipped between
    /// frames. Which monitor, of those connected to the card, changes as they come and go.
    /// </summary>
    internal sealed unsafe class DrmDisplay : IDisposable
    {
        private readonly ISession _session;
        private readonly int _card;
        private Monitor _monitor;
        // What the first monitor showed before, to be put back.
        private Drm.Crtc _previous;
        private uint _previousConnector;
        // True while there is no monitor to show anything on.
        private bool _disconnected;
        private readonly Buffer[] _buffers = new Buffer[2];
        private int _front;
        private bool _flipping;
        private bool _suspended;
        private SKBitmap? _waiting;

        private DrmDisplay (ISession session, int card, Monitor monitor)
        {
            _session = session;
            _card = card;
            _monitor = monitor;
        }

        public int Width => _monitor.Mode.Width;

        public int Height => _monitor.Mode.Height;

        public int Refresh => (int) _monitor.Mode.Refresh;

        /// <summary>True while there is no monitor to show anything on.</summary>
        public bool Disconnected => _disconnected;

        /// <summary>The connector, such as <c>eDP-1</c>.</summary>
        public string Name => _monitor.Name;

        /// <summary>Readable when <see cref="Dispatch"/> has something to do.</summary>
        public int Descriptor => _card;

        /// <summary>The first connected monitor on any graphics card.</summary>
        public static DrmDisplay Open (ISession session)
        {
            var cards = Directory.Exists ("/dev/dri") ? Directory.GetFiles ("/dev/dri", "card*") : [];
            Array.Sort (cards, StringComparer.Ordinal);
            foreach (var path in cards) {
                var card = session.Open (path);
                if (card < 0)
                    continue;

                if (Choose (Monitors (card), current: 0) is { } monitor) {
                    var display = new DrmDisplay (session, card, monitor);
                    try {
                        display.Start ();
                        return display;
                    } catch {
                        display.Dispose ();
                        throw;
                    }
                }

                session.Close (card);
            }

            throw new IOException (cards.Length == 0 ? "There is no graphics card in /dev/dri." : "No graphics card with a connected monitor could be opened.");
        }

        /// <summary>
        /// Puts a picture on the monitor. While the last one is still on its way, only the newest is kept, and
        /// read when its turn comes.
        /// </summary>
        public void Show (SKBitmap picture)
        {
            if (_flipping || _suspended || _disconnected) {
                _waiting = picture;
                return;
            }

            var back = _buffers[1 - _front];
            Copy (picture, back);
            var flip = new Drm.Flip { CrtcId = _monitor.Crtc, FramebufferId = back.Framebuffer, Flags = Drm.PageFlipEvent };
            // Refused while the console is elsewhere; the next frame tries again.
            _flipping = Native.TryControl (_card, Drm.PageFlip, &flip);
        }

        /// <summary>Another console has the monitor: nothing is sent to it until <see cref="Resume"/>.</summary>
        public void Suspend () => _suspended = true;

        /// <summary>The monitor is ours again, in whatever mode it was left.</summary>
        public void Resume (SKBitmap picture)
        {
            _suspended = false;
            // A flip that was under way when it went may never be reported.
            _flipping = false;
            _waiting = null;
            Apply (picture);
        }

        /// <summary>
        /// Looks again at what is connected, after a change. An external monitor is preferred to a built-in one,
        /// and otherwise the one in use is kept. With none connected, nothing is shown until one is.
        /// </summary>
        public void Rescan (SKBitmap picture)
        {
            if (Choose (Monitors (_card), _monitor.Connector) is not { } monitor) {
                _disconnected = true;
                return;
            }

            // The one left behind is switched off.
            if (monitor.Connector != _monitor.Connector)
                Disable ();

            var resized = monitor.Mode.Width != _monitor.Mode.Width || monitor.Mode.Height != _monitor.Mode.Height;
            _monitor = monitor;
            _disconnected = false;
            _flipping = false;
            _waiting = null;
            if (resized) {
                for (var i = 0; i < _buffers.Length; i++) {
                    Release (_buffers[i]);
                    _buffers[i] = Create ();
                }

                _front = 0;
            }

            if (!_suspended)
                Apply (picture);
        }

        /// <summary>Of the monitors there are, the one to use.</summary>
        internal static Monitor? Choose (IReadOnlyList<Monitor> monitors, uint current)
        {
            Monitor? Find (Func<Monitor, bool> wanted)
            {
                foreach (var monitor in monitors)
                    if (wanted (monitor))
                        return monitor;
                return null;
            }

            return Find (m => m.Connector == current && !m.BuiltIn) ?? Find (m => !m.BuiltIn)
                ?? Find (m => m.Connector == current) ?? Find (_ => true);
        }

        // Sets the mode afresh and shows the picture: the monitor may have been anyone's in the meantime.
        private void Apply (SKBitmap picture)
        {
            if (_disconnected)
                return;

            Copy (picture, _buffers[_front]);
            if (!SetMode (_buffers[_front].Framebuffer))
                Console.Error.WriteLine (Native.Error ($"Setting the mode of {Name}").Message);
        }

        private void Disable ()
        {
            var crtc = new Drm.Crtc { Id = _monitor.Crtc };
            Native.TryControl (_card, Drm.SetCrtc, &crtc);
        }

        /// <summary>Reads what the card has to say.</summary>
        public void Dispatch ()
        {
            var events = stackalloc byte[256];
            var length = (int) Native.Read (_card, events, 256);
            for (var offset = 0; offset + 8 <= length;) {
                var type = *(uint*) (events + offset);
                var size = (int) *(uint*) (events + offset + 4);
                if (size < 8)
                    break;

                if (type == Drm.FlipComplete && _flipping) {
                    _flipping = false;
                    _front = 1 - _front;
                    if (_waiting is { } next) {
                        _waiting = null;
                        Show (next);
                    }
                }

                offset += size;
            }
        }

        public void Dispose ()
        {
            if (_previous.ModeValid != 0) {
                var connector = _previousConnector;
                var previous = _previous;
                previous.Connectors = (ulong) &connector;
                previous.ConnectorCount = 1;
                Native.TryControl (_card, Drm.SetCrtc, &previous);
            }

            foreach (var buffer in _buffers)
                Release (buffer);
            _session.Close (_card);
        }

        private void Start ()
        {
            for (var i = 0; i < _buffers.Length; i++)
                _buffers[i] = Create ();

            var previous = new Drm.Crtc { Id = _monitor.Crtc };
            if (Native.TryControl (_card, Drm.GetCrtc, &previous))
                (_previous, _previousConnector) = (previous, _monitor.Connector);

            if (!SetMode (_buffers[0].Framebuffer))
                throw Native.Error ($"Setting the mode of {Name} (is another compositor running?)");
        }

        private bool SetMode (uint framebuffer)
        {
            var connector = _monitor.Connector;
            var crtc = new Drm.Crtc {
                Id = _monitor.Crtc,
                FramebufferId = framebuffer,
                Connectors = (ulong) &connector,
                ConnectorCount = 1,
                ModeValid = 1,
                Mode = _monitor.Mode
            };
            return Native.TryControl (_card, Drm.SetCrtc, &crtc);
        }

        // Every connected monitor of a card, each with a controller that can drive it.
        private static List<Monitor> Monitors (int card)
        {
            var monitors = new List<Monitor> ();
            var resources = new Drm.CardResources ();
            if (!Native.TryControl (card, Drm.GetResources, &resources))
                return monitors;

            var crtcs = new uint[resources.CrtcCount];
            var connectors = new uint[resources.ConnectorCount];
            fixed (uint* crtcList = crtcs, connectorList = connectors) {
                resources = new Drm.CardResources {
                    Crtcs = (ulong) crtcList,
                    CrtcCount = (uint) crtcs.Length,
                    Connectors = (ulong) connectorList,
                    ConnectorCount = (uint) connectors.Length
                };
                if (!Native.TryControl (card, Drm.GetResources, &resources))
                    return monitors;
            }

            foreach (var id in connectors) {
                // With no room for modes, the kernel looks at the monitor afresh and says how many there are.
                var connector = new Drm.Connector { Id = id };
                if (!Native.TryControl (card, Drm.GetConnector, &connector) || connector.Connection != Drm.Connected || connector.ModeCount == 0)
                    continue;

                var modes = new Drm.Mode[connector.ModeCount];
                var encoders = new uint[connector.EncoderCount];
                fixed (Drm.Mode* modeList = modes)
                fixed (uint* encoderList = encoders) {
                    connector = new Drm.Connector {
                        Id = id,
                        Modes = (ulong) modeList,
                        ModeCount = (uint) modes.Length,
                        Encoders = (ulong) encoderList,
                        EncoderCount = (uint) encoders.Length
                    };
                    if (!Native.TryControl (card, Drm.GetConnector, &connector))
                        continue;
                }

                var mode = modes.FirstOrDefault (m => (m.Type & Drm.PreferredMode) != 0, modes[0]);
                // LVDS, eDP and DSI are how a laptop's or tablet's own screen is wired.
                var built_in = connector.Type is 7 or 14 or 16;
                if (FindCrtc (card, connector.EncoderId, encoders, crtcs) is { } crtc)
                    monitors.Add (new Monitor (id, crtc, mode, ConnectorName (connector.Type, connector.TypeId), built_in));
            }

            return monitors;
        }

        // The one already driving the connector, or else one that can.
        private static uint? FindCrtc (int card, uint current, uint[] encoders, uint[] crtcs)
        {
            var encoder = new Drm.Encoder { Id = current };
            if (current != 0 && Native.TryControl (card, Drm.GetEncoder, &encoder) && encoder.CrtcId != 0)
                return encoder.CrtcId;

            foreach (var id in encoders) {
                encoder = new Drm.Encoder { Id = id };
                if (!Native.TryControl (card, Drm.GetEncoder, &encoder))
                    continue;

                for (var i = 0; i < crtcs.Length; i++)
                    if ((encoder.PossibleCrtcs & (1u << i)) != 0)
                        return crtcs[i];
            }

            return null;
        }

        private static string ConnectorName (uint type, uint number)
        {
            string[] names = [
                "Unknown", "VGA", "DVI-I", "DVI-D", "DVI-A", "Composite", "SVIDEO", "LVDS", "Component", "DIN", "DP",
                "HDMI-A", "HDMI-B", "TV", "eDP", "Virtual", "DSI", "DPI", "Writeback", "SPI", "USB"
            ];
            return $"{names[type < names.Length ? type : 0]}-{number}";
        }

        private Buffer Create ()
        {
            var dumb = new Drm.DumbBuffer { Width = (uint) Width, Height = (uint) Height, BitsPerPixel = 32 };
            Native.Control (_card, Drm.CreateDumb, &dumb, "Creating a buffer");
            var buffer = new Buffer { Handle = dumb.Handle, Pitch = (int) dumb.Pitch, Size = (nuint) dumb.Size };

            var framebuffer = new Drm.Framebuffer {
                Width = dumb.Width, Height = dumb.Height, Pitch = dumb.Pitch, BitsPerPixel = 32, Depth = 24, Handle = dumb.Handle
            };
            Native.Control (_card, Drm.AddFramebuffer, &framebuffer, "Adding a framebuffer");
            buffer.Framebuffer = framebuffer.Id;

            var map = new Drm.DumbMap { Handle = dumb.Handle };
            Native.Control (_card, Drm.MapDumb, &map, "Mapping a buffer");
            const int read_write = 1 | 2, shared = 1;
            buffer.Pixels = Native.Map (0, buffer.Size, read_write, shared, _card, (long) map.Offset);
            if (buffer.Pixels == -1)
                throw Native.Error ("mmap");

            new Span<byte> ((void*) buffer.Pixels, checked ((int) buffer.Size)).Clear ();
            return buffer;
        }

        private void Release (Buffer buffer)
        {
            if (buffer.Pixels is not 0 and not -1)
                _ = Native.Unmap (buffer.Pixels, buffer.Size);
            var framebuffer = buffer.Framebuffer;
            if (framebuffer != 0)
                Native.TryControl (_card, Drm.RemoveFramebuffer, &framebuffer);
            var handle = buffer.Handle;
            if (handle != 0)
                Native.TryControl (_card, Drm.DestroyDumb, &handle);
        }

        private void Copy (SKBitmap picture, Buffer target)
        {
            var width = Math.Min (picture.Width, Width) * 4;
            var height = Math.Min (picture.Height, Height);
            var source = (byte*) picture.GetPixels ();
            for (var y = 0; y < height; y++)
                System.Buffer.MemoryCopy (source + y * picture.RowBytes, (byte*) target.Pixels + y * target.Pitch, width, width);
        }

        /// <summary>A connected monitor and how it would be driven.</summary>
        internal readonly record struct Monitor (uint Connector, uint Crtc, Drm.Mode Mode, string Name, bool BuiltIn);

        private struct Buffer
        {
            public uint Handle, Framebuffer;
            public int Pitch;
            public nuint Size;
            public nint Pixels;
        }
    }
}
