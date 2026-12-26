using System.Globalization;

namespace Majorsilence.Shell
{
    /// <summary>The machine's battery, in words for the panel.</summary>
    internal static class Battery
    {
        /// <summary>Such as "Battery 80%" or "Charging 80%"; null on a machine without one.</summary>
        public static string? Describe (string folder = "/sys/class/power_supply")
        {
            try {
                if (!Directory.Exists (folder))
                    return null;

                var (total, count, charging) = (0, 0, false);
                foreach (var supply in Directory.EnumerateDirectories (folder)) {
                    // A mouse or headset has a battery too, and says that it is a device's.
                    if (Read (supply, "type") != "Battery" || Read (supply, "scope") == "Device"
                        || !int.TryParse (Read (supply, "capacity"), NumberStyles.None, CultureInfo.InvariantCulture, out var capacity))
                        continue;

                    total += Math.Min (capacity, 100);
                    count++;
                    charging |= Read (supply, "status") == "Charging";
                }

                return count == 0 ? null
                    : string.Create (CultureInfo.CurrentCulture, $"{(charging ? "Charging" : "Battery")} {total / count}%");
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return null;
            }
        }

        private static string Read (string supply, string name)
        {
            var path = Path.Combine (supply, name);
            return File.Exists (path) ? File.ReadAllText (path).Trim () : string.Empty;
        }
    }
}
