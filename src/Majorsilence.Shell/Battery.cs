using System.Globalization;

namespace Majorsilence.Shell
{
    /// <summary>The machine's battery, in words for the panel.</summary>
    internal static class Battery
    {
        /// <summary>
        /// Such as "On battery 80%", "Charging 80%" or, plugged in but not taking any, "Plugged in 96%"; null on
        /// a machine without one.
        /// </summary>
        public static string? Describe (string folder = "/sys/class/power_supply")
            => Look (folder) is { } found
                ? string.Create (CultureInfo.CurrentCulture, $"{found.State} {found.Percent}%") : null;

        /// <summary>Whether it is running down, and how full it is; null on a machine without one.</summary>
        public static (bool Draining, int Percent)? Measure (string folder = "/sys/class/power_supply")
            => Look (folder) is { } found ? (found.State == Draining, found.Percent) : null;

        private const string Draining = "On battery";

        private static (string State, int Percent)? Look (string folder)
        {
            try {
                if (!Directory.Exists (folder))
                    return null;

                var (total, count, charging, draining, held, mains) = (0, 0, false, false, false, false);
                foreach (var supply in Directory.EnumerateDirectories (folder)) {
                    mains |= Read (supply, "type") == "Mains" && Read (supply, "online") == "1";
                    // A mouse or headset has a battery too, and says that it is a device's.
                    if (Read (supply, "type") != "Battery" || Read (supply, "scope") == "Device"
                        || !int.TryParse (Read (supply, "capacity"), NumberStyles.None, CultureInfo.InvariantCulture, out var capacity))
                        continue;

                    total += Math.Min (capacity, 100);
                    count++;
                    var status = Read (supply, "status");
                    charging |= status == "Charging";
                    draining |= status == "Discharging";
                    held |= status is "Full" or "Not charging";
                }

                // A charger too weak to keep up leaves it draining, which is what matters.
                var state = charging ? "Charging" : draining ? Draining : held || mains ? "Plugged in" : "Battery";

                return count == 0 ? null : (state, total / count);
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
