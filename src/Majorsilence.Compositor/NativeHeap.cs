using System.Runtime.InteropServices;

namespace Majorsilence.Compositor
{
    /// <summary>The C library's memory, which Skia's pictures and fonts are in.</summary>
    internal static partial class NativeHeap
    {
        private const int TrimThreshold = -1, MmapThreshold = -3;

        /// <summary>
        /// Has large pieces given back to the system as soon as they are let go. Left to itself the library holds on
        /// to ever larger ones once a large one has been freed, and for a desktop, whose pictures are all large and
        /// mostly kept, that is memory for nothing. To be called before much has been allocated.
        /// </summary>
        public static void KeepSmall ()
        {
            try {
                _ = mallopt (MmapThreshold, 64 * 1024);
                _ = mallopt (TrimThreshold, 128 * 1024);
            } catch (EntryPointNotFoundException) {
                // Another C library, with ways of its own.
            }
        }

        /// <summary>Gives back what starting up has left lying free.</summary>
        public static void Trim ()
        {
            try {
                _ = malloc_trim (0);
            } catch (EntryPointNotFoundException) {
                // As above.
            }
        }

        [LibraryImport ("libc")]
        private static partial int malloc_trim (nuint keep);

        [LibraryImport ("libc")]
        private static partial int mallopt (int what, int value);
    }
}
