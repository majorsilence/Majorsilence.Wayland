using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Majorsilence.Wayland.Server;
using SkiaSharp;

namespace Majorsilence.Compositor.XWayland
{
    /// <summary>
    /// What makes the X server's windows windows here: it hears what the programs ask, shows them among the
    /// others, and tells them where they are and when the keyboard is theirs. Used on the compositor's thread.
    /// </summary>
    internal sealed class XWindowManager : IDisposable
    {
        // Of configure requests: which values the program set.
        private const ushort SetX = 1, SetY = 2, SetWidth = 4, SetHeight = 8, SetStacking = 64;

        private static readonly string[] Supported = [
            "_NET_WM_NAME", "_NET_WM_STATE", "_NET_WM_STATE_FULLSCREEN", "_NET_WM_STATE_MAXIMIZED_VERT",
            "_NET_WM_STATE_MAXIMIZED_HORZ", "_NET_ACTIVE_WINDOW", "_NET_WM_MOVERESIZE", "_NET_SUPPORTING_WM_CHECK"
        ];

        private readonly Compositor _compositor;
        private readonly Xcb _x;
        private readonly Action _lost;
        private readonly Dictionary<uint, XSurface> _windows = new ();
        private readonly Dictionary<ulong, Surface> _serials = new ();
        private readonly byte[] _event = new byte[32];
        private readonly WaylandDescriptorSource _source;
        private readonly uint _check;
        private readonly XSelections? _selections;
        // Runs out at once, to look for what came while something was being sent or asked.
        private readonly WaylandTimer _again;
        private uint _focused;
        private bool _reading, _disposed;

        public XWindowManager (Compositor compositor, Xcb x, Action lost)
        {
            _compositor = compositor;
            _x = x;
            _lost = lost;

            x.Listen (x.Root, Xcb.SubstructureNotify | Xcb.SubstructureRedirect | Xcb.PropertyChange);
            x.Redirect ();
            // How a window manager says it is there, and what of the conventions it keeps.
            _check = x.CreateWindow ();
            x.SetNumbers (x.Root, x.Atom ("_NET_SUPPORTING_WM_CHECK"), Xcb.AtomWindow, [_check]);
            x.SetNumbers (_check, x.Atom ("_NET_SUPPORTING_WM_CHECK"), Xcb.AtomWindow, [_check]);
            x.SetText (_check, x.Atom ("_NET_WM_NAME"), x.Atom ("UTF8_STRING"), "Majorsilence");
            x.SetNumbers (x.Root, x.Atom ("_NET_SUPPORTED"), Xcb.AtomAtom, Supported.Select (x.Atom).ToArray ());
            // Before the next line: the server keeps programs waiting until there is a window manager, and they
            // read this once, as they connect.
            Announce ();
            x.Own (_check, x.Atom ("WM_S0"));
            x.Own (_check, x.Atom ("_NET_WM_CM_S0"));
            _selections = new XSelections (compositor, x);
            x.Flush ();

            _source = compositor.Server.WatchDescriptor (x.FileDescriptor, WaylandDescriptorEvents.Readable, _ => Read ());
            _again = compositor.Server.CreateTimer (Read);
            x.Talked += () => {
                if (!_reading && !_disposed)
                    _again.Start (TimeSpan.FromMilliseconds (1));
            };
            compositor.XRescaled += Rescaled;
            compositor.Presented += Sync;
            compositor.SurfaceSerial += Named;
            // What came while the above was being asked.
            Read ();
        }

        public void Dispose ()
        {
            if (_disposed)
                return;

            _disposed = true;
            _compositor.XRescaled -= Rescaled;
            _compositor.Presented -= Sync;
            _compositor.SurfaceSerial -= Named;
            _source.Dispose ();
            _again.Dispose ();
            _selections?.Dispose ();
            foreach (var window in _windows.Values.ToArray ())
                Hide (window);
            _windows.Clear ();
            _x.Dispose ();
        }

