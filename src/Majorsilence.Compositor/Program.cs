using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Majorsilence.Compositor;
using Majorsilence.Compositor.Hardware;
using Majorsilence.Compositor.XWayland;
using Majorsilence.Shell;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Color = System.Drawing.Color;

const string usage = """
    Usage: Majorsilence.Compositor [--nested | --hardware | --direct] [--size WIDTHxHEIGHT] [--scale N] [--socket NAME]
                                   [--run COMMAND] [--screenshot FILE.png] [--mod super|alt] [--terminal COMMAND]
                                   [--no-gpu] [--no-effects] [--desktop | --no-desktop] [--wallpaper IMAGE] [--color RRGGBB]
                                   [--no-lock-on-suspend]
                                   [--input-method COMMAND]
                                   [--blank-after MINUTES] [--lock-after MINUTES]
                                   [--keyboard-layout NAMES] [--keyboard-variant NAMES] [--keyboard-options LIST]
                                   [--natural-scroll] [--no-tap] [--pointer-speed -1..1]
           Majorsilence.Compositor --desktop-only [--wallpaper IMAGE] [--color RRGGBB] | --lock [--hardware]
           Majorsilence.Compositor --files [FOLDER]

    --scale makes everything larger; it need not be whole, as in --scale 1.25.

    --no-effects draws windows square and flat, and nothing fades in.

    --input-method starts a program for composing text, such as for Chinese or Japanese. It sees what is
    typed (never on the lock screen), so there is none unless asked for. For IBus:
      --input-method "ibus-daemon --panel '/usr/libexec/ibus-ui-gtk3 --enable-wayland-im'"

    With none of the first three it draws only in memory. --nested shows it in a window on this desktop.
    --hardware takes over the monitor, keyboard and mouse: start it from a text console you are logged in on.
    Ctrl+Alt+F1 to F12 switch consoles and Ctrl+Alt+Backspace leaves it. --direct is the same without logind:
    it needs the rights to the devices, cannot switch consoles and is meant for test machines.

    The desktop (wallpaper, panel and application launcher) comes with --nested, --hardware and --direct;
    --no-desktop leaves it out and --desktop adds it in memory. --desktop-only shows it on the compositor
    already running, and --lock locks that compositor's screen.
    --files opens the file manager there, at your home folder unless told another.
    With --hardware the lock screen also offers to switch user and to shut the machine down.

    With --hardware the volume and brightness keys work, and the screen is locked before the machine sleeps
    unless --no-lock-on-suspend is given. Left alone, the screen goes dark after 5 minutes and locks after 10;
    --blank-after and --lock-after change that, and 0 is never. A video player can hold both off.

    The keyboard is the one the system was set up with (/etc/default/keyboard) unless --keyboard-layout
    names another, such as "de", or several, "us,de", with Super+Space between them. --keyboard-options takes
    XKB's, such as ctrl:nocaps. A tap on the touchpad clicks unless --no-tap is given, --natural-scroll moves
    the page with the fingers, and --pointer-speed goes from -1 to 1. These are for --hardware and --direct.

    Shortcuts, with Super held (Alt when nested, as the surrounding desktop keeps Super to itself). The first
    two lines and Tab can be changed in the desktop's settings:
      Enter  open a terminal          Q      close the window          F  maximize or restore
      H      minimize                 A      the launcher              ,  settings
      C      the calendar             L      lock the screen
      Tab    choose a window (Shift: the other way); Alt+Tab does the same
      W      show all workspaces, to choose one or drag windows between them
      1-9    show a workspace (Shift: send the window there)
      Print Screen (no modifier) saves a picture of the screen to Pictures/Screenshots; with Alt, of the window;
                                        with Shift, of a part you drag out
      T      lay out the workspace's windows side by side by themselves, or stop (Shift: let the window float)
      arrows snap the window to a half or quarter of the screen, or maximize it; among tiles they
             go to the next one (Shift: change places with it; Ctrl: make the window larger or smaller)
      drag with the left button to move a window, with the right one to resize it
    """;

var (width, height, scale) = (1280, 720, 1.0);
string? socket = null, screenshot = null, run = null, modifier = null, inputMethod = null;
var terminal = Environment.GetEnvironmentVariable ("TERMINAL") is { Length: > 0 } preferred ? preferred : null;
Color? color = null;
string? wallpaper = null;
bool? desktopWanted = null;
var desktopOnly = false;
var lockOnSuspend = true;
int? blankAfter = null, lockAfter = null;
var inputSettings = new InputSettings ();
var (nested, direct, logind, useGpu) = (false, false, false, true);
var effects = true;
NativeHeap.KeepSmall ();
if (args.Contains ("--help")) {
    Console.WriteLine (usage);
    return 0;
}

