using Majorsilence.Shell;
using SkiaSharp;

namespace Majorsilence.Compositor.Hardware
{
    /// <summary>
    /// One monitor at its preferred mode, flipping between buffers from frame to frame: ones the GPU draws on,
    /// or, without a GPU, a pair in memory that the picture is copied into. Which monitor, of those connected
    /// to the card, changes as they come and go.
    /// </summary>
    internal sealed unsafe class DrmDisplay : IGamma, IScreenModes, IDisposable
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
        // Switched off to save power.
        private bool _off;
        // There is something newer to show than what was last sent.
        private bool _waiting;
        private EglGpu? _gpu;
        private EglGpu.Screen? _screen;
        private readonly Dictionary<nint, uint> _framebuffers = new ();
        // The GPU buffer on the monitor, and the one on its way there.
        private nint _shown, _sent;

        private DrmDisplay (ISession session, int card, string cardPath, Monitor monitor)
        {
            CardPath = cardPath;
            _session = session;
            _card = card;
            _monitor = monitor;
        }

        public int Width => _monitor.Mode.Width;

        public int Height => _monitor.Mode.Height;

        public int Refresh => (int) _monitor.Mode.Refresh;

        public DisplayMode Mode => Describe (_monitor.Mode);

        public IReadOnlyList<DisplayMode> Modes => _monitor.Modes.Select (Describe).Distinct ()
            .OrderByDescending (m => m.Width).ThenByDescending (m => m.Height).ThenByDescending (m => m.Refresh).ToArray ();

        private static DisplayMode Describe (Drm.Mode mode) => new (mode.Width, mode.Height, (int) mode.Refresh);

        /// <summary>
        /// Drives the monitor another way from the next <see cref="Apply"/>, which wants a picture of the new size
        /// to be there. False if it has no such mode.
        /// </summary>
        public bool Use (DisplayMode wanted)
        {
            if (_disconnected)
                return false;
            if (wanted == Mode)
                return true;

            var found = _monitor.Modes.Where (m => Describe (m) == wanted).Take (1).ToArray ();
            if (found.Length == 0)
                return false;

            var resized = found[0].Width != Width || found[0].Height != Height;
            _monitor = _monitor with { Mode = found[0] };
            (_flipping, _waiting) = (false, false);
            if (resized)
                Reallocate ();
            return true;
        }

        /// <summary>True while there is no monitor to show anything on.</summary>
        public bool Disconnected => _disconnected;

        /// <summary>The connector, such as <c>eDP-1</c>.</summary>
        public string Name => _monitor.Name;

        /// <summary>Readable when <see cref="Dispatch"/> has something to do.</summary>
        public int Descriptor => _card;

        /// <summary>The card's device node, such as <c>/dev/dri/card0</c>.</summary>
        public string CardPath { get; }

        /// <summary>The picture to show, when it is drawn in memory.</summary>
        public Func<SKBitmap>? Picture { get; set; }

        /// <summary>A frame has been sent to the monitor.</summary>
        public event Action? Sent;

        /// <summary>The last frame sent is on the monitor: when (seconds and microseconds), and which it was.</summary>
        public event Action<uint, uint, uint>? Shown;

        /// <summary>Draws the next frame, when the GPU does.</summary>
        public Action<SKCanvas>? Paint { get; set; }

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
                    var display = new DrmDisplay (session, card, path, monitor);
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
        /// Has the GPU draw what the monitor shows from now on. False if its buffers cannot be shown, leaving
        /// things as they were.
        /// </summary>
        public bool TryUse (EglGpu gpu)
        {
            if (gpu.CreateScreen (Width, Height) is not { } screen)
                return false;

            (_gpu, _screen) = (gpu, screen);
            // Black until there is something to show: the proof that such a buffer can be put on the monitor.
            if (Draw (canvas => canvas.Clear (SKColors.Black)) is { } frame) {
                if (SetMode (frame.Framebuffer)) {
                    _shown = frame.Buffer;
                    return true;
                }
            }

            ReleaseScreen ();
            SetMode (_buffers[_front].Framebuffer);
            return false;
        }

        /// <summary>
        /// Puts the newest picture on the monitor. While the last one is still on its way, this waits and then
        /// shows whatever is newest by then.
        /// </summary>
        public void Show ()
        {
            if (_flipping || _suspended || _disconnected || _off) {
                _waiting = true;
                return;
            }

            if (_screen is not null) {
                if (Draw (Paint!) is not { } frame)
                    return;

                if (Flip (frame.Framebuffer)) {
                    _sent = frame.Buffer;
                    Sent?.Invoke ();
                } else
                    _screen.Release (frame.Buffer);
                return;
            }

            var back = _buffers[1 - _front];
            Copy (Picture!(), back);
            if (Flip (back.Framebuffer))
                Sent?.Invoke ();
        }

