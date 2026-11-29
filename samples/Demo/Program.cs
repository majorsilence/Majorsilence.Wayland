using Demo;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Windowing;

try {
    using var system = WindowSystem.Connect ();
    var app = new DemoApp (system);
    return args.Contains ("-smoke") ? app.Smoke () : app.Run ();
} catch (Exception ex) when (ex is IOException or WaylandProtocolException or TimeoutException or InvalidOperationException) {
    Console.Error.WriteLine ($"Demo failed: {ex.Message}");
    return 1;
}
