using Majorsilence.Wayland;
using Spike;

var smoke = args.Contains ("-smoke");

try {
    using var window = new SpikeWindow ();
    return window.Run (smoke);
} catch (Exception ex) when (ex is IOException or WaylandProtocolException or TimeoutException or InvalidOperationException) {
    Console.Error.WriteLine ($"Spike failed: {ex.Message}");
    return 1;
}
