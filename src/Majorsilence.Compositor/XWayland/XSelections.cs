using System.Runtime.InteropServices;
using System.Text;
using Majorsilence.Wayland.Server;
using Microsoft.Win32.SafeHandles;

namespace Majorsilence.Compositor.XWayland
{
    /// <summary>
    /// Carries the clipboard, what is pasted with the middle button, and what is dragged, between X11 programs
    /// and the rest.
    /// </summary>
    internal sealed partial class XSelections : IDisposable
    {
        // A bound on what is held while it is passed on.
        private const int MaxBytes = 64 * 1024 * 1024;
        // More than this goes to an X11 program a piece at a time.
        private const int PieceBytes = 256 * 1024;
        private const int MaxOutgoing = 16;

        private readonly Compositor _compositor;
        private readonly Xcb _x;
        private readonly Board[] _boards;
        private readonly Board _dragged;
        // What is part way to an X11 program, by the window and property it is going to.
        private readonly Dictionary<(uint Window, uint Property), Pieces> _outgoing = new ();

        public XSelections (Compositor compositor, Xcb x)
        {
            _compositor = compositor;
            _x = x;
            _boards = [
                new Board (this, x.Atom ("CLIPBOARD"), () => compositor.Clipboard.Selection, compositor.Clipboard.Set, compositor.Clipboard.Withdraw),
                new Board (this, Xcb.AtomPrimary, () => compositor.PrimarySelection.Selection, compositor.PrimarySelection.Set,
                    compositor.PrimarySelection.Withdraw),
                // What is dragged: offered only while a drag is on an X11 window, and set by no one here.
                new Board (this, x.Atom ("XdndSelection"), () => Drag?.Carried, static _ => { }, static _ => { })
            ];
            _dragged = _boards[2];
            Drag = new XDragAndDrop (compositor, x, _dragged.Window, _dragged.Targets, _dragged.MimeType, _dragged.Send);
            compositor.Clipboard.Changed += _boards[0].Changed;
            compositor.PrimarySelection.Changed += _boards[1].Changed;
            // What was copied before the first X11 program started.
            foreach (var board in _boards)
                board.Changed ();
        }

        public XDragAndDrop Drag { get; }

        /// <summary>Whether a window is one of those used here, which is nobody's to manage.</summary>
        public bool Owns (uint window) => _boards.Any (b => b.Window == window) || Drag.Owns (window);

        public void Dispose ()
        {
            _compositor.Clipboard.Changed -= _boards[0].Changed;
            _compositor.PrimarySelection.Changed -= _boards[1].Changed;
            Drag.Dispose ();
            _outgoing.Clear ();
            foreach (var board in _boards)
                board.Dispose ();
        }

        /// <summary>Acts on an event, if it is one about selections.</summary>
        public bool Handle (byte[] e)
        {
            static uint Word (byte[] e, int at) => BitConverter.ToUInt32 (e, at);

            var type = e[0] & 0x7f;
            if (type == _x.SelectionChanged) {
                if (Word (e, 12) == _dragged.Atom)
                    Drag.Began (Word (e, 8));
                else
                    Array.Find (_boards, b => b.Atom == Word (e, 12))?.Taken (Word (e, 8));
                return true;
            }

            if (type == Xcb.ClientMessage) {
                Span<uint> data = stackalloc uint[5];
                for (var i = 0; i < data.Length; i++)
                    data[i] = Word (e, 12 + i * 4);
                return Drag.Handle (Word (e, 4), Word (e, 8), data);
            }

            // Whoever has gone will take no more pieces.
            if (type == Xcb.DestroyNotify)
                foreach (var key in _outgoing.Keys.Where (k => k.Window == Word (e, 8)).ToArray ())
                    _outgoing.Remove (key);

            // 1 is a property taken away: an X11 program is ready for the next piece.
            if (type == Xcb.PropertyNotify && e[16] == 1 && Continue (Word (e, 4), Word (e, 8)))
                return true;

            switch (type) {
                case Xcb.SelectionRequest:
                    Array.Find (_boards, b => b.Atom == Word (e, 16))?.Asked (Word (e, 4), Word (e, 12), Word (e, 20), Word (e, 24));
                    return true;
                case Xcb.SelectionNotify:
                    Array.Find (_boards, b => b.Window == Word (e, 8))?.Converted (Word (e, 16), Word (e, 20));
                    return true;
                case Xcb.PropertyNotify when Array.Find (_boards, b => b.Window == Word (e, 4)) is { } board:
                    // 0 is a new value.
                    if (e[16] == 0)
                        board.Arrived (Word (e, 8));
                    return true;
                default:
                    return false;
            }
        }

        // Sends more than fits in one property: each piece once the last has been taken, and then an empty one.
        private void InPieces (uint requestor, uint property, uint target, byte[] data)
        {
            if (_outgoing.Count >= MaxOutgoing)
                _outgoing.Remove (_outgoing.Keys.First ());
            _outgoing[(requestor, property)] = new Pieces (target, data);
            _x.Listen (requestor, Xcb.PropertyChange);
            _x.SetNumbers (requestor, property, _x.Atom ("INCR"), [(uint) data.Length]);
        }

