using System.Diagnostics;
using Majorsilence.Forms;
using Majorsilence.Forms.Wayland;

var smoke = args.Contains ("-smoke");
var exitCode = smoke ? 1 : 0;

WaylandApplication.Use ();
using var form = new SmokeForm ();

if (smoke) {
    // build/smoke.sh sets this where the message bus is a private one with no portal on it, so that asking for a
    // file dialog shows nothing. The bus must still understand the request well enough to say so.
    var dialogs = Environment.GetEnvironmentVariable ("MAJORSILENCE_SMOKE_DIALOG") == "1";
    var warnings = new StringWriter ();
    Trace.Listeners.Add (new TextWriterTraceListener (warnings));
    Task<DialogResult>? dialog = null;
    using var openFile = new OpenFileDialog { Filter = "Text|*.txt" };

    var ticks = 0;
    var timer = new Majorsilence.Forms.Timer { Interval = 250 };
    timer.Tick += (_, _) => {
        ticks++;
        if (ticks == 2) {
            form.ShowMenu ();
        } else if (ticks == 3 && dialogs) {
            dialog = openFile.ShowDialogAsync (form);
        } else if (ticks >= 4 && (form.Paints > 0 && form.MenuOpened && dialog is not { IsCompleted: false } || ticks > 40)) {
            var asked = !dialogs || dialog is { IsCompletedSuccessfully: true }
                && warnings.ToString ().Contains ("org.freedesktop.DBus.Error.ServiceUnknown", StringComparison.Ordinal);
            if (form.Paints > 0 && form.MenuOpened && asked) {
                Console.WriteLine ($"OK: form {form.ClientSize.Width}x{form.ClientSize.Height} at scale {form.Scaling}, {form.Paints} paints, menu opened{(dialogs ? ", portal asked" : "")}.");
                exitCode = 0;
            } else {
                Console.Error.WriteLine ($"Failed: {form.Paints} paints, menu opened: {form.MenuOpened}, portal asked: {asked}. {warnings}");
            }

            timer.Stop ();
            Application.Exit ();
        }
    };
    timer.Start ();
}

// "-menu" leaves the drop-down open, for looking at.
if (args.Contains ("-menu"))
    form.Shown += (_, _) => {
        var open = new Majorsilence.Forms.Timer { Interval = 500 };
        open.Tick += (_, _) => {
            open.Stop ();
            form.ShowMenu ();
        };
        open.Start ();
    };

Application.Run (form);
return exitCode;
