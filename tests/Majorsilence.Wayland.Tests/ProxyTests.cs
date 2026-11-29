using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Tests.Wire;
using Xunit;

namespace Majorsilence.Wayland.Tests
{
    public class ProxyTests
    {
        [Fact]
        public void Requests_encode_every_argument_type ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();

            widget.SetValues (-2, 1.5, "ab", null, [9, 8, 7, 6, 5], MswtWidgetMode.Mode90, WlOutputTransform.Flipped);

            var expected = new WaylandMessageWriter ().Begin (widget.Id, 1)
                .Int (-2).Int (384).String ("ab").UInt (0).Array ([9, 8, 7, 6, 5]).UInt (0x5a).Int (4).Complete ();
            Assert.Equal (expected.ToArray (), Assert.Single (fake.Requests ()));
        }

        [Fact]
        public void Bind_sends_the_interface_name_version_and_new_id ()
        {
            using var fake = new FakeCompositor ();
            var registry = fake.Client.Display.GetRegistry ();
            fake.Requests ();

            var compositor = registry.Bind<WlCompositor> (7, 4);

            var expected = new WaylandMessageWriter ().Begin (registry.Id, 0)
                .UInt (7).String ("wl_compositor").UInt (4).UInt (compositor.Id).Complete ();
            Assert.Equal (expected.ToArray (), Assert.Single (fake.Requests ()));
            Assert.Equal (4u, compositor.Version);
        }

        [Fact]
        public void New_objects_inherit_their_parent_version ()
        {
            using var fake = new FakeCompositor ();

            Assert.Equal (2u, fake.CreateWidget (version: 2).Version);
        }

        [Fact]
        public void A_request_newer_than_the_object_is_refused ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget (version: 2);

