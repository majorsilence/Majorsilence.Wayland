using System.Runtime.InteropServices;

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
        /// <summary>Passes on a request for the data and closes our copy of the descriptor.</summary>
        public static void Deliver (Offering? wanted, Offering? current, string type, int descriptor)
        {
            // libwayland sends a duplicate, so ours is closed either way.
            if (wanted is not null && wanted == current)
                wanted.Send (type, descriptor);
            _ = Close (descriptor);
        }

        [LibraryImport ("libc", EntryPoint = "close")]
        private static partial int Close (int descriptor);
    }
}