        // Refused while the console is elsewhere; the next frame tries again.
        private bool Flip (uint framebuffer)
        {
            var flip = new Drm.Flip { CrtcId = _monitor.Crtc, FramebufferId = framebuffer, Flags = Drm.PageFlipEvent };
            return _flipping = Native.TryControl (_card, Drm.PageFlip, &flip);
        }

        // A frame drawn by the GPU, with the framebuffer that shows it.
        private (nint Buffer, uint Framebuffer)? Draw (Action<SKCanvas> paint)
        {
            if (_screen!.Begin () is not { } canvas)
                return null;

            paint (canvas);
            if (_screen.End () is not { } frame)
                return null;

            // The buffers come round again, and each needs only one.
            if (!_framebuffers.TryGetValue (frame.Buffer, out var framebuffer)) {
                if (Register (frame) is not { } added) {
                    _screen.Release (frame.Buffer);
                    return null;
                }

                _framebuffers[frame.Buffer] = framebuffer = added;
            }

            return (frame.Buffer, framebuffer);
        }

        private uint? Register (EglGpu.Frame frame)
        {
            var framebuffer = new Drm.Framebuffer2 { Width = frame.Width, Height = frame.Height, Format = frame.Format };
            for (var i = 0; i < 4; i++) {
                framebuffer.Handles[i] = frame.Handles[i];
                framebuffer.Pitches[i] = frame.Pitches[i];
                framebuffer.Offsets[i] = frame.Offsets[i];
            }

            // How it is tiled is said outright when the driver can take that, and otherwise left to it.
            if (frame.Modifier != DrmFormat.ImplicitModifier) {
                var explicitly = framebuffer;
                explicitly.Flags = Drm.WithModifiers;
                for (var i = 0; i < 4; i++)
                    explicitly.Modifiers[i] = frame.Handles[i] != 0 ? frame.Modifier : 0;
                if (Native.TryControl (_card, Drm.AddFramebuffer2, &explicitly))
                    return explicitly.Id;
            }

            return Native.TryControl (_card, Drm.AddFramebuffer2, &framebuffer) ? framebuffer.Id : null;
        }

        // Forgets the GPU's buffers. Whatever of theirs is on the monitor goes dark.
        private void ForgetFrames (EglGpu.Screen screen)
        {
            foreach (var id in _framebuffers.Values) {
                var framebuffer = id;
                Native.TryControl (_card, Drm.RemoveFramebuffer, &framebuffer);
            }

            _framebuffers.Clear ();
            (_shown, _sent) = (0, 0);
            screen.Dispose ();
        }

        /// <summary>
        /// Puts back what was on the monitor and lets go of the GPU, which must be done before the GPU is.
        /// </summary>
        public void ReleaseScreen ()
        {
            if (_screen is not { } screen)
                return;

            Restore ();
            _screen = null;
            _gpu = null;
            _flipping = false;
            ForgetFrames (screen);
        }

        private void Restore ()
        {
            if (_previous.ModeValid == 0)
                return;

            var connector = _previousConnector;
            var previous = _previous;
            previous.Connectors = (ulong) &connector;
            previous.ConnectorCount = 1;
            Native.TryControl (_card, Drm.SetCrtc, &previous);
        }

        // What a night light asked for, to be put back after whatever else has had the monitor.
        private ushort[]? _gamma;

        public int GammaSize {
            get {
                var crtc = new Drm.Crtc { Id = _monitor.Crtc };
                return !_disconnected && Native.TryControl (_card, Drm.GetCrtc, &crtc) ? (int) crtc.GammaSize : 0;
            }
        }

        public bool SetGamma (ReadOnlySpan<ushort> ramps)
        {
            _gamma = ramps.ToArray ();
            // Kept for later while another console is in front.
            return _suspended || _disconnected || SendGamma (_gamma);
        }

        public void ResetGamma ()
        {
            var size = GammaSize;
            _gamma = null;
            if (size < 2 || _suspended)
                return;

            var straight = new ushort[size * 3];
            for (var i = 0; i < size; i++)
                straight[i] = straight[size + i] = straight[2 * size + i] = (ushort) (i * ushort.MaxValue / (size - 1));
            SendGamma (straight);
        }

