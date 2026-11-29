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

    // A modal dialog over the form, which the compositor is told about and would object to if told wrongly.
    // Not "using": this block ends before the loop that shows it. Closing a form disposes it.
    var modal = new Form { Text = "Modal", Size = new System.Drawing.Size (240, 120) };
    Task<DialogResult>? shown = null;

    var ticks = 0;
    var timer = new Majorsilence.Forms.Timer { Interval = 250 };
    timer.Tick += (_, _) => {
        ticks++;
        if (ticks == 2) {
            form.ShowMenu ();
        } else if (ticks == 3 && dialogs) {
            dialog = openFile.ShowDialogAsync (form);
        } else if (ticks >= 4 && shown is null && dialog is not { IsCompleted: false }) {
            shown = modal.ShowDialogAsync (form);
        } else if (ticks >= 6 && shown is { IsCompleted: false }) {
            modal.Activate ();
            modal.Close ();
        } else if (ticks >= 8 && (form.Paints > 0 && form.MenuOpened && shown is { IsCompleted: true } || ticks > 40)) {
            var asked = !dialogs || dialog is { IsCompletedSuccessfully: true }
                && warnings.ToString ().Contains ("org.freedesktop.DBus.Error.ServiceUnknown", StringComparison.Ordinal);
            if (form.Paints > 0 && form.MenuOpened && asked && shown is { IsCompletedSuccessfully: true }) {
                Console.WriteLine ($"OK: form {form.ClientSize.Width}x{form.ClientSize.Height} at scale {form.Scaling}, {form.Paints} paints, menu opened, modal dialog closed{(dialogs ? ", portal asked" : "")}.");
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