        private bool Continue (uint window, uint property)
        {
            if (!_outgoing.TryGetValue ((window, property), out var pieces))
                return false;

            var size = Math.Min (pieces.Data.Length - pieces.Sent, Math.Min (PieceBytes, _x.MaxPropertyBytes));
            _x.SetBytes (window, property, pieces.Target, pieces.Data.AsSpan (pieces.Sent, size));
            pieces.Sent += size;
            if (size == 0)
                _outgoing.Remove ((window, property));
            _x.Flush ();
            return true;
        }

        // One of the selections.
        private sealed class Board : IDisposable
        {
            private readonly XSelections _all;
            private readonly Xcb _x;
            private readonly Func<Offering?> _current;
            private readonly Action<Offering?> _set;
            private readonly Action<object> _withdraw;
            private readonly Dictionary<uint, Transfer> _transfers = new ();
            private readonly List<WaylandDescriptorSource> _reading = new ();
            private uint _targets;

            public Board (XSelections all, uint atom, Func<Offering?> current, Action<Offering?> set, Action<object> withdraw)
            {
                _all = all;
                _x = all._x;
                Atom = atom;
                (_current, _set, _withdraw) = (current, set, withdraw);
                Window = _x.CreateWindow ();
                _x.Listen (Window, Xcb.PropertyChange);
                _x.WatchSelection (Window, atom);
                _targets = 0;
            }

            public uint Atom { get; }

            public uint Window { get; }

            public void Dispose ()
            {
                foreach (var source in _reading.ToArray ())
                    source.Dispose ();
                _reading.Clear ();
                foreach (var transfer in _transfers.Values)
                    transfer.Abandon ();
                _transfers.Clear ();
                _withdraw (this);
            }

            // What there is to paste has changed: X11 programs are told it is here to be had.
            public void Changed ()
            {
                if (_current () is { } offering && offering.Source != this) {
                    _x.Own (Window, Atom);
                    _x.Flush ();
                }
            }

            // Another owner: if an X11 program in front, what it offers is found out.
            public void Taken (uint owner)
            {
                if (owner == Window)
                    return;

                if (owner == 0) {
                    _withdraw (this);
                    return;
                }

                // As for a Wayland program, only the one being used may change what is pasted.
                if (_all._compositor.Active is not X11Window)
                    return;

                _targets = _x.Atom ("_MAJORSILENCE_TARGETS");
                _x.Convert (Window, Atom, _x.Atom ("TARGETS"), _targets);
            }

            public void Converted (uint target, uint property)
            {
                if (target == _x.Atom ("TARGETS")) {
                    if (property == 0)
                        return;

                    var atoms = MemoryMarshal.Cast<byte, uint> (_x.TakeProperty (Window, property, out _)).ToArray ();
                    var types = atoms.Select (MimeType).OfType<string> ().Distinct ().ToArray ();
                    if (types.Length > 0) {
                        _set (new Offering (this, types, Send, static () => { }));
                        _all._compositor.Server.Flush ();
                    }

                    return;
                }

                // Refused: the program that wanted it sees an empty paste.
                if (property == 0) {
                    if (_transfers.FirstOrDefault (t => t.Value.Target == target) is { Value: { } refused } found) {
                        _transfers.Remove (found.Key);
                        refused.Abandon ();
                    }

                    return;
                }

                if (!_transfers.TryGetValue (property, out var transfer))
                    return;

                var data = _x.TakeProperty (Window, property, out var type);
                if (type == _x.Atom ("INCR")) {
                    // It comes in pieces, each a new value of the property, ended by an empty one.
                    transfer.InPieces = true;
                    return;
                }

                transfer.Data.Write (data);
                Finish (property, transfer);
            }

            public void Arrived (uint property)
            {
                if (!_transfers.TryGetValue (property, out var transfer) || !transfer.InPieces)
                    return;

                var piece = _x.TakeProperty (Window, property, out _);
                if (piece.Length == 0) {
                    Finish (property, transfer);
                } else if (transfer.Data.Length + piece.Length > MaxBytes) {
                    _transfers.Remove (property);
                    transfer.Abandon ();
                } else {
                    transfer.Data.Write (piece);
                }
            }

            // A Wayland program pastes what an X11 program has.
            public void Send (string type, int descriptor)
            {
                var number = 0;
                uint property;
                do {
                    property = _x.Atom ("_MAJORSILENCE_PASTE_" + number++);
                } while (_transfers.ContainsKey (property) && number < 16);

                // Sixteen pastes at once have gone unanswered: the oldest is given up.
                if (_transfers.Remove (property, out var stale))
                    stale.Abandon ();

                var target = type switch {
                    "text/plain;charset=utf-8" => _x.Atom ("UTF8_STRING"),
                    "text/plain" => Xcb.AtomString,
                    _ => _x.Atom (type)
                };
                _transfers[property] = new Transfer (target, Duplicate (descriptor));
                _x.Convert (Window, Atom, target, property);
                _x.Flush ();
            }