        private void Read ()
        {
            if (_disposed || _reading)
                return;

            _reading = true;
            _x.Flush ();
            while (!_disposed && _x.Poll (_event)) {
                do
                    Handle (_event);
                while (!_disposed && _x.Poll (_event));

                // More may come in as this goes out, so it is looked for once again.
                if (!_disposed)
                    _x.Flush ();
            }

            _reading = false;
            if (!_disposed && _x.Broken)
                _lost ();
        }

        private void Handle (ReadOnlySpan<byte> e)
        {
            static uint Word (ReadOnlySpan<byte> e, int at) => BinaryPrimitives.ReadUInt32LittleEndian (e[at..]);
            static int Signed (ReadOnlySpan<byte> e, int at) => BinaryPrimitives.ReadInt16LittleEndian (e[at..]);
            static int Short (ReadOnlySpan<byte> e, int at) => BinaryPrimitives.ReadUInt16LittleEndian (e[at..]);

            if (_selections?.Handle (_event) == true)
                return;

            switch (e[0] & 0x7f) {
                case Xcb.CreateNotify: {
                    var id = Word (e, 8);
                    if (id == _check || _selections?.Owns (id) == true)
                        break;
                    var window = new XSurface (this, id) {
                        Box = SKRectI.Create (Signed (e, 12), Signed (e, 14), Short (e, 16), Short (e, 18)),
                        OverrideRedirect = e[22] != 0
                    };
                    _windows[id] = window;
                    _x.Listen (id, Xcb.PropertyChange);
                    break;
                }
                case Xcb.DestroyNotify:
                    if (_windows.Remove (Word (e, 8), out var gone))
                        Hide (gone);
                    break;
                case Xcb.MapRequest:
                    if (_windows.TryGetValue (Word (e, 8), out var wanted)) {
                        ReadProperties (wanted);
                        wanted.MapRequested = true;
                        _x.Map (wanted.Id);
                        Show (wanted);
                    }

                    break;
                case Xcb.MapNotify:
                    if (_windows.TryGetValue (Word (e, 8), out var mapped)) {
                        mapped.OverrideRedirect = e[12] != 0;
                        if (mapped.OverrideRedirect)
                            ReadProperties (mapped);
                        mapped.MapRequested = true;
                        Show (mapped);
                    }

                    break;
                case Xcb.UnmapNotify:
                    if (_windows.TryGetValue (Word (e, 8), out var unmapped)) {
                        unmapped.MapRequested = false;
                        Hide (unmapped);
                        // It names a surface anew if it is mapped again.
                        Release (unmapped);
                    }

                    break;
                case Xcb.ConfigureRequest:
                    Requested (e);
                    break;
                case Xcb.ConfigureNotify:
                    // Of one the desktop places, the desktop knows better; the rest are where they say.
                    if (_windows.TryGetValue (Word (e, 8), out var moved) && moved.Managed is null) {
                        moved.OverrideRedirect = e[26] != 0;
                        moved.Box = SKRectI.Create (Signed (e, 16), Signed (e, 18), Short (e, 20), Short (e, 22));
                        _compositor.ScheduleFrame ();
                    }

                    break;
                case Xcb.PropertyNotify:
                    if (_windows.TryGetValue (Word (e, 4), out var changed) && changed.MapRequested) {
                        ReadProperties (changed);
                        changed.Managed?.Refresh ();
                        _compositor.ScheduleFrame ();
                    }

                    break;
                case Xcb.ClientMessage:
                    Message (Word (e, 4), Word (e, 8), Word (e, 12), Word (e, 16), Word (e, 20));
                    break;
            }
        }

