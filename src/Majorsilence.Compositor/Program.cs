using System.Globalization;
using System.Runtime.InteropServices;
using Majorsilence.Compositor;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;

const string usage = "Usage: Majorsilence.Compositor [--nested] [--size WIDTHxHEIGHT] [--scale N] [--socket NAME] [--screenshot FILE.png]";

var (width, height, scale) = (1280, 720, 1);
string? socket = null, screenshot = null;
var nested = false;
for (var i = 0; i < args.Length; i += 2) {
    if (args[i] == "--nested") {
        nested = true;
        i--;   // no value follows it
        continue;
    }

    var value = i + 1 < args.Length ? args[i + 1] : null;
    var sides = value?.Split ('x');
    if (args[i] == "--size" && sides is { Length: 2 } && Number (sides[0], out width) && Number (sides[1], out height))
        continue;
    if (args[i] == "--scale" && value is not null && Number (value, out scale))
        continue;
    if (args[i] == "--socket" && value is not null) {
        socket = value;
        continue;
    }

    if (args[i] == "--screenshot" && value is not null) {
        screenshot = value;
        continue;
    }

    Console.Error.WriteLine (usage);
    return 2;
}

var stopping = false;
EventLoop? loop = null;
void Stop (PosixSignalContext context)
{
    context.Cancel = true;
    Volatile.Write (ref stopping, true);
    loop?.Stop ();
}

using var interrupted = PosixSignalRegistration.Create (PosixSignal.SIGINT, Stop);
using var terminated = PosixSignalRegistration.Create (PosixSignal.SIGTERM, Stop);

try {
    // Connected before we listen, so that there is no mistaking ourselves for the desktop.
    using var desktop = nested ? WindowSystem.Connect () : null;
    using var compositor = new Compositor (width, height, scale);
    compositor.Server.HandlerFailed += (client, ex) => Console.Error.WriteLine ($"{client}: {ex}");
    if (socket is null)
        socket = compositor.Server.AddSocketAuto ();
    else
        compositor.Server.AddSocket (socket);
    Console.WriteLine ($"WAYLAND_DISPLAY={socket}");

    if (desktop is null) {
        while (!Volatile.Read (ref stopping))
            compositor.Dispatch (100);
    } else {
        using var window = new NestedWindow (compositor, desktop);
        loop = desktop.Loop;
        if (!Volatile.Read (ref stopping))
            loop.Run ();
    }

    if (screenshot is not null) {
        using var file = File.Create (screenshot);
        compositor.Picture.Encode (file, SKEncodedImageFormat.Png, 100);
    }

    return 0;
} catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or WaylandProtocolException) {
    Console.Error.WriteLine ($"The compositor failed: {ex.Message}");
    return 1;
}

static bool Number (string text, out int number)
    => int.TryParse (text, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number is > 0 and <= 8192;