        private bool SendGamma (ushort[] ramps)
        {
            var size = ramps.Length / 3;
            if (size != GammaSize)
                return false;

            fixed (ushort* first = ramps) {
                var lut = new Drm.Lut {
                    CrtcId = _monitor.Crtc, Size = (uint) size,
                    Red = (ulong) first, Green = (ulong) (first + size), Blue = (ulong) (first + 2 * size)
                };
                return Native.TryControl (_card, Drm.SetGamma, &lut);
            }
        }

        /// <summary>Switches the monitor off, backlight and all, or on again.</summary>
        public void Power (bool on)
        {
            if (on != _off)
                return;

            _off = !on;
            if (on)
                Apply ();
            else if (!_suspended && !_disconnected)
                Disable ();
        }

        /// <summary>Another console has the monitor: nothing is sent to it until <see cref="Resume"/>.</summary>
        public void Suspend () => _suspended = true;

        /// <summary>The monitor is ours again, in whatever mode it was left.</summary>
        public void Resume ()
        {
            _suspended = false;
            // A flip that was under way when it went may never be reported.
            _flipping = false;
            _waiting = false;
            Apply ();
        }

        /// <summary>
        /// Looks again at what is connected, after a change. An external monitor is preferred to a built-in one,
        /// and otherwise the one in use is kept. With none connected, nothing is shown until one is.
        /// <see cref="Apply"/> then shows the picture, once there is one of the monitor's size.
        /// </summary>
        public void Rescan ()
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
            _waiting = false;
            if (resized)
                Reallocate ();
        }

        // Buffers of the mode's size.
        private void Reallocate ()
        {
            for (var i = 0; i < _buffers.Length; i++) {
                Release (_buffers[i]);
                _buffers[i] = Create ();
            }

            _front = 0;
            if (_screen is { } old) {
                var gpu = _gpu!;
                ForgetFrames (old);
                _screen = gpu.CreateScreen (Width, Height);
                if (_screen is null)
                    Console.Error.WriteLine ($"The GPU cannot draw at {Width}x{Height}.");
            }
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

        /// <summary>Sets the mode afresh and shows the picture: the monitor may have been anyone's in the meantime.</summary>
        public void Apply ()
        {
            if (_disconnected || _suspended || _off)
                return;

            if (_gamma is not null)
                SendGamma (_gamma);

            // Setting the mode overtakes any flip still on its way, whose report is then not wanted.
            (_flipping, _waiting) = (false, false);
            if (_screen is not null) {
                var (shown, sent) = (_shown, _sent);
                if (Draw (Paint!) is not { } frame)
                    return;

                if (!SetMode (frame.Framebuffer))
                    Console.Error.WriteLine (Native.Error ($"Setting the mode of {Name}").Message);
                (_shown, _sent) = (frame.Buffer, 0);
                if (shown != 0)
                    _screen.Release (shown);
                if (sent != 0)
                    _screen.Release (sent);
                return;
            }

            // Also what is left if the GPU could not follow to a new size.
            Copy (Picture!(), _buffers[_front]);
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
                    // struct drm_event_vblank: after the header, user_data, then when and which.
                    if (size >= 28)
                        Shown?.Invoke (*(uint*) (events + offset + 16), *(uint*) (events + offset + 20), *(uint*) (events + offset + 24));
                    if (_screen is null) {
                        _front = 1 - _front;
                    } else {
                        // The one it replaced can be drawn on again.
                        if (_shown != 0)
                            _screen.Release (_shown);
                        (_shown, _sent) = (_sent, 0);
                    }

                    if (_waiting) {
                        _waiting = false;
                        Show ();
                    }
                }

                offset += size;
            }
        }

        public void Dispose ()
        {
            if (_gamma is not null)
                ResetGamma ();
            Restore ();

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
            var set = Native.TryControl (_card, Drm.SetCrtc, &crtc);
            HideCursor ();
            return set;
        }

        // The card can lay a pointer over the picture, and one left there by the login screen or another console
        // stays through a change of mode. Ours is drawn into the picture, so there is to be none.
        private void HideCursor ()
        {
            // No buffer to show. A card without such a layer refuses, which is as good.
            var cursor = new Drm.Cursor { Flags = Drm.CursorBuffer, CrtcId = _monitor.Crtc };
            Native.TryControl (_card, Drm.SetCursor, &cursor);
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
                    monitors.Add (new Monitor (id, crtc, mode, ConnectorName (connector.Type, connector.TypeId), built_in) { Modes = modes });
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
        internal readonly record struct Monitor (uint Connector, uint Crtc, Drm.Mode Mode, string Name, bool BuiltIn)
        {
            /// <summary>All it says it can be driven at.</summary>
            public Drm.Mode[] Modes { get; init; } = [];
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