        private void Requested (ReadOnlySpan<byte> e)
        {
            var id = BinaryPrimitives.ReadUInt32LittleEndian (e[8..]);
            if (!_windows.TryGetValue (id, out var window))
                return;

            var mask = BinaryPrimitives.ReadUInt16LittleEndian (e[26..]);
            var box = window.Box;
            var x = (mask & SetX) != 0 ? BinaryPrimitives.ReadInt16LittleEndian (e[16..]) : box.Left;
            var y = (mask & SetY) != 0 ? BinaryPrimitives.ReadInt16LittleEndian (e[18..]) : box.Top;
            var width = (mask & SetWidth) != 0 ? BinaryPrimitives.ReadUInt16LittleEndian (e[20..]) : box.Width;
            var height = (mask & SetHeight) != 0 ? BinaryPrimitives.ReadUInt16LittleEndian (e[22..]) : box.Height;
            var asked = SKRectI.Create (x, y, Math.Max (1, width), Math.Max (1, height));
            if (window.Managed is { } managed)
                managed.Requested (asked, moves: (mask & (SetX | SetY)) != 0);
            else
                // Not yet on screen: as it likes.
                Place (window, asked);
        }

        private void Message (uint id, uint type, uint first, uint second, uint third)
        {
            if (!_windows.TryGetValue (id, out var window))
                return;

            if (type == _x.Atom ("WL_SURFACE_SERIAL")) {
                Release (window);
                window.Serial = first | (ulong) second << 32;
                if (_serials.TryGetValue (window.Serial, out var surface))
                    Join (window, surface);
            } else if (type == _x.Atom ("_NET_WM_STATE") && window.Managed is { } managed) {
                // 0 takes away, 1 adds, 2 turns over; then up to two states.
                bool Named (string name) => second == _x.Atom (name) || third == _x.Atom (name);
                bool Now (bool current) => first == 2 ? !current : first == 1;
                if (Named ("_NET_WM_STATE_FULLSCREEN"))
                    managed.SetFullscreen (Now (managed.IsFullscreen));
                if (Named ("_NET_WM_STATE_MAXIMIZED_VERT") || Named ("_NET_WM_STATE_MAXIMIZED_HORZ"))
                    managed.SetMaximized (Now (managed.IsMaximized));
            } else if (type == _x.Atom ("_NET_ACTIVE_WINDOW") && window.Managed is { } wanting) {
                // Asking for attention, not taking it.
                if (_compositor.Active != wanting)
                    wanting.Urgent = true;
                _compositor.ScheduleFrame ();
            } else if (type == _x.Atom ("WM_CHANGE_STATE") && first == 3 && window.Managed is { } away) {
                _compositor.Minimize (away);
            } else if (type == _x.Atom ("_NET_WM_MOVERESIZE") && window.Managed is { } dragged && !dragged.IsFullscreen) {
                // A program that draws its own frame hands the drag over. 8 is moving; the rest are edges.
                var edges = third switch { 0 => 5u, 1 => 1u, 2 => 9u, 3 => 8u, 4 => 10u, 5 => 2u, 6 => 6u, 7 => 4u, _ => 0u };
                if (third <= 8)
                    _compositor.Seat.StartDrag (dragged, (Wayland.Server.Protocols.XdgToplevelResizeEdge) edges);
            }
        }

