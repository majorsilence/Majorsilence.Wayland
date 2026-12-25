using SkiaSharp;

namespace Majorsilence.Compositor.Hardware
{
    /// <summary>
    /// One connected monitor at its preferred mode, showing a picture through a pair of buffers that are
    /// flipped between frames.
    /// </summary>
    internal sealed unsafe class DrmDisplay : IDisposable
    {
        private readonly ISession _session;
        private readonly int _card;
        private readonly uint _connector;
        private readonly uint _crtc;
        private Drm.Mode _mode;
        // What the monitor showed before, to be put back.
        private Drm.Crtc _previous;
        private readonly Buffer[] _buffers = new Buffer[2];
        private int _front;
        private bool _flipping;
        private bool _suspended;
        private SKBitmap? _waiting;

        private DrmDisplay (ISession session, int card, uint connector, uint crtc, Drm.Mode mode, string name)
        {
            _session = session;
            _card = card;
            _connector = connector;
            _crtc = crtc;
            _mode = mode;
            Name = name;
        }

        public int Width => _mode.Width;

        public int Height => _mode.Height;

        public int Refresh => (int) _mode.Refresh;

        /// <summary>The connector, such as <c>eDP-1</c>.</summary>
        public string Name { get; }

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

                if (Find (session, card) is { } display) {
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
            if (_flipping || _suspended) {
                _waiting = picture;
                return;
            }

            var back = _buffers[1 - _front];
            Copy (picture, back);
            var flip = new Drm.Flip { CrtcId = _crtc, FramebufferId = back.Framebuffer, Flags = Drm.PageFlipEvent };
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
            if (!SetMode (_buffers[_front].Framebuffer))
                Console.Error.WriteLine (Native.Error ($"Restoring the mode of {Name}").Message);
            Show (picture);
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
                var connector = _connector;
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

            var previous = new Drm.Crtc { Id = _crtc };
            if (Native.TryControl (_card, Drm.GetCrtc, &previous))
                _previous = previous;

            if (!SetMode (_buffers[0].Framebuffer))
                throw Native.Error ($"Setting the mode of {Name} (is another compositor running?)");
        }

        private bool SetMode (uint framebuffer)
        {
            var connector = _connector;
            var crtc = new Drm.Crtc {
                Id = _crtc,
                FramebufferId = framebuffer,
                Connectors = (ulong) &connector,
                ConnectorCount = 1,
                ModeValid = 1,
                Mode = _mode
            };
            return Native.TryControl (_card, Drm.SetCrtc, &crtc);
        }

        private static DrmDisplay? Find (ISession session, int card)
        {
            var resources = new Drm.CardResources ();
            if (!Native.TryControl (card, Drm.GetResources, &resources))
                return null;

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
                    return null;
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
                if (FindCrtc (card, connector.EncoderId, encoders, crtcs) is { } crtc)
                    return new DrmDisplay (session, card, id, crtc, mode, ConnectorName (connector.Type, connector.TypeId));
            }

            return null;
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
            var dumb = new Drm.DumbBuffer { Width = _mode.Width, Height = _mode.Height, BitsPerPixel = 32 };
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

        private struct Buffer
        {
            public uint Handle, Framebuffer;
            public int Pitch;
            public nuint Size;
            public nint Pixels;
        }
    }
}
