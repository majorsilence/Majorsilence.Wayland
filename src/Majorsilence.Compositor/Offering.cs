using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// What is offered to be pasted, whoever offers it: an application with the keyboard, or a clipboard tool.
    /// </summary>
    /// <param name="Source">The protocol object behind it, by which it is known.</param>
    /// <param name="Types">The kinds of data it can be had as.</param>
    /// <param name="Send">Asks its owner to write one of them to a descriptor.</param>
    /// <param name="Cancel">Tells its owner that something else has taken its place.</param>
    internal sealed partial record Offering (object Source, IReadOnlyList<string> Types, Action<string, int> Send, Action Cancel)
    {
        /// <summary>Data that is held here, and needs no program to stay around for it.</summary>
        public static Offering Of (Dictionary<string, byte[]> data)
            => new (data, data.Keys.ToArray (), (type, descriptor) => {
                if (!data.TryGetValue (type, out var bytes))
                    return;

                var mine = Duplicate (descriptor);
                // Off this thread: whoever is pasting may be slow to read.
                _ = Task.Run (() => {
                    try {
                        using var stream = new FileStream (new SafeFileHandle (mine, ownsHandle: true), FileAccess.Write, 1);
                        stream.Write (bytes);
                    } catch (IOException) {
                        // It stopped reading.
                    }
                });
            }, static () => { });

        /// <summary>Passes on a request for the data and closes our copy of the descriptor.</summary>
        public static void Deliver (Offering? wanted, Offering? current, string type, int descriptor)
        {
            // libwayland sends a duplicate, so ours is closed either way.
            if (wanted is not null && wanted == current)
                wanted.Send (type, descriptor);
            _ = Close (descriptor);
        }

        [LibraryImport ("libc", EntryPoint = "dup")]
        private static partial int Duplicate (int descriptor);

        [LibraryImport ("libc", EntryPoint = "close")]
        private static partial int Close (int descriptor);
    }
}