        private void ReadProperties (XSurface window)
        {
            var id = window.Id;
            var title = _x.Property (id, _x.Atom ("_NET_WM_NAME"));
            window.Title = title.Length > 0 ? Encoding.UTF8.GetString (title) : Encoding.Latin1.GetString (_x.Property (id, Xcb.AtomWmName));
            // Two names, each ended by a zero: the second is the program's.
            var names = Encoding.Latin1.GetString (_x.Property (id, Xcb.AtomWmClass)).Split ('\0', StringSplitOptions.RemoveEmptyEntries);
            window.Class = names.Length > 0 ? names[^1] : string.Empty;
            window.TransientFor = _x.Numbers (id, Xcb.AtomWmTransientFor) is [var parent, ..] ? parent : 0;
            var protocols = _x.Numbers (id, _x.Atom ("WM_PROTOCOLS"));
            window.DeletesWindow = protocols.Contains (_x.Atom ("WM_DELETE_WINDOW"));
            window.TakesFocus = protocols.Contains (_x.Atom ("WM_TAKE_FOCUS"));

            // Motif's hints, still how a program says it wants no frame.
            var motif = _x.Numbers (id, _x.Atom ("_MOTIF_WM_HINTS"));
            var frameless = motif.Length >= 3 && (motif[0] & 2) != 0 && motif[2] == 0;
            var types = _x.Numbers (id, _x.Atom ("_NET_WM_WINDOW_TYPE"));
            window.IsDialog = types.Length > 0 && !types.Contains (_x.Atom ("_NET_WM_WINDOW_TYPE_NORMAL"));
            window.WantsFrame = !frameless && !types.Contains (_x.Atom ("_NET_WM_WINDOW_TYPE_SPLASH"));

            var hints = _x.Numbers (id, Xcb.AtomWmNormalHints);
            // Flags, four unused, then the smallest and the largest size.
            window.Minimum = hints.Length >= 7 && (hints[0] & 16) != 0 ? new SKSizeI ((int) hints[5], (int) hints[6]) : default;
            window.Maximum = hints.Length >= 9 && (hints[0] & 32) != 0 ? new SKSizeI ((int) hints[7], (int) hints[8]) : default;
        }

        // A surface has said which it is; its window may have, or may yet.
        private void Named (Surface surface, ulong serial)
        {
            _serials[serial] = surface;
            if (_windows.Values.FirstOrDefault (w => w.Serial == serial) is { } window)
                Join (window, surface);
        }

        private void Join (XSurface window, Surface surface)
        {
            if (surface.Role is not null && surface.Role != window)
                // Taken over from a window that has let go of it.
                if (surface.Role is XSurface before)
                    Release (before);
                else
                    return;

            window.Surface = surface;
            surface.Role = window;
            Show (window);
        }

        private void Release (XSurface window)
        {
            Hide (window);
            if (window.Surface is { } surface && surface.Role == window)
                surface.Role = null;
            window.Surface = null;
            _serials.Remove (window.Serial);
            window.Serial = 0;
        }

        /// <summary>Puts a window on screen once it is both asked to be and has something to show.</summary>
        public void Show (XSurface window)
        {
            var drawn = window.MapRequested && window.Surface?.Content is not null;
            if (!drawn) {
                Hide (window);
                return;
            }

            if (window.Managed is not null || window.Popup is not null) {
                _compositor.ScheduleFrame ();
                return;
            }

            if (window.OverrideRedirect) {
                window.Popup = new X11Popup (_compositor, window);
                _compositor.XPopups.Add (window.Popup);
                window.Surface!.EnterOutput ();
                _compositor.Seat.Refresh ();
                _compositor.ScheduleFrame ();
                return;
            }

            var states = _x.Numbers (window.Id, _x.Atom ("_NET_WM_STATE"));
            var managed = new X11Window (_compositor, window, states.Contains (_x.Atom ("_NET_WM_STATE_FULLSCREEN")),
                states.Contains (_x.Atom ("_NET_WM_STATE_MAXIMIZED_VERT")) || states.Contains (_x.Atom ("_NET_WM_STATE_MAXIMIZED_HORZ")));
            window.Managed = managed;
            if (window.TransientFor != 0 && _windows.TryGetValue (window.TransientFor, out var parent))
                managed.Parent = parent.Managed;
            managed.Map ();
        }

        private void Hide (XSurface window)
        {
            if (window.Managed is { } managed) {
                window.Managed = null;
                if (_focused == window.Id)
                    _focused = 0;
                managed.Unmap ();
            }

            if (window.Popup is { } popup) {
                window.Popup = null;
                _compositor.XPopups.Remove (popup);
                window.Surface?.LeaveOutput ();
                _compositor.Seat.Refresh ();
                _compositor.ScheduleFrame ();
            }
        }

        public void Place (XSurface window, SKRectI box)
        {
            window.Box = box;
            _x.Configure (window.Id, SetX | SetY | SetWidth | SetHeight, [(uint) box.Left, (uint) box.Top, (uint) box.Width, (uint) box.Height]);
            _x.TellPlace (window.Id, box.Left, box.Top, box.Width, box.Height);
            _x.Flush ();
        }

