using Majorsilence.Wayland.Windowing.Input;
using Xunit;

namespace Majorsilence.Wayland.Windowing.Tests
{
    internal sealed class Harness : IDisposable
    {
        public Harness (FakeServer? server = null)
        {
            Server = server ?? new FakeServer ();
            System = WindowSystem.Connect (WaylandConnection.ConnectToDescriptor (Server.ClientDescriptor));
            Pump ();
        }

        public FakeServer Server { get; }

        public WindowSystem System { get; }

        // Two turns: the first handles what the server sent and draws, the second collects the answers.
        public void Pump ()
        {
            for (var i = 0; i < 2; i++) {
                System.Connection.Roundtrip ();
                System.Loop.RunOnce (0);
            }

            System.Connection.Roundtrip ();
        }

        // Runs the loop for real, for things that depend on time.
        public void PumpUntil (Func<bool> condition)
        {
            var deadline = Environment.TickCount64 + 3000;
            while (!condition ()) {
                Assert.True (Environment.TickCount64 < deadline, "Condition not met in time.");
                System.Loop.RunOnce (10);
            }
        }

        public Toplevel Show (DecorationMode decorations = DecorationMode.None)
        {
            var window = System.CreateToplevel ();
            window.Decorations = decorations;
            window.Show ();
            Pump ();
            return window;
        }

        public uint SurfaceId => Server.Object ("wl_surface");

        public void PointerEnter (double x, double y, uint? surface = null)
        {
            Server.Send ("wl_pointer", "enter", Server.NextSerial (), surface ?? SurfaceId, x, y);
            Server.Send ("wl_pointer", "frame");
            Pump ();
        }

        public uint Click (uint button = (uint) PointerButtonCode.Left)
        {
            var serial = Server.NextSerial ();
            Server.Send ("wl_pointer", "button", serial, 0u, button, 1u);
            Server.Send ("wl_pointer", "button", Server.NextSerial (), 0u, button, 0u);
            Pump ();
            return serial;
        }

        public void FocusKeyboard (string layout = "us", string variant = "")
        {
            using (var keymap = TestKeymap.Create (layout, variant))
                Server.Send ("wl_keyboard", "keymap", 1u, keymap.Descriptor, (uint) keymap.Size);
            Server.Send ("wl_keyboard", "enter", Server.NextSerial (), SurfaceId, Array.Empty<byte> ());
            Pump ();
        }

        public void Key (uint code, bool pressed)
        {
            Server.Send ("wl_keyboard", "key", Server.NextSerial (), 0u, code, pressed ? 1u : 0u);
            Pump ();
        }

        public void Dispose ()
        {
            System.Dispose ();
            Server.Dispose ();
        }
    }
}
