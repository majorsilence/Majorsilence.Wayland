using System.Globalization;
using Majorsilence.Forms;
using Majorsilence.Forms.Wayland;
using Majorsilence.Shell;
using Color = System.Drawing.Color;

const string Usage = "Usage: Majorsilence.Shell [--wallpaper IMAGE] [--color RRGGBB]";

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
    using var desktop = new Desktop (color, image, () => DesktopEntry.Load (DesktopEntry.Folders (), language), Desktop.StartProcess);
    desktop.Wallpaper.Show ();
    // The panel is the main form: the shell lasts as long as it does.
    Application.Run (desktop.Panel);
    return 0;
} catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException) {
    // An I/O error is the compositor going away, which is how a session ends.
    Console.Error.WriteLine ($"The shell stopped: {ex.Message}");
    return 1;
}
