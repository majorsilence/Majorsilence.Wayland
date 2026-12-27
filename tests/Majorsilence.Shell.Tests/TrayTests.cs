using System.Diagnostics;
using Majorsilence.Compositor.Tests;
using Tmds.DBus.Protocol;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class TrayTests : IDisposable
    {
        private const string Configuration = """
            <busconfig>
              <type>session</type>
              <listen>unix:tmpdir=/tmp</listen>
              <auth>EXTERNAL</auth>
              <policy context="default">
                <allow send_destination="*" eavesdrop="true"/>
                <allow eavesdrop="true"/>
                <allow own="*"/>
              </policy>
            </busconfig>
            """;

        private readonly Process _bus;
        private readonly string _configuration = Path.GetTempFileName ();
        private readonly string _address;
        private readonly TrayService _tray;
        private readonly DBusConnection _program;
        private readonly Item _item = new ();

        public TrayTests ()
        {
            File.WriteAllText (_configuration, Configuration);
            _bus = Process.Start (new ProcessStartInfo ("dbus-daemon", ["--config-file=" + _configuration, "--nofork", "--print-address=1"]) {
                RedirectStandardOutput = true
            })!;
            _address = _bus.StandardOutput.ReadLine ()!;
            _tray = TrayService.TryStart (_address)!;
            _program = new DBusConnection (_address);
            _program.ConnectAsync ().AsTask ().GetAwaiter ().GetResult ();
            _program.AddMethodHandler (_item);
            _program.AddMethodHandler (_item.Menu);
        }

        public void Dispose ()
        {
            _program.Dispose ();
            _tray.Dispose ();
            _bus.Kill ();
            _bus.WaitForExit ();
            _bus.Dispose ();
            File.Delete (_configuration);
        }

        private static void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                Thread.Sleep (5);
            }
        }

        private Task Register ()
        {
            using var writer = _program.GetMessageWriter ();
            writer.WriteMethodCallHeader (TrayService.BusName, "/StatusNotifierWatcher", "org.kde.StatusNotifierWatcher", "RegisterStatusNotifierItem", "s");
            writer.WriteString ("/StatusNotifierItem");
            return _program.CallMethodAsync (writer.CreateMessage ());
        }

        private TrayItem Shown ()
        {
            Register ().GetAwaiter ().GetResult ();
            Until (() => _tray.Items.Count == 1);
            return _tray.Items[0];
        }

        [Fact]
        public void AnIconIsShownWithItsPictureAndGoesWithItsProgram ()
        {
            var item = Shown ();

            Assert.Equal ("Shots", item.Title);
            Assert.Equal ("/Menu", item.Menu);
            Assert.Equal (new SkiaSharp.SKColor (0x10, 0x20, 0x30, 0xff), item.Icon!.GetPixel (1, 1));

            _program.Dispose ();
            Until (() => _tray.Items.Count == 0);
        }

        [Fact]
        public async Task ClicksAndMenuChoicesReachTheProgram ()
        {
            var item = Shown ();

            Assert.True (await _tray.ActivateAsync (item, secondary: false));
            Assert.True (await _tray.ActivateAsync (item, secondary: true));
            var entries = await _tray.MenuAsync (item, 0);
            _tray.Choose (item, entries[0].Id);
            Until (() => _item.Heard.Count == 3);

            Assert.Equal (["Activate", "SecondaryActivate", "clicked 7"], _item.Heard);
            Assert.Equal (new[] {
                new TrayEntry (7, "Take_a Screenshot"),
                new TrayEntry (8, "", Separator: true),
                new TrayEntry (9, "Quit", Enabled: false)
            }, entries);
        }

        [Fact]
        public void ASecondDesktopOnTheSameBusLeavesTheTrayToTheFirst ()
            => Assert.Null (TrayService.TryStart (_address));

        // A program with an icon: it answers as one built with Qt would.
        private sealed class Item : IPathMethodHandler
        {
            public System.Collections.Concurrent.ConcurrentQueue<string> Heard { get; } = new ();
            public DBusMenu Menu { get; }
            public string Path => "/StatusNotifierItem";
            public bool HandlesChildPaths => false;

            public Item () => Menu = new DBusMenu (Heard);

            public ValueTask HandleMethodAsync (MethodContext context)
            {
                if (context.Request.MemberAsString == "GetAll") {
                    var reply = context.CreateReplyWriter ("a{sv}");
                    var values = reply.WriteDictionaryStart ();
                    Text (ref reply, "Title", "Shots");
                    Text (ref reply, "Status", "Active");
                    reply.WriteDictionaryEntryStart ();
                    reply.WriteString ("Menu");
                    reply.WriteVariantObjectPath ("/Menu");
                    // Two by two, sent as ARGB.
                    reply.WriteDictionaryEntryStart ();
                    reply.WriteString ("IconPixmap");
                    reply.WriteSignature ("a(iiay)"u8);
                    var pictures = reply.WriteArrayStart (DBusType.Struct);
                    reply.WriteStructureStart ();
                    reply.WriteInt32 (2);
                    reply.WriteInt32 (2);
                    reply.WriteArray (Enumerable.Repeat (new byte[] { 0xff, 0x10, 0x20, 0x30 }, 4).SelectMany (p => p).ToArray ());
                    reply.WriteArrayEnd (pictures);
                    reply.WriteDictionaryEnd (values);
                    context.Reply (reply.CreateMessage ());
                    reply.Dispose ();
                } else {
                    Heard.Enqueue (context.Request.MemberAsString!);
                    using var reply = context.CreateReplyWriter (null);
                    context.Reply (reply.CreateMessage ());
                }

                return default;
            }

            private static void Text (ref MessageWriter reply, string name, string value)
            {
                reply.WriteDictionaryEntryStart ();
                reply.WriteString (name);
                reply.WriteVariantString (value);
            }
        }

        private sealed class DBusMenu (System.Collections.Concurrent.ConcurrentQueue<string> heard) : IPathMethodHandler
        {
            public string Path => "/Menu";
            public bool HandlesChildPaths => false;

            public ValueTask HandleMethodAsync (MethodContext context)
            {
                switch (context.Request.MemberAsString) {
                    case "AboutToShow": {
                        using var reply = context.CreateReplyWriter ("b");
                        reply.WriteBool (false);
                        context.Reply (reply.CreateMessage ());
                        break;
                    }
                    case "GetLayout": {
                        var reply = context.CreateReplyWriter ("u(ia{sv}av)");
                        reply.WriteUInt32 (1);
                        reply.WriteStructureStart ();
                        reply.WriteInt32 (0);
                        reply.WriteDictionaryEnd (reply.WriteDictionaryStart ());
                        var lines = reply.WriteArrayStart (DBusType.Variant);
                        Line (ref reply, 7, ("label", VariantValue.String ("_Take__a Screenshot")));
                        Line (ref reply, 8, ("type", VariantValue.String ("separator")));
                        Line (ref reply, 9, ("label", VariantValue.String ("Quit")), ("enabled", VariantValue.Bool (false)));
                        Line (ref reply, 10, ("label", VariantValue.String ("Hidden")), ("visible", VariantValue.Bool (false)));
                        reply.WriteArrayEnd (lines);
                        context.Reply (reply.CreateMessage ());
                        reply.Dispose ();
                        break;
                    }
                    case "Event": {
                        var reader = context.Request.GetBodyReader ();
                        var id = reader.ReadInt32 ();
                        heard.Enqueue ($"{reader.ReadString ()} {id}");
                        break;
                    }
                }

                return default;
            }

            private static void Line (ref MessageWriter reply, int id, params (string Name, VariantValue Value)[] properties)
            {
                reply.WriteSignature ("(ia{sv}av)"u8);
                reply.WriteStructureStart ();
                reply.WriteInt32 (id);
                var all = reply.WriteDictionaryStart ();
                foreach (var (name, value) in properties) {
                    reply.WriteDictionaryEntryStart ();
                    reply.WriteString (name);
                    reply.WriteVariant (value);
                }

                reply.WriteDictionaryEnd (all);
                reply.WriteArrayEnd (reply.WriteArrayStart (DBusType.Variant));
            }
        }
    }
}
