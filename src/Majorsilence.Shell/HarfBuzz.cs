using System.Runtime.InteropServices;

namespace Majorsilence.Shell
{
    /// <summary>
    /// Keeps the HarfBuzz that shapes the desktop's text apart from the system's. <c>libHarfBuzzSharp</c> calls
    /// its own functions by name, so with the system's <c>libharfbuzz</c> already in the process, as on real
    /// hardware it can be, those calls land in the other one and it crashes.
    /// </summary>
    internal static partial class HarfBuzz
    {
        private const int Now = 0x2, DeepBind = 0x8;

        /// <summary>Loads it so that it finds itself first. Call before any text is drawn.</summary>
        public static void BindToItself ()
        {
            const string name = "libHarfBuzzSharp.so";
            // Beside a published program; under runtimes when run from a build.
            foreach (var folder in new[] { string.Empty, $"runtimes/{RuntimeInformation.RuntimeIdentifier}/native" }) {
                var path = Path.Combine (AppContext.BaseDirectory, folder, name);
                if (File.Exists (path) && Open (path, Now | DeepBind) != 0)
                    return;
            }
        }

        [LibraryImport ("libc.so.6", EntryPoint = "dlopen", StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint Open (string file, int mode);
    }
}
