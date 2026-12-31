using System.Runtime.InteropServices;
using Majorsilence.Wayland.Server;

namespace Majorsilence.Compositor
{
    // What was copied stays after the program it was copied in has closed. Wayland keeps nothing itself: a copy
    // is only a promise by that program to hand the data over. So a copy of our own is read as soon as
    // something is copied, and put in its place when it goes.
    internal sealed partial class Clipboard
    {
        // As much as is kept of one thing copied, in all its forms together.
        private const int MaxKept = 16 * 1024 * 1024;
        // Password managers mark what they copy with this, and mean it to go when they do.
        private const string Secret = "x-kde-passwordManagerHint";

        // The kinds worth keeping: what other programs are likely to ask for.
        private static readonly string[] Kept = [
            "text/plain;charset=utf-8", "text/plain", "UTF8_STRING", "STRING", "TEXT", "text/html", "text/uri-list",
            "x-special/gnome-copied-files", "application/x-kde-cutselection", "image/png", "image/jpeg", "image/svg+xml"
        ];

        // Our copy of the selection, so far.
        private readonly Dictionary<string, byte[]> _copy = new ();
        private readonly List<WaylandDescriptorSource> _reading = new ();
        private int _size;

        // Begins a new copy, of what has just been put on the clipboard.
        private void Keep (Offering? offering)
        {
            Forget ();
            // What is already ours needs no keeping.
            if (offering is null || offering.Source is Dictionary<string, byte[]> || offering.Types.Contains (Secret))
                return;

            foreach (var type in offering.Types.Where (Kept.Contains).Distinct ())
                Read (offering, type);
        }

        private void Forget ()
        {
            foreach (var source in _reading)
                source.Dispose ();
            _reading.Clear ();
            _copy.Clear ();
            _size = 0;
        }

        // What is left once its owner has gone, or null if nothing of it was had in time.
        private Offering? Remains ()
            => _copy.Count == 0 ? null : Offering.Of (new Dictionary<string, byte[]> (_copy));

        private void Read (Offering offering, string type)
        {
            var ends = new int[2];
            // O_CLOEXEC, and our end does not wait.
            if (Pipe (ends, 0x80000) != 0)
                return;

            _ = Control (ends[0], 4, 0x800);
            var data = new MemoryStream ();
            WaylandDescriptorSource? source = null;
            source = _compositor.Server.WatchDescriptor (ends[0], WaylandDescriptorEvents.Readable, events => {
                var buffer = new byte[65536];
                nint read;
                while ((read = ReadSome (ends[0], buffer, buffer.Length)) > 0 && data.Length <= MaxKept)
                    data.Write (buffer, 0, (int) read);
                // Nothing more yet.
                if (read < 0 && Marshal.GetLastPInvokeError () == 11)
                    return;

                source!.Dispose ();
                _reading.Remove (source);
                _ = Close (ends[0]);
                // All of it, and room for it, or none.
                if (read == 0 && data.Length > 0 && _size + data.Length <= MaxKept) {
                    _copy[type] = data.ToArray ();
                    _size += (int) data.Length;
                }
            });
            _reading.Add (source);
            Offering.Deliver (offering, offering, type, ends[1]);
        }

        [LibraryImport ("libc", EntryPoint = "pipe2")]
        private static partial int Pipe ([Out] int[] ends, int flags);

        [LibraryImport ("libc", EntryPoint = "fcntl")]
        private static partial int Control (int fd, int command, int argument);

        [LibraryImport ("libc", EntryPoint = "read", SetLastError = true)]
        private static partial nint ReadSome (int fd, [Out] byte[] into, nint count);
    }
}
