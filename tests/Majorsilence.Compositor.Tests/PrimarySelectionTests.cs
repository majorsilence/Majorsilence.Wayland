using System.Diagnostics;
using System.Drawing;
using System.IO.Pipes;
using System.Text;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class PrimarySelectionTests : IDisposable
    {
        private readonly CompositorHost _host = new ();

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        // An application with a window and, on the same connection, a primary selection device.
        private sealed class Application
        {
            public WindowSystem System = null!;
            public Toplevel Window = null!;
            public ZwpPrimarySelectionDeviceManagerV1 Manager = null!;
            public ZwpPrimarySelectionDeviceV1 Device = null!;
            public ZwpPrimarySelectionOfferV1? Selection;
            public int Cancelled;
        }

        private Application Start ()
        {
            var application = new Application { System = _host.ConnectWindows () };
            var connection = application.System.Connection;
            var registry = connection.Display.GetRegistry ();
            var names = new Dictionary<string, uint> ();
            registry.Global += (name, iface, _) => names[iface] = name;
            connection.Roundtrip ();

            application.Manager = registry.Bind<ZwpPrimarySelectionDeviceManagerV1> (names["zwp_primary_selection_device_manager_v1"], 1);
            application.Device = application.Manager.GetDevice (registry.Bind<WlSeat> (names["wl_seat"], 1));
            application.Device.DataOffer += offer => offer.Offer += _ => { };
            application.Device.Selection += offer => application.Selection = offer;

            var window = application.Window = application.System.CreateToplevel ();
            window.Size = new Size (100, 80);
            window.Render += static frame => { };
            window.Show ();
            Until (application.System, () => window.HasFocus);
            return application;
        }

        private static void Until (WindowSystem system, Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                system.Loop.RunOnce (10);
            }
        }

        private static void Select (Application application, string text)
        {
            var source = application.Manager.CreateSource ();
            source.Offer ("text/plain");
            source.Cancelled += () => application.Cancelled++;
            source.Send += (_, fd) => {
                using var stream = new FileStream (new SafeFileHandle (fd, ownsHandle: true), FileAccess.Write);
                stream.Write (Encoding.UTF8.GetBytes (text));
            };
            application.Device.SetSelection (source, 0);
            application.System.Connection.Roundtrip ();
        }

        [Fact]
        public void WhatIsSelectedInOneApplicationCanBePastedInAnother ()
        {
            var first = Start ();
            Select (first, "selected");

            var second = Start ();
            Until (second.System, () => second.Selection is not null);

            Assert.Equal ("selected", Paste (second, from: first));
        }

        // Reading blocks until the other application has sent, so it needs this thread to run that one.
        private static string Paste (Application into, Application from)
        {
            using var pipe = new AnonymousPipeServerStream (PipeDirection.In);
            into.Selection!.Receive ("text/plain", (int) pipe.ClientSafePipeHandle.DangerousGetHandle ());
            into.System.Connection.Roundtrip ();
            pipe.DisposeLocalCopyOfClientHandle ();
            var text = Task.Run (() => new StreamReader (pipe).ReadToEnd ());
            Until (from.System, () => text.IsCompleted);
            return text.Result;
        }

        [Fact]
        public void OnlyTheApplicationBeingTypedIntoCanSetIt ()
        {
            var first = Start ();
            var second = Start ();

            Select (first, "from behind");

            Until (first.System, () => first.Cancelled == 1);
            second.System.Connection.Roundtrip ();
            Assert.Null (second.Selection);
        }
    }
}
