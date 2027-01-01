using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Windowing;

// Measures a published compositor from outside, as its clients and the system see it:
//
//   dotnet run --project samples/Benchmark -c Release -- path/to/Majorsilence.Compositor
//
// Each measurement has a compositor of its own, without a screen, in a runtime folder, home and session bus of its
// own, so that it neither sees nor disturbs the desktop it is run on. It prints a Markdown table.
if (args.Length != 1 || !File.Exists (args[0])) {
    Console.Error.WriteLine ("Usage: Benchmark PATH-TO-Majorsilence.Compositor");
    return 2;
}

const int starts = 15, settle = 3000, idle = 15000, busy = 5000;
var program = Path.GetFullPath (args[0]);
Console.WriteLine ("| Measurement | Result |");
Console.WriteLine ("|---|---|");
Row ("Size of the program", $"{new FileInfo (program).Length / 1e6:0.0} MB");

foreach (var desktop in (bool[]) [false, true]) {
    var times = new List<double> ();
    for (var i = 0; i < starts; i++) {
        using var session = new Session (program, desktop);
        times.Add (desktop ? session.UntilPanel () : session.UntilAnswering ());
    }

    Row (desktop ? "Start, until the panel is up" : "Start, until it answers a client, without the desktop", Middle (times, "ms"));
}

foreach (var desktop in (bool[]) [false, true]) {
    using var session = new Session (program, desktop);
    _ = desktop ? session.UntilPanel () : session.UntilAnswering ();
    Thread.Sleep (settle);
    var what = desktop ? "with the desktop" : "without the desktop";
    Row ($"Memory at rest, {what}", session.Memory ());
    var (cpu, clock) = (session.Processor (), Stopwatch.StartNew ());
    Thread.Sleep (idle);
    Row ($"Processor at rest, {what}", $"{(session.Processor () - cpu) / clock.Elapsed.TotalMilliseconds * 100:0.00}% of one core");
}

using (var session = new Session (program, desktop: true)) {
    session.UntilPanel ();
    using var system = session.Connect ();
    Row ("A question and its answer (round trip)", Middle (Enumerable.Range (0, 2000).Select (_ => {
        var clock = Stopwatch.StartNew ();
        system.Connection.Roundtrip ();
        return clock.Elapsed.TotalMilliseconds * 1000;
    }), "µs"));

    var windows = new List<Toplevel> ();
    Row ("Opening a window, until it has the keyboard", Middle (Enumerable.Range (0, 20).Select (_ => {
        var clock = Stopwatch.StartNew ();
        windows.Add (Open (system, new Size (640, 480)));
        return clock.Elapsed.TotalMilliseconds;
    }).ToList (), "ms"));
    Thread.Sleep (1000);
    Row ("Memory with 20 windows of 640×480 open", session.Memory ());
}

foreach (var (name, size) in new[] { ("a window of 1920×1000", new Size (1920, 1000)), ("a window of 320×240", new Size (320, 240)) }) {
    using var session = new Session (program, desktop: true);
    session.UntilPanel ();
    using var system = session.Connect ();
    using var window = Open (system, size);
    var frames = 0;
    window.Render += _ => {
        frames++;
        window.Invalidate ();
    };
    window.Invalidate ();
    Run (system, 1000);
    frames = 0;
    var (cpu, clock) = (session.Processor (), Stopwatch.StartNew ());
    Run (system, busy);
    var (used, took) = (session.Processor () - cpu, clock.Elapsed.TotalMilliseconds);
    Row ($"Drawing {name} without pause", $"{frames * 1000 / took:0} frames a second, {used / frames:0.0} ms of processor time each");
}

return 0;

static void Row (string what, string result) => Console.WriteLine ($"| {what} | {result} |");

static void Run (WindowSystem system, int milliseconds)
{
    var clock = Stopwatch.StartNew ();
    while (clock.ElapsedMilliseconds < milliseconds)
        system.Loop.RunOnce (5);
}

// The middle one, and how far the rest lie apart but for the tenth at either end.
static string Middle (IEnumerable<double> measured, string unit)
{
    var sorted = measured.Order ().ToArray ();
    var (low, middle, high) = (sorted[sorted.Length / 10], sorted[sorted.Length / 2], sorted[sorted.Length - 1 - sorted.Length / 10]);
    return $"{middle:0.#} {unit} ({low:0.#} to {high:0.#})";
}

static Toplevel Open (WindowSystem system, Size size)
{
    var window = system.CreateToplevel ();
    window.Size = size;
    window.Render += Paint;
    window.Show ();
    while (!window.HasFocus)
        system.Loop.RunOnce (1);
    return window;
}

