using System.Text;
using Majorsilence.Wayland.Tests.Wire;
using Xunit;

namespace Majorsilence.Wayland.Windowing.Tests
{
    public sealed class ClipboardTests
    {
        private const string Utf8 = "text/plain;charset=utf-8";

        private static Harness Create () => new (new FakeServer ("wl_data_device_manager"));

        // A window with the keyboard, which is what the clipboard asks of a client.
        private static Harness Focused ()
        {
            var harness = Create ();
            harness.Show ();
            harness.FocusKeyboard ();
            return harness;
        }

        // Reads the whole of a transfer from us, keeping the loop going meanwhile.
        private static unsafe byte[] ReadAll (Harness harness, int descriptor)
        {
            var reading = Task.Run (() => {
                var data = new MemoryStream ();
                var buffer = new byte[3000];
                fixed (byte* pointer = buffer) {
                    nint read;
                    while ((read = Native.Read (descriptor, pointer, (nuint) buffer.Length)) > 0)
                        data.Write (buffer, 0, (int) read);
                }

                Native.Close (descriptor);
                return data.ToArray ();
            });

            harness.PumpUntil (() => reading.IsCompleted);
            return reading.Result;
        }

        [Fact]
        public void CopiedTextIsOfferedWithTheLatestSerial ()
        {
            using var harness = Focused ();
            harness.Key (30, true);

            harness.System.Clipboard.SetText ("héllo");
            harness.Pump ();

            var selection = Assert.Single (harness.Server.Requests ("wl_data_device", "set_selection"));
            var source = (uint) selection.Args[0];
            Assert.Equal (harness.Server.NextSerial () - 1, (uint) selection.Args[1]);
            Assert.Contains (harness.Server.Requests ("wl_data_source", "offer"), r => r.Id == source && (string) r.Args[0] == Utf8);
            Assert.Equal ("héllo", Encoding.UTF8.GetString (ReadAll (harness, harness.Server.RequestData (source, Utf8))));
        }

        [Fact]
        public void CopiedFilesAreOfferedAsEveryFileManagerReadsThem ()
        {
            using var harness = Focused ();
            harness.System.Clipboard.SetFiles (new CopiedFiles (["/tmp/50% café #1.txt", "/tmp/b"], Move: true));
            harness.Pump ();
            var source = harness.Server.Object ("wl_data_source");
            string Sent (string type) => Encoding.UTF8.GetString (ReadAll (harness, harness.Server.RequestData (source, type)));

            const string first = "file:///tmp/50%25%20caf%C3%A9%20%231.txt";
            Assert.Equal (first + "\r\nfile:///tmp/b\r\n", Sent ("text/uri-list"));
            Assert.Equal ("cut\n" + first + "\nfile:///tmp/b", Sent ("x-special/gnome-copied-files"));
            Assert.Equal ("1", Sent ("application/x-kde-cutselection"));
            Assert.Equal ("/tmp/50% café #1.txt\n/tmp/b", Sent (Utf8));

            var back = harness.System.Clipboard.GetFiles ()!;
            Assert.Equal ((true, "/tmp/50% café #1.txt"), (back.Move, back.Paths[0]));
            Assert.Equal (back.Paths, Clipboard.Paths ("cut\n# said\n" + first + "\r\nfile:///tmp/b\nhttps://example.org/"));
            harness.System.Clipboard.SetText ("words");
            Assert.Null (harness.System.Clipboard.GetFiles ());
        }

        [Fact]
        public void LargeTextIsSentInFull ()
        {
            using var harness = Focused ();
            var text = string.Concat (Enumerable.Range (0, 100_000).Select (i => i + " "));

            harness.System.Clipboard.SetText (text);
            harness.Pump ();
            var source = harness.Server.Object ("wl_data_source");

            Assert.Equal (text, Encoding.UTF8.GetString (ReadAll (harness, harness.Server.RequestData (source, "UTF8_STRING"))));
        }

        [Fact]
        public void AReaderThatGivesUpIsHarmless ()
        {
            using var harness = Focused ();
            harness.System.Clipboard.SetText (new string ('x', 1_000_000));
            harness.Pump ();
            var source = harness.Server.Object ("wl_data_source");

            Native.Close (harness.Server.RequestData (source, Utf8));
            harness.Pump ();
            Thread.Sleep (100);

            Assert.Equal (3, ReadAll (harness, SendAgain (harness, source)).Length);

            static int SendAgain (Harness harness, uint old)
            {
                harness.System.Clipboard.SetText ("abc");
                harness.Pump ();
                return harness.Server.RequestData (harness.Server.Object ("wl_data_source"), Utf8);
            }
        }

