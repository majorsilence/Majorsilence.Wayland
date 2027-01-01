using Majorsilence.Shell;
using SkiaSharp;

namespace Majorsilence.Compositor.Hardware
{
    /// <summary>
    /// One monitor of a <see cref="DrmCard"/>, flipping between buffers from frame to frame: ones the GPU draws on,
    /// or, without a GPU, a pair in memory that the picture is copied into.
    /// </summary>
    internal sealed unsafe class DrmDisplay : IGamma, IDisposable
    {
        private readonly int _card;
        private Monitor _monitor;
        // What the monitor showed before, to be put back.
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

        /// <summary>Takes the monitor, black until there is a picture.</summary>
        public DrmDisplay (int card, Monitor monitor)
        {
            _card = card;
            _monitor = monitor;
            try {
                Start ();
            } catch {
                Dispose ();
                throw;
            }
        }

        /// <summary>Which connector it is on, as the kernel numbers them.</summary>
        public uint Connector => _monitor.Connector;

        /// <summary>The controller that drives it.</summary>
        public uint Crtc => _monitor.Crtc;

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

        /// <summary>The picture to show, when it is drawn in memory.</summary>
        public Func<SKBitmap>? Picture { get; set; }

        /// <summary>Part of the picture drawn in memory has changed, and has to be copied to both buffers.</summary>
        public void Changed (Damage part)
        {
            foreach (var buffer in _buffers)
                buffer.Behind?.Add (part);
        }

        /// <summary>A frame has been sent to the monitor.</summary>
        public event Action? Sent;

        /// <summary>The last frame sent is on the monitor: when (seconds and microseconds), and which it was.</summary>
        public event Action<uint, uint, uint>? Shown;

        /// <summary>Draws the next frame, when the GPU does.</summary>
        public Action<SKCanvas>? Paint { get; set; }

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
            var flip = new Drm.Flip { CrtcId = _monitor.Crtc, FramebufferId = framebuffer, Flags = Drm.PageFlipEvent, UserData = _monitor.Crtc };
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
            if (_previous.ModeValid == 0 || _disconnected)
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
        /// The monitor as it was found on looking again. It keeps the mode it was in, if it still has that.
        /// <see cref="Apply"/> then shows the picture, once there is one of the monitor's size.
        /// </summary>
        public void Take (Monitor monitor)
        {
            var mode = Mode;
            if (monitor.Crtc != _monitor.Crtc)
                Disable ();
            var kept = monitor.Modes.Where (m => Describe (m) == mode).Take (1).ToArray ();
            if (kept.Length > 0)
                monitor = monitor with { Mode = kept[0] };
            var resized = monitor.Mode.Width != Width || monitor.Mode.Height != Height;
            _monitor = monitor;
            (_disconnected, _flipping, _waiting) = (false, false, false);
            if (resized)
                Reallocate ();
        }

        /// <summary>The monitor has gone. Nothing is shown until <see cref="Take"/> says it is back.</summary>
        public void Unplug ()
        {
            if (_disconnected)
                return;

            _disconnected = true;
            if (!_suspended)
                Disable ();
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

        /// <summary>The last frame sent is on the monitor: when, and which it was.</summary>
        public void Flipped (uint seconds, uint microseconds, uint sequence)
        {
            if (!_flipping)
                return;

            _flipping = false;
            Shown?.Invoke (seconds, microseconds, sequence);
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

        public void Dispose ()
        {
            // One that was unplugged has nothing to be put back, and its controller may be another's by now.
            if (!_disconnected) {
                if (_gamma is not null)
                    ResetGamma ();
                Restore ();
            }

            foreach (var buffer in _buffers)
                Release (buffer);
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

        private Buffer Create ()
        {
            var dumb = new Drm.DumbBuffer { Width = (uint) Width, Height = (uint) Height, BitsPerPixel = 32 };
            Native.Control (_card, Drm.CreateDumb, &dumb, "Creating a buffer");
            var buffer = new Buffer { Behind = new Damage (), Handle = dumb.Handle, Pitch = (int) dumb.Pitch, Size = (nuint) dumb.Size };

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
            using var behind = target.Behind!.Within (new SKSizeI (width / 4, height));
            using (var parts = behind.CreateRectIterator ())
                while (parts.Next (out var part))
                    for (var y = part.Top; y < part.Bottom; y++)
                        System.Buffer.MemoryCopy (source + y * picture.RowBytes + part.Left * 4, (byte*) target.Pixels + y * target.Pitch + part.Left * 4,
                            part.Width * 4, part.Width * 4);
            target.Behind.Clear ();
        }

        /// <summary>A connected monitor and how it would be driven.</summary>
        internal readonly record struct Monitor (uint Connector, uint Crtc, Drm.Mode Mode, string Name, bool BuiltIn)
        {
            /// <summary>All it says it can be driven at.</summary>
            public Drm.Mode[] Modes { get; init; } = [];
        }

        private struct Buffer
        {
            // What of the picture it does not have yet.
            public Damage? Behind;
            public uint Handle, Framebuffer;
            public int Pitch;
            public nuint Size;
            public nint Pixels;
        }
    }
}