        public void State (XSurface window, bool fullscreen, bool maximized)
        {
            var states = new List<uint> ();
            if (fullscreen)
                states.Add (_x.Atom ("_NET_WM_STATE_FULLSCREEN"));
            if (maximized) {
                states.Add (_x.Atom ("_NET_WM_STATE_MAXIMIZED_VERT"));
                states.Add (_x.Atom ("_NET_WM_STATE_MAXIMIZED_HORZ"));
            }

            _x.SetNumbers (window.Id, _x.Atom ("_NET_WM_STATE"), Xcb.AtomAtom, states.ToArray ());
        }

        public int ProcessOf (XSurface window)
            => _x.Numbers (window.Id, _x.Atom ("_NET_WM_PID")) is [var process, ..] ? (int) process : 0;

        public void Kill (XSurface window)
        {
            _x.Kill (window.Id);
            _x.Flush ();
        }

        public void Close (XSurface window)
        {
            if (window.DeletesWindow)
                _x.Tell (window.Id, _x.Atom ("WM_PROTOCOLS"), _x.Atom ("WM_DELETE_WINDOW"));
            else
                _x.Kill (window.Id);
            _x.Flush ();
        }

        /// <summary>A surface has been destroyed, which may be before its window is said to have gone.</summary>
        public void Gone (Surface surface)
        {
            foreach (var serial in _serials.Where (s => s.Value == surface).Select (s => s.Key).ToArray ())
                _serials.Remove (serial);
            if (surface.Role is XSurface window)
                Release (window);
        }

        // How large to draw, where the toolkits look for it: the server's resources, as xrdb sets them.
        private void Announce ()
        {
            var property = _x.Atom ("RESOURCE_MANAGER");
            var set = Encoding.UTF8.GetString (_x.Property (_x.Root, property)).Split ('\n', StringSplitOptions.RemoveEmptyEntries);
            var lines = set.Where (l => !l.StartsWith ("Xft.dpi:", StringComparison.Ordinal) && !l.StartsWith ("Xcursor.size:", StringComparison.Ordinal))
                .Append (string.Create (CultureInfo.InvariantCulture, $"Xft.dpi:\t{Math.Round (96 * _compositor.XUnits)}"))
                .Append (string.Create (CultureInfo.InvariantCulture, $"Xcursor.size:\t{Math.Round (24 * _compositor.XUnits)}"));
            _x.SetText (_x.Root, property, Xcb.AtomString, string.Concat (lines.Select (l => l + "\n")));
        }

        private void Rescaled (double before)
        {
            Announce ();
            foreach (var window in _windows.Values.ToArray ())
                window.Managed?.Rescaled (before);
            _x.Flush ();
        }

        // After every frame: where windows have been moved to, and which has the keyboard.
        private void Sync ()
        {
            var active = _compositor.Active as X11Window;
            // Only while the keyboard is really its: not under a menu of the desktop's, or a locked screen.
            if (active is not null && (_compositor.KeyboardTarget != active.Surface))
                active = null;
            foreach (var window in _windows.Values)
                window.Managed?.Follow ();

            var focus = active?.XId ?? 0;
            if (focus == _focused)
                return;

            _focused = focus;
            if (focus != 0 && _windows.TryGetValue (focus, out var chosen)) {
                // Above the others on the X side too, or they would get its clicks.
                _x.Configure (focus, SetStacking, [0]);
                _x.Focus (focus);
                if (chosen.TakesFocus)
                    _x.Tell (focus, _x.Atom ("WM_PROTOCOLS"), _x.Atom ("WM_TAKE_FOCUS"));
            } else {
                _x.Focus (0);
            }

            _x.SetNumbers (_x.Root, _x.Atom ("_NET_ACTIVE_WINDOW"), Xcb.AtomWindow, [focus]);
            _x.Flush ();
        }
    }
}
