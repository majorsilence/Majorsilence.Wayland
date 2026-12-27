using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Tmds.DBus.Protocol;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class DriveTests
    {
        private const string Root = "/org/freedesktop/UDisks2", Block = Root + "/block_devices/sdb1", Stick = Root + "/drives/stick";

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

        // UDisks with one stick in it.
        private sealed class Disks : IPathMethodHandler
        {
            public ConcurrentQueue<string> Calls { get; } = new ();

            public string? Mounted { get; private set; }

            public string Path => Root;

            public bool HandlesChildPaths => true;

            public ValueTask HandleMethodAsync (MethodContext context)
            {
                var member = context.Request.MemberAsString!;
                if (member == "GetManagedObjects") {
                    // Not to be copied, or disposed as two: the buffer would go back to be shared twice over, and
                    // later messages anywhere in the process would be written on top of one another.
                    var writer = context.CreateReplyWriter ("a{oa{sa{sv}}}");
                    Objects (ref writer);
                    context.Reply (writer.CreateMessage ());
                    return default;
                }

                Calls.Enqueue ($"{member} {context.Request.PathAsString![(Root.Length + 1)..]}");
                Mounted = member == "Mount" ? "/media/me/STICK" : member == "Unmount" ? null : Mounted;
                using var reply = context.CreateReplyWriter (member == "Mount" ? "s" : null);
                if (member == "Mount")
                    reply.WriteString (Mounted!);
                context.Reply (reply.CreateMessage ());
                return default;
            }

            private void Objects (ref MessageWriter writer)
            {
                var objects = writer.WriteDictionaryStart ();

                writer.WriteDictionaryEntryStart ();
                writer.WriteObjectPath (Block);
                var interfaces = writer.WriteDictionaryStart ();
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("org.freedesktop.UDisks2.Block");
                var values = writer.WriteDictionaryStart ();
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("Drive");
                writer.WriteVariantObjectPath (Stick);
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("IdLabel");
                writer.WriteVariantString ("STICK");
                writer.WriteDictionaryEnd (values);
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("org.freedesktop.UDisks2.Filesystem");
                values = writer.WriteDictionaryStart ();
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("MountPoints");
                writer.WriteSignature ("aay");
                var points = writer.WriteArrayStart (DBusType.Array);
                if (Mounted is { } folder)
                    writer.WriteArray (Encoding.UTF8.GetBytes (folder + "\0"));
                writer.WriteArrayEnd (points);
                writer.WriteDictionaryEnd (values);
                writer.WriteDictionaryEnd (interfaces);

                writer.WriteDictionaryEntryStart ();
                writer.WriteObjectPath (Stick);
                interfaces = writer.WriteDictionaryStart ();
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("org.freedesktop.UDisks2.Drive");
                values = writer.WriteDictionaryStart ();
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("ConnectionBus");
                writer.WriteVariantString ("usb");
                writer.WriteDictionaryEnd (values);
                writer.WriteDictionaryEnd (interfaces);

                writer.WriteDictionaryEnd (objects);
            }
        }

        [Fact]
        public async Task ADriveIsMountedShownOpenedAndEjected ()
        {
            var cancel = TestContext.Current.CancellationToken;
            var configuration = System.IO.Path.GetTempFileName ();
            await File.WriteAllTextAsync (configuration, Configuration, cancel);
            using var bus = Process.Start (new ProcessStartInfo ("dbus-daemon", ["--config-file=" + configuration, "--nofork", "--print-address=1"]) {
                RedirectStandardOutput = true
            })!;
            try {
                var address = (await bus.StandardOutput.ReadLineAsync (cancel))!;
                using var udisks = new DBusConnection (address);
                var disks = new Disks ();
                // Set up off the test runner's thread, which it would otherwise be answered on.
                await Task.Run (async () => {
                    await udisks.ConnectAsync ();
                    udisks.AddMethodHandler (disks);
                    await udisks.RequestNameAsync ("org.freedesktop.UDisks2");
                }, cancel);

                var opened = new ConcurrentQueue<string> ();
                var said = new ConcurrentQueue<string> ();
                // It says on the error stream why it gave up, which a test run does not show.
                using var complaints = new StringWriter ();
                var errors = Console.Error;
                Console.SetError (complaints);
                using var drives = await Task.Run (() => DriveService.TryStart (address, opened.Enqueue, (summary, _) => said.Enqueue (summary)), cancel);
                Console.SetError (errors);
                Assert.True (drives is not null, complaints.ToString ());

                var item = Assert.Single (drives.Items);
                Assert.Equal (("STICK", false), (item.Title, item.Quits));
                Assert.Equal (["Mount block_devices/sdb1"], disks.Calls.ToArray ());

                var menu = await drives.MenuAsync (item, 0);
                Assert.Equal (["Open STICK", "Eject"], menu.Select (e => e.Label));

                await drives.ActivateAsync (item, false);
                Assert.Equal (["/media/me/STICK"], opened.ToArray ());

                drives.Choose (item, menu[1].Id);
                while (said.IsEmpty)
                    await Task.Delay (10, cancel);
                Assert.Equal (["STICK can be unplugged"], said.ToArray ());
                Assert.Equal (["Mount block_devices/sdb1", "Unmount block_devices/sdb1", "PowerOff drives/stick"], disks.Calls.ToArray ());
            } finally {
                bus.Kill ();
                await bus.WaitForExitAsync (CancellationToken.None);
                File.Delete (configuration);
            }
        }
    }
}
