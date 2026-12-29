using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor.XWayland
{
    /// <summary>
    /// Drag and drop between X11 programs and the rest, in X's protocol for it, XDND. Drags from one X11
    /// program to another need nothing from here.
    /// </summary>
    /// <remarks>
    /// Into an X11 program, this is the source of the drag as far as that program can tell. Out of one, the
    /// program goes on following the pointer, as its press is still held; wherever that is not over an X11
    /// window, a window nothing is seen of is laid over the screen for it to find, and speaks for what is
    /// really there.
    /// </remarks>
    internal sealed class XDragAndDrop : IXDragTarget, IXDrag, IDisposable
    {
        private const int Version = 5;

        private readonly Compositor _compositor;
        private readonly Xcb _x;
        // Owns the selection the data is had through, and is the source X11 targets are told of.
        private readonly uint _source;
        // What is laid over the screen for X11 sources to find.
        private readonly uint _cover;
        private readonly Func<string, IEnumerable<uint>> _atomsOf;
        private readonly Func<uint, string?> _typeOf;
        private readonly Action<string, int> _fetch;

        // Into X11: the window the pointer is over, and the one something was last dropped on.
        private Incoming? _over, _dropped;
        // Out of X11: the drag in hand, if there is one.
        private Outgoing? _out;
        private bool _covered;

        /// <param name="compositor">Whose pointer and drags these are.</param>
        /// <param name="x">The window manager's connection.</param>
        /// <param name="source">The window that stands for the XDND selection here.</param>
        /// <param name="atomsOf">The X names of a kind of data.</param>
        /// <param name="typeOf">The kind of data an X name is for, if it is one.</param>
        /// <param name="fetch">Has the X11 program that owns the selection write a kind of data to a descriptor.</param>
        public XDragAndDrop (Compositor compositor, Xcb x, uint source, Func<string, IEnumerable<uint>> atomsOf,
            Func<uint, string?> typeOf, Action<string, int> fetch)
        {
            _compositor = compositor;
            _x = x;
            _source = source;
            (_atomsOf, _typeOf, _fetch) = (atomsOf, typeOf, fetch);
            _cover = x.CreateCover ();
            x.SetNumbers (_cover, x.Atom ("XdndAware"), Xcb.AtomAtom, [Version]);
            compositor.XDragTarget = this;
            compositor.XDrag = this;
        }

        /// <summary>Whether a window is the one used here, which is nobody's to manage.</summary>
        public bool Owns (uint window) => window == _cover;

        /// <summary>What an X11 program asks for while something is dragged, or has been dropped, on it.</summary>
        public Offering? Carried => (_over ?? _dropped)?.Offering;

        public void Dispose ()
        {
            End ();
            _compositor.XDragTarget = null;
            _compositor.XDrag = null;
        }

        /// <summary>Acts on a client message, if it is one of a drag's.</summary>
        public bool Handle (uint window, uint type, ReadOnlySpan<uint> data)
        {
            if (window == _source) {
                if (type == _x.Atom ("XdndStatus"))
                    Status (data);
                else if (type == _x.Atom ("XdndFinished"))
                    Finished (data);
            } else if (window == _cover) {
                if (_out is not { } drag)
                    return true;

                if (type == _x.Atom ("XdndEnter"))
                    Entered (drag, data);
                else if (data[0] != drag.Window)
                    return true;
                else if (type == _x.Atom ("XdndPosition"))
                    Positioned (drag, data);
                else if (type == _x.Atom ("XdndLeave"))
                    Left (drag);
                else if (type == _x.Atom ("XdndDrop"))
                    Dropped (drag);
            } else {
                return false;
            }

            _compositor.Server.Flush ();
            return true;
        }

        // ── Into an X11 program ─────────────────────────────────────────────────

        public bool Enter (Surface surface, IDragSource source, TargetOffer taken, Action changed)
        {
            if (surface.Root.Role is not XSurface window || _x.Numbers (window.Id, _x.Atom ("XdndAware")) is not [var version, ..]
                || version < 3)
                return false;

            var offering = new Offering (source, source.Types, (type, descriptor) => {
                if (!source.IsGone)
                    source.Send (type, descriptor);
            }, static () => { });
            _over = new Incoming (window.Id, Math.Min ((int) version, Version), source, offering, taken, changed);

            var atoms = source.Types.SelectMany (_atomsOf).Distinct ().ToArray ();
            _x.SetNumbers (_source, _x.Atom ("XdndTypeList"), Xcb.AtomAtom, atoms);
            _x.Own (_source, _x.Atom ("XdndSelection"));
            // The first three go in the message; a fourth or more are looked up in the list.
            _x.Tell (window.Id, _x.Atom ("XdndEnter"), _source, (uint) _over.Version << 24 | (atoms.Length > 3 ? 1u : 0),
                atoms.ElementAtOrDefault (0), atoms.ElementAtOrDefault (1), atoms.ElementAtOrDefault (2));
            Moved ();
            return true;
        }

        public void Moved ()
        {
            if (_over is not { } over)
                return;

            // One position at a time: the next waits for the answer to this one.
            if (over.Asking) {
                over.MovedSince = true;
                return;
            }

            over.Asking = true;
            var (x, y) = _compositor.Seat.Position;
            var action = over.Source.Actions;
            _x.Tell (over.Window, _x.Atom ("XdndPosition"), _source, 0, (uint) Math.Max (0, _compositor.ToX (x)) << 16 | (uint) Math.Max (0, _compositor.ToX (y)), 0,
                ActionAtom (action != 0 && (action & WlDataDeviceManagerDndAction.Copy) == 0 ? WlDataDeviceManagerDndAction.Move
                    : WlDataDeviceManagerDndAction.Copy));
            _x.Flush ();
        }

        public void Drop ()
        {
            if (_over is not { } over)
                return;

            (_over, _dropped) = (null, over);
            _x.Tell (over.Window, _x.Atom ("XdndDrop"), _source, 0, 0);
            _x.Flush ();
        }

        public void Leave ()
        {
            if (_over is not { } over)
                return;

            _over = null;
            _x.Tell (over.Window, _x.Atom ("XdndLeave"), _source, 0);
            _x.Flush ();
        }

        // Whether the X11 window under the pointer would take it.
        private void Status (ReadOnlySpan<uint> data)
        {
            if (_over is not { } over || data[0] != over.Window || over.Source.IsGone)
                return;

            over.Asking = false;
            var accepted = (data[1] & 1) != 0;
            var action = accepted ? ActionNamed (data[4]) : 0;
            over.Taken.Accepted = accepted;
            over.Source.Target (accepted && over.Source.Types.Count > 0 ? over.Source.Types[0] : null);
            if (action != over.Taken.Action) {
                over.Taken.Action = action;
                if (over.Source.Version >= 3)
                    over.Source.Action (action);
            }

            over.Changed ();
            if (over.MovedSince) {
                over.MovedSince = false;
                Moved ();
            }
        }

        private void Finished (ReadOnlySpan<uint> data)
        {
            if (_dropped is not { } done || data[0] != done.Window)
                return;

            _dropped = null;
            if (done.Source.IsGone || done.Source.Version < 3)
                return;

            // Before version 5 there is no saying it went wrong.
            if (done.Version < 5 || (data[1] & 1) != 0)
                done.Source.Finished ();
            else
                done.Source.Cancelled ();
        }

        // ── Out of an X11 program ───────────────────────────────────────────────

        /// <summary>An X11 program has taken the XDND selection, which is how its drags begin.</summary>
        public void Began (uint owner)
        {
            // Only from a button held on one of its windows.
            if (owner == _source || _compositor.Seat.Held is not { } held || held.Resource.Client != _compositor.XWaylandClient)
                return;

            End ();
            _out = new Outgoing ();
        }

        public void PointerMoved ()
        {
            if (_out is null)
                return;

            var (x, y) = _compositor.Seat.Position;
            var under = _compositor.SurfaceUnderXDrag (x, y);
            Cover (under?.Resource.Client != _compositor.XWaylandClient);
        }

        public void Pressed () => End ();

        public void Released ()
        {
            if (_out is not { } drag)
                return;

            // Between X11 windows it is all theirs. Otherwise its last word, a drop or a leaving, is to come.
            if (_covered && drag.Window != 0)
                drag.Released = true;
            else
                End ();
        }

        private void Cover (bool value)
        {
            if (value == _covered)
                return;

            _covered = value;
            if (value) {
                _x.Configure (_cover, 1 | 2 | 4 | 8 | 64, [0, 0, (uint) _compositor.XDesktop.Width, (uint) _compositor.XDesktop.Height, 0]);
                _x.Map (_cover);
            } else {
                _x.Unmap (_cover);
                _compositor.Clipboard.DragOver (null);
            }

            _x.Flush ();
        }

        private void Entered (Outgoing drag, ReadOnlySpan<uint> data)
        {
            var window = data[0];
            var atoms = (data[1] & 1) != 0 ? _x.Numbers (window, _x.Atom ("XdndTypeList")) : data[2..5].ToArray ();
            var types = atoms.Where (a => a != 0).Select (_typeOf).OfType<string> ().Distinct ().ToArray ();
            // The same drag, back again.
            if (drag.Window == window)
                return;

            drag.Window = window;
            if (types.Length == 0 || _compositor.XWaylandClient is not { } client)
                return;

            drag.Source = new XSource (this, window, types);
            _compositor.Clipboard.StartForeignDrag (drag.Source, client);
        }

        private void Positioned (Outgoing drag, ReadOnlySpan<uint> data)
        {
            if (drag.Source is { } source) {
                // A move is offered only if that is what the program means to do; a copy always.
                source.Actions = WlDataDeviceManagerDndAction.Copy
                    | (ActionNamed (data[4]) & WlDataDeviceManagerDndAction.Move);
                var (x, y) = _compositor.Seat.Position;
                var under = _compositor.SurfaceUnderXDrag (x, y);
                _compositor.Clipboard.DragOver (under?.Resource.Client == _compositor.XWaylandClient ? null : under);
                _compositor.Clipboard.DragMoved ((uint) Environment.TickCount64);
                source.Answer ();
            } else {
                _x.Tell (drag.Window, _x.Atom ("XdndStatus"), _cover, 2);
                _x.Flush ();
            }
        }

        private void Left (Outgoing drag)
        {
            _compositor.Clipboard.DragOver (null);
            if (drag.Released)
                End ();
        }

        private void Dropped (Outgoing drag)
        {
            // It may have been given up meanwhile, by the screen locking.
            if (drag.Source is { } source && _compositor.Clipboard.HasForeignDrag) {
                source.Dropping = true;
                // Either takes it, to say when it has its data, or gives it up.
                _compositor.Clipboard.Drop ();
            } else {
                _x.Tell (drag.Window, _x.Atom ("XdndFinished"), _cover, 0);
            }

            _out = null;
            Cover (false);
            _x.Flush ();
        }

        // Puts away a drag out of X11 that has not ended in a drop.
        private void End ()
        {
            if (_out is null)
                return;

            _out = null;
            _compositor.Clipboard.EndForeignDrag ();
            Cover (false);
        }

        private uint ActionAtom (WlDataDeviceManagerDndAction action) => action switch {
            WlDataDeviceManagerDndAction.Move => _x.Atom ("XdndActionMove"),
            WlDataDeviceManagerDndAction.Ask => _x.Atom ("XdndActionAsk"),
            0 => 0,
            _ => _x.Atom ("XdndActionCopy")
        };

        // Any other action it names is as good as a copy.
        private WlDataDeviceManagerDndAction ActionNamed (uint atom)
        {
            if (atom == _x.Atom ("XdndActionMove"))
                return WlDataDeviceManagerDndAction.Move;
            if (atom == _x.Atom ("XdndActionAsk"))
                return WlDataDeviceManagerDndAction.Ask;
            return WlDataDeviceManagerDndAction.Copy;
        }

        // A drag into an X11 window.
        private sealed class Incoming (uint window, int version, IDragSource source, Offering offering, TargetOffer taken, Action changed)
        {
            public uint Window { get; } = window;

            public int Version { get; } = version;

            public IDragSource Source { get; } = source;

            public Offering Offering { get; } = offering;

            public TargetOffer Taken { get; } = taken;

            public Action Changed { get; } = changed;

            public bool Asking { get; set; }

            public bool MovedSince { get; set; }
        }

        // A drag out of an X11 window.
        private sealed class Outgoing
        {
            /// <summary>The program's window, once it has found the cover.</summary>
            public uint Window { get; set; }

            public XSource? Source { get; set; }

            public bool Released { get; set; }
        }

        // What an X11 program is dragging, as Wayland clients are offered it.
        private sealed class XSource (XDragAndDrop all, uint window, IReadOnlyList<string> types) : IDragSource
        {
            private bool _accepted;
            private WlDataDeviceManagerDndAction _action;

            public IReadOnlyList<string> Types => types;

            public WlDataDeviceManagerDndAction Actions { get; set; } = WlDataDeviceManagerDndAction.Copy;

            public uint Version => 3;

            public bool IsGone => false;

            public bool Dropping { get; set; }

            public void Target (string? type)
            {
                _accepted = type is not null;
                Answer ();
            }

            public void Action (WlDataDeviceManagerDndAction action)
            {
                _action = action;
                Answer ();
            }

            // Tells the program whether letting go here would do anything, and what.
            public void Answer ()
            {
                if (Dropping)
                    return;

                var yes = _accepted && _action != 0;
                // 2: go on saying where the pointer is.
                all._x.Tell (window, all._x.Atom ("XdndStatus"), all._cover, yes ? 3u : 2u, 0, 0, yes ? all.ActionAtom (_action) : 0);
                all._x.Flush ();
            }

            public void Send (string type, int descriptor) => all._fetch (type, descriptor);

            public void DropPerformed () { }

            public void Finished () => Done (true);

            public void Cancelled ()
            {
                // One cancelled before being let go has no one waiting to hear of it.
                if (Dropping)
                    Done (false);
            }

            private void Done (bool taken)
            {
                all._x.Tell (window, all._x.Atom ("XdndFinished"), all._cover, taken ? 1u : 0, taken ? all.ActionAtom (_action) : 0);
                all._x.Flush ();
            }
        }
    }
}
