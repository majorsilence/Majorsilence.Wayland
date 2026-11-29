using System.Text;
using Xunit;

namespace Majorsilence.Wayland.Windowing.Tests
{
    public sealed class DragTests : IDisposable
    {
        private const string Utf8 = "text/plain;charset=utf-8";
        private const uint Copy = 1, Move = 2;

        private readonly Harness _harness = new (new FakeServer ("wl_data_device_manager"));
        private readonly Toplevel _window;
        private readonly List<string> _events = new ();

        public DragTests ()
        {
            _window = _harness.Show ();
            _window.DragOver += drag => {
                _events.Add ($"over {drag.X},{drag.Y}");
                drag.Accept = DragActions.Copy;
            };
            _window.DragLeave += () => _events.Add ("leave");
        }

        public void Dispose () => _harness.Dispose ();

        private FakeServer Server => _harness.Server;

        private uint Enter (double x, double y, uint actions = Copy | Move, params string[] types)
        {
            var offer = Server.OfferDrag (actions, types.Length > 0 ? types : [Utf8]);
            Server.Send ("wl_data_device", "enter", Server.NextSerial (), _harness.SurfaceId, x, y, offer);
            _harness.Pump ();
            return offer;
        }

        private void MoveTo (double x, double y)
        {
            Server.Send ("wl_data_device", "motion", 0u, x, y);
            _harness.Pump ();
        }

        private void Drop ()
        {
            Server.Send ("wl_data_device", "drop");
            _harness.Pump ();
        }

        private List<Request> Of (uint offer) => Server.Log.Where (r => r.Id == offer && r.Interface == "wl_data_offer").ToList ();

        [Fact]
        public void TheDestinationSaysWhatItWouldDo ()
        {
            var offer = Enter (10, 20);

            Assert.Equal (new[] { "over 10,20" }, _events);
            Assert.Equal (Utf8, Of (offer).Single (r => r.Name == "accept").Args[1]);
            Assert.Equal (new object[] { Copy, Copy }, Of (offer).Single (r => r.Name == "set_actions").Args);
        }

        [Fact]
        public void WhatTheSourceDoesNotAllowCannotBeAccepted ()
        {
            var offer = Enter (10, 20, actions: Move);

            Assert.Equal ("", Of (offer).Single (r => r.Name == "accept").Args[1]);
            Assert.Equal (new object[] { 0u, 0u }, Of (offer).Single (r => r.Name == "set_actions").Args);
        }

        [Fact]
        public void ADropIsReadThenFinished ()
        {
            Server.OfferData[Utf8] = Encoding.UTF8.GetBytes ("dropped té");
            string? text = null;
            _window.Dropped += drag => text = drag.ReadText ();

            var offer = Enter (10, 20);
            MoveTo (30, 40);
            Drop ();

            Assert.Equal ("dropped té", text);
            Assert.Equal (new[] { "over 10,20", "over 30,40" }, _events);
            Assert.Equal (new[] { "receive", "finish", "destroy" }, Of (offer).Select (r => r.Name).Where (n => n is "receive" or "finish" or "destroy"));
        }

        [Fact]
        public void FilesAreReadFromTheUriList ()
        {
            Server.OfferData["text/uri-list"] = "# comment\r\nfile:///tmp/a%20b%23.txt\r\nhttps://example.com/x\r\nfile:///tmp/c\r\n"u8.ToArray ();
            IReadOnlyList<string> files = [];
            string? text = "unset";
            _window.Dropped += drag => (files, text) = (drag.ReadFiles (), drag.ReadText ());

            Enter (1, 1, types: "text/uri-list");
            Drop ();

            Assert.Equal (new[] { "/tmp/a b#.txt", "/tmp/c" }, files);
            Assert.Null (text);
        }

        [Fact]
        public void AFailedDropIsNotFinished ()
        {
            _window.Dropped += drag => drag.Accept = DragActions.None;

            var offer = Enter (10, 20);
            Drop ();

            Assert.DoesNotContain (Of (offer), r => r.Name == "finish");
            Assert.Contains (Of (offer), r => r.Name == "destroy");
        }

        [Fact]
        public void ADropNothingListensForIsRefused ()
        {
            var offer = Enter (10, 20);
            Drop ();

            Assert.DoesNotContain (Of (offer), r => r.Name == "finish");
        }

        [Fact]
        public void LeavingReleasesTheOffer ()
        {
            var offer = Enter (10, 20);

            Server.Send ("wl_data_device", "leave");
            _harness.Pump ();

            Assert.Equal ("leave", _events[^1]);
            Assert.Contains (Of (offer), r => r.Name == "destroy");
        }

        [Fact]
        public void ADragAcrossOurTitleBarIsNotOverTheContent ()
        {
            var window = _harness.System.CreateToplevel ();
            window.Decorations = DecorationMode.Client;
            var events = new List<string> ();
            window.DragOver += drag => {
                events.Add ($"over {drag.X},{drag.Y}");
                drag.Accept = DragActions.Copy;
            };
            window.DragLeave += () => events.Add ("leave");
            window.Show ();
            _harness.Pump ();
            var insets = window.Insets;

            var offer = Enter (insets.Left + 5, insets.Top + 6);
            MoveTo (insets.Left + 5, insets.Top - 2);

            Assert.Equal (new[] { "over 5,6", "leave" }, events);
            Assert.Equal (new object[] { 0u, 0u }, Of (offer).Last (r => r.Name == "set_actions").Args);
        }

        [Fact]
        public void ADragArrivingDuringADropHandlerIsKeptApart ()
        {
            uint second = 0;
            // As a message box shown from the handler would: the loop runs while the first drop is open.
            _window.Dropped += _ => second = Enter (50, 60);

            var first = Enter (10, 20);
            Drop ();

            Assert.Contains (Of (first), r => r.Name == "finish");
            Assert.Contains (Of (first), r => r.Name == "destroy");
            Assert.DoesNotContain (Of (second), r => r.Name == "destroy");
        }
    }
}