if (args is [DesktopSession.FilesArgument, ..] && args.Length <= 2)
    return DesktopSession.ShowFiles (args.ElementAtOrDefault (1)) ? 0 : 1;

if (args is ["--lock"] or ["--lock", "--hardware"])
    return DesktopSession.Lock (machine: args.Length > 1) ? 0 : 1;

for (var i = 0; i < args.Length; i += 2) {
    if (args[i] is "--desktop" or "--no-desktop") {
        desktopWanted = args[i] == "--desktop";
        i--;
        continue;
    }

    if (args[i] == "--no-lock-on-suspend") {
        lockOnSuspend = false;
        i--;
        continue;
    }

    if (args[i] == "--desktop-only") {
        desktopOnly = true;
        i--;
        continue;
    }

    if (args[i] is "--natural-scroll" or "--no-tap") {
        inputSettings = args[i] == "--no-tap" ? inputSettings with { Tap = false } : inputSettings with { NaturalScroll = true };
        i--;
        continue;
    }

    if (args[i] == "--no-effects") {
        effects = false;
        i--;
        continue;
    }

    if (args[i] == "--no-gpu") {
        useGpu = false;
        i--;
        continue;
    }

    if (args[i] == "--nested") {
        nested = true;
        i--;   // no value follows it
        continue;
    }

    if (args[i] == "--hardware") {
        logind = true;
        i--;
        continue;
    }

    if (args[i] == "--direct") {
        direct = true;
        i--;
        continue;
    }

    var value = i + 1 < args.Length ? args[i + 1] : null;
    var sides = value?.Split ('x');
    if (args[i] == "--size" && sides is { Length: 2 } && Number (sides[0], out width) && Number (sides[1], out height))
        continue;
    if (args[i] == "--scale" && value is not null && Scale (value, out scale))
        continue;
    if (args[i] is "--keyboard-layout" or "--keyboard-variant" or "--keyboard-options" && value is not null) {
        inputSettings = args[i] switch {
            "--keyboard-layout" => inputSettings with { Layout = value },
            "--keyboard-variant" => inputSettings with { Variant = value },
            _ => inputSettings with { Options = value }
        };
        continue;
    }

    if (args[i] == "--pointer-speed" && double.TryParse (value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var speed) && speed is >= -1 and <= 1) {
        inputSettings = inputSettings with { Speed = speed };
        continue;
    }

    if (args[i] == "--blank-after" && value is not null && Minutes (value, out var blank)) {
        blankAfter = blank;
        continue;
    }

    if (args[i] == "--lock-after" && value is not null && Minutes (value, out var locking)) {
        lockAfter = locking;
        continue;
    }

    if (args[i] == "--socket" && value is not null) {
        socket = value;
        continue;
    }

    if (args[i] == "--wallpaper" && value is not null && File.Exists (value)) {
        wallpaper = value;
        continue;
    }

    if (args[i] == "--color" && value is { Length: 6 } && int.TryParse (value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) {
        color = Color.FromArgb (unchecked((int) 0xff000000) | rgb);
        continue;
    }

    if (args[i] == "--screenshot" && value is not null) {
        screenshot = value;
        continue;
    }

    if (args[i] == "--run" && value is not null) {
        run = value;
        continue;
    }

    if (args[i] == "--input-method" && value is not null) {
        inputMethod = value;
        continue;
    }

    if (args[i] == "--mod" && value is "super" or "alt") {
        modifier = value;
        continue;
    }

    if (args[i] == "--terminal" && value is not null) {
        terminal = value;
        continue;
    }

    Console.Error.WriteLine (usage);
    return 2;
}

if ((nested ? 1 : 0) + (direct ? 1 : 0) + (logind ? 1 : 0) > 1) {
    Console.Error.WriteLine (usage);
    return 2;
}

// Another desktop's programs, where they are installed, do for what this one has none of.
var suite = Suites.Mine ().Use (Settings.Load (Settings.DefaultPath ()).Suite, DefaultApps.Mine ().FileManager);
terminal ??= Terminals.Find (suite, Terminals.OnPath);
// On another desktop that one has said all this already.
if (!nested && !desktopOnly)
    foreach (var (variable, told) in Suites.Variables (suite, Environment.GetEnvironmentVariable, File.Exists).ToArray ())
        Environment.SetEnvironmentVariable (variable, told);

if (desktopOnly) {
    try {
        var running = Environment.GetEnvironmentVariable ("WAYLAND_DISPLAY") is { Length: > 0 } name ? name : "wayland-0";
        DesktopSession.Run (running, color, wallpaper, terminal, ["--lock"]);
        return 0;
    } catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException) {
        // An I/O error is the compositor going away, which is how a session ends.
        Console.Error.WriteLine ($"The desktop stopped: {ex.Message}");
        return 1;
    }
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
    // Declared first, so that it is waited for after the compositor has gone.
    using var desktop = new DesktopThread ();
    // Connected before we listen, so that there is no mistaking ourselves for the outer compositor.
    using var outer = nested ? WindowSystem.Connect () : null;
    // On hardware the monitor decides the size.
    using var hardware = direct || logind
        ? new HardwareBackend (logind ? new LogindSession () : new DirectSession (), scale, useGpu, inputSettings)
        : null;
    // On hardware the backend has already seen to it.
    var gpu = useGpu && hardware is null ? EglGpu.TryCreate () : null;
    if (useGpu && hardware is null && gpu is null)
        Console.Error.WriteLine ("No usable GPU: applications will draw in software.");
    using var owned = hardware is null ? new Compositor (width, height, scale, gpu) : null;
    var compositor = hardware?.Compositor ?? owned!;
    compositor.Effects = effects;
    compositor.Server.HandlerFailed += (client, ex) => Console.Error.WriteLine ($"{client}: {ex}");
    if (inputMethod is not null)
        compositor.InputMethod.Allow ();
    if (socket is null)
        socket = compositor.Server.AddSocketAuto ();
    else
        compositor.Server.AddSocket (socket);
    Console.WriteLine ($"WAYLAND_DISPLAY={socket}");
    // For programs that speak only X11. Xwayland itself starts when the first of them connects.
    using var x = XServer.TryStart (compositor);
    if (hardware is not null) {
        Console.WriteLine ($"Showing on {hardware.Description}");
        hardware.QuitRequested += () => Volatile.Write (ref stopping, true);
    }

    compositor.Bindings.Modifier = (modifier ?? (nested ? "alt" : "super")) == "alt" ? KeyBindings.Alt : KeyBindings.Super;
    // Left to run: whatever it starts belongs to the person, not to us.
    compositor.Bindings.OpenTerminal = () => {
        try {
            Start (terminal, socket, x?.Display)?.Dispose ();
        } catch (System.ComponentModel.Win32Exception ex) {
            Console.Error.WriteLine ($"Could not start the terminal: {ex.Message}");
        }
    };

    // In a window on another desktop, that desktop takes the pictures.
    if (!nested) {
        var home = Environment.GetFolderPath (Environment.SpecialFolder.UserProfile);
        var directories = Path.Combine (home, ".config", "user-dirs.dirs");
        var folder = Screenshots.Folder (home, File.Exists (directories) ? File.ReadAllLines (directories) : []);
        void Keep (SKBitmap picture)
            => Screenshots.Save (picture, folder, DateTime.Now).ContinueWith (saved => {
                if (saved.Result is { } path)
                    Screenshots.Announce (path);
            }, TaskScheduler.Default);
        compositor.Bindings.Screenshot = window => {
            if (compositor.Snapshot (window) is { } picture)
                Keep (picture);
        };
        compositor.Bindings.AreaScreenshot = () => compositor.SelectArea (Keep);
    }

    // For the screen reader, which can hear the keyboard only through us. On another desktop it is that one's.
    using var reader = nested ? null : KeyMonitorService.TryStart (Environment.GetEnvironmentVariable ("DBUS_SESSION_BUS_ADDRESS"), compositor.KeyMonitor);

    compositor.Quit = () => {
        Volatile.Write (ref stopping, true);
        loop?.Stop ();
    };
    compositor.LogOutHeld += () => Screenshots.Notify ("Some applications are still open", "Log out again to close them anyway.");

    // This program again, as the lock screen.
    if (hardware is not null && Environment.ProcessPath is { } self)
        hardware.LockWith (() => {
            var start = new ProcessStartInfo (self) { ArgumentList = { "--lock", "--hardware" } };
            start.Environment["WAYLAND_DISPLAY"] = socket;
            try {
                Process.Start (start)?.Dispose ();
            } catch (System.ComponentModel.Win32Exception ex) {
                Console.Error.WriteLine ($"Could not start the lock screen: {ex.Message}");
            }
        }, lockOnSuspend);

    // On another desktop, being left alone is that desktop's business, unless asked for.
    var alone = hardware is not null;
    var (blankAt, lockAt) = (blankAfter ?? (alone ? 5 : 0), lockAfter ?? (alone ? 10 : 0));
    compositor.SetIdle (TimeSpan.FromMinutes (blankAt), TimeSpan.FromMinutes (lockAt));
    // What the desktop's settings can change: only of a machine that is ours.
    if (hardware is not null) {
        // A laptop left on its battery sleeps; one that is plugged in waits to be asked.
        var battery = Battery.Measure () is not null;
        var (unplugged, plugged) = (battery ? 20 : 0, 0);
        bool Draining () => Battery.Measure () is { Draining: true };
        compositor.SuspendWhenIdle = hardware.Suspend;
        var state = Environment.GetEnvironmentVariable ("XDG_STATE_HOME") is { Length: > 0 } kept ? kept
            : Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".local", "state");
        compositor.Memory = new WindowMemory (Path.Combine (state, "majorsilence", "windows"));
        compositor.SetSuspend (TimeSpan.FromMinutes (unplugged), TimeSpan.FromMinutes (plugged), Draining);
        compositor.Machine = hardware.Machine with {
            BlankAfter = blankAt, LockAfter = lockAt, SuspendOnBattery = battery ? unplugged : null, SuspendPluggedIn = plugged
        };
        var (blank, locking) = (blankAt, lockAt);
        compositor.Configure = wanted => {
            hardware.Apply (wanted);
            // Only when changed, as setting it counts as somebody being there.
            if ((wanted.BlankAfter, wanted.LockAfter) != (blank, locking)) {
                (blank, locking) = (wanted.BlankAfter ?? blank, wanted.LockAfter ?? locking);
                compositor.SetIdle (TimeSpan.FromMinutes (blank), TimeSpan.FromMinutes (locking));
            }

            if ((wanted.SuspendOnBattery ?? unplugged, wanted.SuspendPluggedIn ?? plugged) != (unplugged, plugged)) {
                (unplugged, plugged) = (wanted.SuspendOnBattery ?? unplugged, wanted.SuspendPluggedIn ?? plugged);
                compositor.SetSuspend (TimeSpan.FromMinutes (unplugged), TimeSpan.FromMinutes (plugged), Draining);
            }
        };
    }

    var withDesktop = desktopWanted ?? (nested || direct || logind);
    using var panel = withDesktop ? new PanelLink (compositor) : null;
    if (withDesktop) {
        compositor.Wallpaper = new Wallpaper (color, wallpaper);
        var chosen = string.Empty;
        compositor.ChooseWallpaper = path => {
            // Only when changed, as making it again reads the file again.
            if (path == chosen)
                return;

            chosen = path;
            compositor.Wallpaper = path.Length > 0 && File.Exists (path)
                ? new Wallpaper (color, path, fill: true) : new Wallpaper (color, wallpaper);
        };
        // Restarting and the like belong to whoever has the machine, not to a window on another desktop.
        desktop.Start (socket, terminal, panel, power: hardware is not null, x?.Display);
    }

    using var composer = inputMethod is null ? null : Start (inputMethod, socket, x?.Display);
    using var program = run is null ? null : Start (run, socket, x?.Display);

    // By now the desktop is up, and its fonts and icons have been read.
    using var settled = compositor.Server.CreateTimer (NativeHeap.Trim);
    settled.Start (TimeSpan.FromSeconds (4));

    if (outer is null) {
        while (!Volatile.Read (ref stopping))
            compositor.Dispatch (100);
    } else {
        using var window = new NestedWindow (compositor, outer);
        loop = outer.Loop;
        if (!Volatile.Read (ref stopping))
            loop.Run ();
    }

    if (screenshot is not null) {
        using var file = File.Create (screenshot);
        compositor.Picture.Encode (file, SKEncodedImageFormat.Png, 100);
    }

    desktop.Closing ();
    // Unlike what --run starts, the input method is ours: it has nothing to do once we have gone.
    if (composer is { HasExited: false })
        composer.Kill (entireProcessTree: true);
    return 0;
} catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or WaylandProtocolException) {
    Console.Error.WriteLine ($"The compositor failed: {ex.Message}");
    return 1;
}

static bool Number (string text, out int number)
    => int.TryParse (text, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number is > 0 and <= 8192;

// A day at most; 0 for never.
static bool Minutes (string text, out int minutes)
    => int.TryParse (text, NumberStyles.None, CultureInfo.InvariantCulture, out minutes) && minutes <= 1440;

// From 1 to 4, in the 120ths the protocol counts in.
static bool Scale (string text, out double scale)
{
    var parsed = double.TryParse (text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out scale) && scale is >= 1 and <= 4;
    scale = Math.Round (scale * 120) / 120;
    return parsed;
}

// A first application, so that there is something to use on a screen with nothing else on it.
static Process? Start (string command, string socket, string? x)
{
    var start = new ProcessStartInfo ("/bin/sh") { ArgumentList = { "-c", command } };
    start.Environment["WAYLAND_DISPLAY"] = socket;
    // Our X server's, never that of a desktop this one is running on.
    if (x is null)
        start.Environment.Remove ("DISPLAY");
    else
        start.Environment["DISPLAY"] = x;
    return Process.Start (start);
}