            Assert.Throws<InvalidOperationException> (widget.Newer);
            Assert.Empty (fake.Requests ());
        }

        [Fact]
        public void A_destroyed_object_refuses_requests_but_can_be_destroyed_again ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();

            widget.Destroy ();
            widget.Destroy ();

            Assert.Single (fake.Requests ());
            Assert.Throws<ObjectDisposedException> (widget.Newer);
        }

        [Fact]
        public void An_object_from_another_connection_is_refused ()
        {
            using var fake = new FakeCompositor ();
            using var other = new FakeCompositor ();
            var surface = other.Client.Display.GetRegistry ().Bind<WlCompositor> (1, 4).CreateSurface ();

            Assert.Throws<ArgumentException> (() => fake.BindManager ().CreateWidget (surface));
        }

        [Fact]
        public void A_request_that_fails_to_encode_does_not_use_up_an_id ()
        {
            using var fake = new FakeCompositor ();
            var registry = fake.Client.Display.GetRegistry ();

            Assert.Throws<InvalidOperationException> (() => registry.Bind<LongName> (1, 1));
            var next = registry.Bind<WlCompositor> (1, 4);

            Assert.Equal (registry.Id + 1, next.Id);
        }

        [Fact]
        public void Events_decode_every_argument_type ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();
            object?[]? seen = null;
            widget.Values += (signed, fraction, name, hint, data, flags, other)
                => seen = [signed, fraction, name, hint, data.ToArray (), flags, other];

            fake.Send (widget.Id, 0, w => w.Int (-3).Fixed (-0.25).String ("n").NullString ()
                .Array ([1, 2]).UInt (3).UInt (widget.Id));
            fake.Dispatch ();

            Assert.Equal (
                new object?[] { -3, -0.25, "n", null, new byte[] { 1, 2 }, MswtWidgetFlags.First | MswtWidgetFlags.Second, widget },
                seen);
        }

        [Fact]
        public void A_descriptor_request_is_sent_with_its_descriptor ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();
            using (var memory = new SharedMemory (16))
                widget.SendFile (memory.Descriptor);   // closed again before the compositor reads it

            fake.Requests ();

            Assert.Single (fake.Descriptors);
        }

        [Fact]
        public void A_subscriber_receives_a_usable_descriptor ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();
            var received = -1;
            widget.File += (_, file) => received = file;
            var (kept, passed) = UnixSocket.CreatePair ();
            using var peer = kept;
            using var sent = passed;

            fake.Send (widget.Id, 1, w => w.String ("x").Descriptor (sent.Descriptor));
            fake.Dispatch ();

            using var mine = UnixSocket.FromDescriptor (received);
            mine.Send ([42], []);
            var buffer = new byte[1];
            Assert.Equal (1, peer.Receive (buffer, new Queue<int> ()));
            Assert.Equal (42, buffer[0]);
        }

        [Theory]
        [InlineData (false)]   // nobody subscribed
        [InlineData (true)]    // the object was destroyed with the event still in flight
        public void An_unwanted_descriptor_is_closed (bool destroyed)
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();
            var raised = false;
            if (destroyed) {
                widget.File += (_, _) => raised = true;
                widget.Destroy ();
            }

            var (kept, passed) = UnixSocket.CreatePair ();
            using var peer = kept;
            fake.Send (widget.Id, 1, w => w.String ("x").Descriptor (passed.Descriptor));
            passed.Dispose ();
            fake.Dispatch ();

            Assert.False (raised);
            // End of stream only once every copy of the other end is closed.
            Assert.True (peer.WaitForData (1000), "The client still holds the descriptor.");
            Assert.Equal (0, peer.Receive (new byte[1], new Queue<int> ()));
        }

        [Fact]
        public void An_object_created_by_the_compositor_receives_events ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();
            MswtWidget? child = null;
            var raised = false;
            widget.Child += id => {
                child = id;
                id.NewerEvent += () => raised = true;
            };

            fake.Send (widget.Id, 2, w => w.UInt (0xff000000));
            fake.Send (0xff000000, 3);
            fake.Dispatch ();

            Assert.Equal (0xff000000, child!.Id);
            Assert.Equal (widget.Version, child.Version);
            Assert.True (raised);
        }

        [Fact]
        public void A_destructor_event_destroys_the_object ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();

            fake.Send (widget.Id, 4);
            fake.Dispatch ();

            Assert.True (widget.IsDestroyed);
        }

        [Fact]
        public void An_unknown_event_fails_the_connection ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();

            fake.Send (widget.Id, 99);

            Assert.Throws<IOException> (() => fake.Client.Dispatch (1000));
        }

        [Fact]
        public void A_protocol_error_names_the_object_and_code ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();
            fake.Send (1, 0, w => w.UInt (widget.Id).UInt (7).String ("bad widget"));   // wl_display.error

            var thrown = Assert.Throws<WaylandProtocolException> (() => fake.Client.Dispatch (1000));

            Assert.Contains ($"mswt_widget@{widget.Id}", thrown.Message);
            Assert.Contains ("code 7", thrown.Message);
        }

        [Fact]
        public void An_error_sent_before_hanging_up_is_reported_when_flushing ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();
            widget.Interface (1);
            fake.Send (1, 0, w => w.UInt (widget.Id).UInt (3).String ("go away"));
            fake.Socket.Dispose ();

            var thrown = Assert.Throws<WaylandProtocolException> (fake.Client.Flush);

            Assert.Contains ("code 3", thrown.Message);
        }

        [Fact]
        public void An_exception_from_a_handler_surfaces_from_dispatch_and_the_connection_survives ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();
            var raised = 0;
            widget.NewerEvent += () => {
                if (++raised == 1)
                    throw new NotSupportedException ("from a handler");
            };

            fake.Send (widget.Id, 3);
            var thrown = Assert.Throws<NotSupportedException> (() => fake.Client.Dispatch (1000));
            fake.Send (widget.Id, 3);
            fake.Dispatch ();

            Assert.Equal ("from a handler", thrown.Message);
            Assert.Equal (2, raised);
        }

        [Fact]
        public void A_handler_can_dispatch_again ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();
            var seen = new List<string> ();
            widget.NewerEvent += () => {
                seen.Add ("outer");
                fake.Send (widget.Id, 2, w => w.UInt (0xff000000));
                fake.Dispatch ();   // as a modal dialog's loop would
                seen.Add ("outer done");
            };
            widget.Child += _ => seen.Add ("inner");

            fake.Send (widget.Id, 3);
            fake.Dispatch ();

            Assert.Equal (["outer", "inner", "outer done"], seen);
        }

        [Fact]
        public void After_disconnecting_requests_throw_and_destroying_does_nothing ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();

            fake.Client.Dispose ();

            Assert.True (widget.IsDestroyed);
            widget.Destroy ();
            Assert.Throws<ObjectDisposedException> (widget.Newer);
        }

        [Fact]
        public void A_handler_can_disconnect ()
        {
            using var fake = new FakeCompositor ();
            var widget = fake.CreateWidget ();
            var raised = 0;
            widget.NewerEvent += () => {
                raised++;
                fake.Client.Dispose ();
            };

            fake.Send (widget.Id, 3);
            fake.Send (widget.Id, 3);   // already received, but nobody is listening any more
            fake.Dispatch ();

            Assert.Equal (1, raised);
            Assert.True (widget.IsDestroyed);
            Assert.Throws<ObjectDisposedException> (() => fake.Client.Dispatch (10));
        }

        // An interface whose name cannot fit in a message.
        private sealed class LongName : WaylandProxy, IWaylandProxy<LongName>
        {
            private static readonly WaylandInterface s_descriptor = new ("long", 1, static () => [], static () => []);

            private LongName (WaylandConnection connection, nint handle, uint version) : base (connection, handle, version) { }

            public static string InterfaceName => new ('x', 5000);

            public static uint InterfaceVersion => 1;

            public static WaylandInterface Descriptor => s_descriptor;

            public override string ProtocolName => "long";

            public static LongName Create (WaylandConnection connection, nint handle, uint version) => new (connection, handle, version);

            protected override void DispatchEvent (uint opcode, in WaylandEvent message) { }
        }
    }
}
