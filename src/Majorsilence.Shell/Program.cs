using System.Diagnostics;
using System.Globalization;
using Majorsilence.Forms;
using Majorsilence.Forms.Wayland;
using Majorsilence.Shell;
using Color = System.Drawing.Color;

const string Usage = "Usage: Majorsilence.Shell [--wallpaper IMAGE] [--color RRGGBB] | --lock";

if (args is ["--lock"])
    return Lock ();

string? image = null;
var color = Color.FromArgb (0x33, 0x41, 0x55);
for (var i = 0; i < args.Length; i += 2) {
    var value = i + 1 < args.Length ? args[i + 1] : null;
    if (args[i] == "--wallpaper" && value is not null && File.Exists (value)) {
        image = value;
    } else if (args[i] == "--color" && value is { Length: 6 } && int.TryParse (value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) {
        color = Color.FromArgb (unchecked((int) 0xff000000) | rgb);
    } else {
        Console.Error.WriteLine (Usage);
        return 1;
    }
}

try {
    WaylandApplication.Use ();
    var language = Environment.GetEnvironmentVariable ("LC_MESSAGES") ?? Environment.GetEnvironmentVariable ("LANG") ?? string.Empty;
    // The lock screen is a process of its own, so that it stands whatever becomes of the panel.
    Action? lockScreen = WaylandApplication.CanLock && Pam.IsAvailable && Environment.ProcessPath is { } self
        ? () => Process.Start (self, "--lock")?.Dispose ()
        : null;
    using var desktop = new Desktop (color, image, () => DesktopEntry.Load (DesktopEntry.Folders (), language), Desktop.StartProcess, lockScreen);
    desktop.Wallpaper.Show ();
    // The panel is the main form: the shell lasts as long as it does.
    Application.Run (desktop.Panel);
    return 0;
} catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException) {
    // An I/O error is the compositor going away, which is how a session ends.
    Console.Error.WriteLine ($"The shell stopped: {ex.Message}");
    return 1;
}

static int Lock ()
{
    // Better not locked than locked with no way to check the password.
    if (!Pam.IsAvailable) {
        Console.Error.WriteLine ("Not locking: PAM is not available to check the password.");
        return 1;
    }

    try {
        WaylandApplication.Use ();
        var (user, service) = (Environment.UserName, Pam.DefaultService);
        if (Locker.Run (password => Task.Run (() => Pam.Check (service, user, password))))
            return 0;

        Console.Error.WriteLine ("The screen was not locked: another lock program may be holding it.");
    } catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException) {
        Console.Error.WriteLine ($"The lock screen stopped: {ex.Message}");
    }

    return 1;
}
