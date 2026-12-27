using System.Globalization;

namespace Majorsilence.Compositor.Hardware
{
    /// <summary>The built-in screen's light, as the kernel shows it.</summary>
    internal sealed class Backlight (string folder = "/sys/class/backlight")
    {
        private const int Steps = 20;

        /// <summary>
        /// The device to set, and what to set it to, for a step brighter (1) or dimmer (-1); null if there is no
        /// light to set. Never all the way off, which would leave a screen nobody can read their way back from.
        /// </summary>
        public (string Device, uint Value, int Percent)? Step (int direction)
        {
            try {
                if (!Directory.Exists (folder))
                    return null;

                // The order the kernel's documentation gives, where a machine offers more than one.
                var device = Directory.EnumerateDirectories (folder)
                    .OrderBy (d => Read (d, "type") switch { "firmware" => 0, "platform" => 1, _ => 2 })
                    .ThenBy (d => d, StringComparer.Ordinal)
                    .FirstOrDefault ();
                if (device is null || !Number (device, "max_brightness", out var most) || !Number (device, "brightness", out var now) || most == 0)
                    return null;

                var step = Math.Max (1, most / Steps);
                var next = Math.Clamp (now + direction * step, 1, most);
                return (Path.GetFileName (device), (uint) next, (int) Math.Round (next * 100.0 / most));
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return null;
            }
        }

        private static string Read (string device, string name)
        {
            var path = Path.Combine (device, name);
            return File.Exists (path) ? File.ReadAllText (path).Trim () : string.Empty;
        }

        private static bool Number (string device, string name, out long number)
            => long.TryParse (Read (device, name), NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }
}