// Another colour each time, so that there is always something new to show.
static unsafe void Paint (Frame frame)
{
    var color = 0xff000000 | (uint) Environment.TickCount * 2654435761u >> 8;
    for (var y = 0; y < frame.Height; y++)
        new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill (color);
}

/// <summary>A compositor of our own, shut away from the one that may be running.</summary>
internal sealed class Session : IDisposable
{
    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory ("wl-benchmark");
    private readonly Process _bus;
    private readonly Process _compositor;
    private readonly Stopwatch _clock;
    private readonly string _socket;

    public Session (string program, bool desktop)
    {
        _bus = Start ("dbus-daemon", null, "--session", "--nofork", "--nopidfile", "--print-address");
        var address = _bus.StandardOutput.ReadLine ();
        _socket = Path.Combine (_home.FullName, "benchmark");
        _clock = Stopwatch.StartNew ();
        _compositor = Start (program, address, "--size", "1920x1080", "--socket", "benchmark", "--no-gpu", desktop ? "--desktop" : "--no-desktop");
        // Read, so that it never waits for us.
        _compositor.BeginOutputReadLine ();
    }

    private Process Start (string program, string? bus, params string[] arguments)
    {
        var start = new ProcessStartInfo (program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var name in (string[]) ["WAYLAND_DISPLAY", "WAYLAND_SOCKET", "DISPLAY", "XDG_CONFIG_HOME", "XDG_STATE_HOME", "XDG_CACHE_HOME", "XDG_DATA_HOME", "DBUS_SESSION_BUS_ADDRESS"])
            start.Environment.Remove (name);
        (start.Environment["XDG_RUNTIME_DIR"], start.Environment["HOME"]) = (_home.FullName, _home.FullName);
        if (bus is not null)
            start.Environment["DBUS_SESSION_BUS_ADDRESS"] = bus;
        var process = Process.Start (start)!;
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginErrorReadLine ();
        return process;
    }

    public WindowSystem Connect ()
    {
        while (true) {
            if (_compositor.HasExited)
                throw new InvalidOperationException ("The compositor has stopped.");
            try {
                if (File.Exists (_socket))
                    return WindowSystem.Connect (WaylandConnection.Connect (_socket));
            } catch (Exception ex) when (ex is IOException or InvalidOperationException) {
                // There, but not listened to yet.
            }

            Thread.Sleep (1);
        }
    }

    public double UntilAnswering ()
    {
        using var system = Connect ();
        system.Connection.Roundtrip ();
        return _clock.Elapsed.TotalMilliseconds;
    }

    /// <summary>Until a maximized window is given less than the whole screen, as the panel has taken its part.</summary>
    public double UntilPanel ()
    {
        using var system = Connect ();
        using var window = system.CreateToplevel ();
        window.Decorations = DecorationMode.None;
        window.Maximize ();
        window.Show ();
        while (!window.IsConfigured || window.Size.Height is >= 1080 or < 900) {
            if (_clock.ElapsedMilliseconds > 20000)
                throw new InvalidOperationException ("The panel has not come up.");
            system.Loop.RunOnce (1);
        }

        return _clock.Elapsed.TotalMilliseconds;
    }

    /// <summary>Its own, and with its part of what it shares with other programs.</summary>
    public string Memory ()
    {
        var lines = File.ReadAllLines ($"/proc/{_compositor.Id}/smaps_rollup");
        double Of (string name) => double.Parse (lines.First (l => l.StartsWith (name + ":", StringComparison.Ordinal))[(name.Length + 1)..^2], CultureInfo.InvariantCulture) / 1024;
        return $"{Of ("Pss"):0} MB, of which {Of ("Private_Dirty") + Of ("Private_Clean"):0} MB its own";
    }

    /// <summary>What all its threads have had of the processors, in milliseconds.</summary>
    public double Processor ()
        => Directory.GetDirectories ($"/proc/{_compositor.Id}/task")
            .Sum (t => double.Parse (File.ReadAllText (Path.Combine (t, "schedstat")).Split (' ')[0], CultureInfo.InvariantCulture)) / 1e6;

    public void Dispose ()
    {
        foreach (var process in (Process[]) [_compositor, _bus]) {
            if (!process.HasExited)
                process.Kill (entireProcessTree: true);
            process.WaitForExit ();
            process.Dispose ();
        }

        _home.Delete (recursive: true);
    }
}
