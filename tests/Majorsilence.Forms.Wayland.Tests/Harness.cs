using Majorsilence.Forms.Backends;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Windowing;
using Majorsilence.Wayland.Windowing.Tests;
using Xunit;
using MF = Majorsilence.Forms;

// Application.OpenForms, the platform backend and the theme are process-wide.
[assembly: CollectionBehavior (DisableTestParallelization = true)]

namespace Majorsilence.Forms.Wayland.Tests
{
    // The Wayland backend against a fake compositor, installed as the process's Forms backend.
    internal sealed class Harness : IDisposable
    {
        private readonly List<MF.Form> _forms = new ();

        public Harness (FakeServer? server = null)
        {
            Server = server ?? new FakeServer ();
            Backend = new WaylandPlatformBackend (() => WindowSystem.Connect (WaylandConnection.ConnectToDescriptor (Server.ClientDescriptor)));
            Platform.Backend = Backend;
            Backend.Initialize ();
            Pump ();
        }

        public FakeServer Server { get; }

        public WaylandPlatformBackend Backend { get; }

        public void Pump ()
        {
            for (var i = 0; i < 3; i++) {
                Backend.System.Connection.Roundtrip ();
                Backend.DoEvents ();
            }
        }

        public T Show<T> (T form) where T : MF.Form
        {
            _forms.Add (form);
            form.Show ();
            Pump ();
            return form;
        }

        public uint Surface => Server.Object ("wl_surface");

        public void PointerEnter (uint surface, double x, double y)
        {
            Server.Send ("wl_pointer", "enter", Server.NextSerial (), surface, x, y);
            Server.Send ("wl_pointer", "frame");
            Pump ();
        }

        public void Press (uint button = 0x110)
        {
            Server.Send ("wl_pointer", "button", Server.NextSerial (), 0u, button, 1u);
            Pump ();
        }

        public void Release (uint button = 0x110)
        {
            Server.Send ("wl_pointer", "button", Server.NextSerial (), 0u, button, 0u);
            Pump ();
        }

        // The middle of a control, relative to the window's surface.
        public static (double X, double Y) Centre (MF.Control control)
        {
            var form = control.FindForm ()!;
            var centre = control.PointToScreen (new System.Drawing.Point (control.Width / 2, control.Height / 2));
            // Screen coordinates are device pixels; the surface's are logical.
            return ((centre.X - form.Location.X) / form.DesktopScaling, (centre.Y - form.Location.Y) / form.DesktopScaling);
        }

        public void Click (MF.Control control)
        {
            var (x, y) = Centre (control);
            PointerEnter (Surface, x, y);
            Press ();
            Release ();
        }

        public void FocusKeyboard (uint surface)
        {
            using (var keymap = TestKeymap.Create ("us"))
                Server.Send ("wl_keyboard", "keymap", 1u, keymap.Descriptor, (uint) keymap.Size);
            Server.Send ("wl_keyboard", "enter", Server.NextSerial (), surface, Array.Empty<byte> ());
            Pump ();
        }

        public void Type (uint code)
        {
            Server.Send ("wl_keyboard", "key", Server.NextSerial (), 0u, code, 1u);
            Server.Send ("wl_keyboard", "key", Server.NextSerial (), 0u, code, 0u);
            Pump ();
        }

        public void Dispose ()
        {
            foreach (var form in _forms)
                form.Dispose ();
            Pump ();
            Backend.Dispose ();
            Server.Dispose ();
        }
    }
}