            private void Finish (uint property, Transfer transfer)
            {
                _transfers.Remove (property);
                var (data, descriptor) = (transfer.Data.ToArray (), transfer.Descriptor);
                // Off this thread: whoever is pasting may be slow to read, or be waiting on us.
                _ = Task.Run (() => {
                    try {
                        using var stream = new FileStream (new SafeFileHandle (descriptor, ownsHandle: true), FileAccess.Write, 1);
                        stream.Write (data);
                    } catch (IOException) {
                        // It stopped reading.
                    }
                });
            }

            // An X11 program pastes what a Wayland program has.
            public void Asked (uint time, uint requestor, uint target, uint property)
            {
                // Older programs name no property, and mean the target.
                if (property == 0)
                    property = target;
                void Answer (uint with)
                {
                    _x.Answer (requestor, Atom, target, with, time);
                    _x.Flush ();
                }

                var offering = _current ();
                if (offering is null || offering.Source == this) {
                    Answer (0);
                    return;
                }

                if (target == _x.Atom ("TARGETS")) {
                    var atoms = offering.Types.SelectMany (Targets).Append (_x.Atom ("TARGETS")).Distinct ().ToArray ();
                    _x.SetNumbers (requestor, property, Xcb.AtomAtom, atoms);
                    Answer (property);
                    return;
                }

                var type = offering.Types.FirstOrDefault (t => Targets (t).Contains (target));
                var ends = new int[2];
                // O_CLOEXEC, and our end does not wait.
                if (type is null || Pipe (ends, 0x80000) != 0) {
                    Answer (0);
                    return;
                }

                _ = Control (ends[0], 4, 0x800);
                var data = new MemoryStream ();
                WaylandDescriptorSource? source = null;
                source = _all._compositor.Server.WatchDescriptor (ends[0], WaylandDescriptorEvents.Readable, events => {
                    var buffer = new byte[65536];
                    nint read;
                    while ((read = Read (ends[0], buffer, buffer.Length)) > 0 && data.Length <= MaxBytes)
                        data.Write (buffer, 0, (int) read);
                    // Nothing more yet.
                    if (read < 0 && Marshal.GetLastPInvokeError () == 11)
                        return;

                    source!.Dispose ();
                    _reading.Remove (source);
                    _ = Close (ends[0]);
                    if (read != 0 || data.Length > MaxBytes) {
                        Answer (0);
                        return;
                    }

                    if (data.Length > Math.Min (PieceBytes, _x.MaxPropertyBytes))
                        _all.InPieces (requestor, property, target, data.ToArray ());
                    else
                        _x.SetBytes (requestor, property, target, data.ToArray ());
                    Answer (property);
                });
                _reading.Add (source);
                Offering.Deliver (offering, offering, type, ends[1]);
                _all._compositor.Server.Flush ();
            }

            // The X names of a kind of data.
            public IEnumerable<uint> Targets (string type) => type switch {
                "text/plain;charset=utf-8" => [_x.Atom (type), _x.Atom ("UTF8_STRING")],
                "text/plain" => [_x.Atom (type), Xcb.AtomString, _x.Atom ("TEXT")],
                _ => [_x.Atom (type)]
            };

            public string? MimeType (uint atom)
            {
                if (atom == _x.Atom ("UTF8_STRING"))
                    return "text/plain;charset=utf-8";
                if (atom == Xcb.AtomString)
                    return "text/plain";

                var name = _x.AtomName (atom);
                // The rest of what X lists are not kinds of data.
                return name.Contains ('/', StringComparison.Ordinal) ? name : null;
            }
        }

        private sealed class Pieces (uint target, byte[] data)
        {
            public uint Target { get; } = target;

            public byte[] Data { get; } = data;

            public int Sent { get; set; }
        }

        private sealed class Transfer (uint target, int descriptor)
        {
            public uint Target { get; } = target;

            public int Descriptor { get; } = descriptor;

            public bool InPieces { get; set; }

            public MemoryStream Data { get; } = new ();

            public void Abandon () => _ = Close (Descriptor);
        }

        [LibraryImport ("libc", EntryPoint = "dup", SetLastError = true)]
        private static partial int Duplicate (int descriptor);

        [LibraryImport ("libc", EntryPoint = "pipe2")]
        private static partial int Pipe ([Out] int[] ends, int flags);

        [LibraryImport ("libc", EntryPoint = "fcntl")]
        private static partial int Control (int fd, int command, int argument);

        [LibraryImport ("libc", EntryPoint = "read", SetLastError = true)]
        private static partial nint Read (int fd, [Out] byte[] into, nint count);

        [LibraryImport ("libc", EntryPoint = "close")]
        private static partial int Close (int descriptor);
    }
}
