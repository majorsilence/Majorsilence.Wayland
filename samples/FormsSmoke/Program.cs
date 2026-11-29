using Majorsilence.Forms;
using Majorsilence.Forms.Wayland;

var smoke = args.Contains ("-smoke");
var exitCode = smoke ? 1 : 0;

WaylandApplication.Use ();
using var form = new SmokeForm ();

if (smoke) {
    var ticks = 0;
    var timer = new Majorsilence.Forms.Timer { Interval = 250 };
    timer.Tick += (_, _) => {
        ticks++;
        if (ticks == 2) {
            form.ShowMenu ();
        } else if (ticks >= 4 && (form.Paints > 0 && form.MenuOpened || ticks > 40)) {
            if (form.Paints > 0 && form.MenuOpened) {
                Console.WriteLine ($"OK: form {form.ClientSize.Width}x{form.ClientSize.Height} at scale {form.Scaling}, {form.Paints} paints, menu opened.");
                exitCode = 0;
            } else {
                Console.Error.WriteLine ($"Failed: {form.Paints} paints, menu opened: {form.MenuOpened}.");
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