        [Fact]
        public void OwnTextIsReadWithoutAskingTheCompositor ()
        {
            using var harness = Focused ();

            harness.System.Clipboard.SetText ("mine");
            // The compositor offers it back, as it would any selection.
            harness.Server.OfferSelection (Utf8);
            harness.Pump ();

            Assert.Equal ("mine", harness.System.Clipboard.GetText ());
            Assert.Empty (harness.Server.Requests ("wl_data_offer", "receive"));
        }

        [Fact]
        public void AnotherClientsTextIsReceived ()
        {
            using var harness = Focused ();
            var text = string.Concat (Enumerable.Repeat ("ünïcode ", 5000));
            harness.Server.OfferData[Utf8] = Encoding.UTF8.GetBytes (text);
            harness.Server.OfferData["STRING"] = "wrong"u8.ToArray ();
            harness.Server.OfferSelection ("text/html", "STRING", Utf8);
            harness.Pump ();

            Assert.Equal (text, harness.System.Clipboard.GetText ());
        }

        [Fact]
        public void LosingTheSelectionReadsTheNewOne ()
        {
            using var harness = Focused ();
            harness.System.Clipboard.SetText ("mine");
            harness.Pump ();
            var source = harness.Server.Object ("wl_data_source");

            harness.Server.SendTo (source, "cancelled");
            harness.Server.OfferData[Utf8] = "theirs"u8.ToArray ();
            harness.Server.OfferSelection (Utf8);
            harness.Pump ();

            Assert.Equal ("theirs", harness.System.Clipboard.GetText ());
            Assert.Contains (harness.Server.Requests ("wl_data_source", "destroy"), r => r.Id == source);
        }

        [Fact]
        public void ReplacedOffersAreReleased ()
        {
            using var harness = Focused ();
            var first = harness.Server.OfferSelection (Utf8);
            harness.Server.OfferSelection (Utf8);
            harness.Pump ();

            Assert.Equal (first, Assert.Single (harness.Server.Requests ("wl_data_offer", "destroy")).Id);
        }

        [Fact]
        public void ASelectionWithoutTextReadsAsEmpty ()
        {
            using var harness = Focused ();
            harness.Server.OfferSelection ("image/png");
            harness.Pump ();

            Assert.Equal ("", harness.System.Clipboard.GetText ());
            Assert.Empty (harness.Server.Requests ("wl_data_offer", "receive"));
        }

        [Fact]
        public void AStalledTransferTimesOut ()
        {
            using var harness = Focused ();
            harness.System.Clipboard.TimeoutMilliseconds = 100;
            harness.Server.StallTransfers = true;
            harness.Server.OfferSelection (Utf8);
            harness.Pump ();

            Assert.Equal ("", harness.System.Clipboard.GetText ());
        }

        [Fact]
        public void TextCopiedBeforeFocusIsOfferedWhenItArrives ()
        {
            using var harness = Create ();
            harness.Show ();

            harness.System.Clipboard.SetText ("early");
            harness.Pump ();
            Assert.Empty (harness.Server.Requests ("wl_data_device", "set_selection"));
            Assert.Equal ("early", harness.System.Clipboard.GetText ());

            harness.FocusKeyboard ();

            Assert.Single (harness.Server.Requests ("wl_data_device", "set_selection"));
        }

        [Fact]
        public void ClearingWithdrawsTheSelection ()
        {
            using var harness = Focused ();
            harness.System.Clipboard.SetText ("mine");
            harness.Pump ();

            harness.System.Clipboard.Clear ();
            harness.Pump ();

            Assert.Equal (0u, (uint) harness.Server.Requests ("wl_data_device", "set_selection").Last ().Args[0]);
            Assert.Single (harness.Server.Requests ("wl_data_source", "destroy"));
            Assert.Equal ("", harness.System.Clipboard.GetText ());
        }

        [Fact]
        public void WithoutACompositorClipboardTextStaysInTheApplication ()
        {
            using var harness = new Harness ();

            harness.System.Clipboard.SetText ("local");

            Assert.Equal ("local", harness.System.Clipboard.GetText ());
        }
    }
}
