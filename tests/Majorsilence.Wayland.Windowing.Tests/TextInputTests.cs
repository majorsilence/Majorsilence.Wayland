using System.Drawing;
using System.Text;
using Majorsilence.Wayland.Windowing.Input;
using Xunit;

namespace Majorsilence.Wayland.Windowing.Tests
{
    public sealed class TextInputTests : IDisposable
    {
        private readonly Harness _harness = new (new FakeServer ("zwp_text_input_manager_v3"));
        private readonly Toplevel _window;
        private readonly List<string> _events = new ();

        public TextInputTests ()
        {
            _window = _harness.Show ();
            _window.TextCommitted += text => _events.Add ("commit " + text);
            _window.PreeditChanged += p => _events.Add ($"preedit {p.Text} {p.CursorBegin}-{p.CursorEnd}");
        }

        public void Dispose () => _harness.Dispose ();

        private FakeServer Server => _harness.Server;

        private List<string> Requests => Server.Log.Where (r => r.Interface == "zwp_text_input_v3").Select (r => r.Name).ToList ();

        private void Focus ()
        {
            Server.Send ("zwp_text_input_v3", "enter", _harness.SurfaceId);
            _harness.Pump ();
        }

        private void Start (TextPurpose purpose = TextPurpose.Normal)
        {
            _window.StartTextInput (purpose, new Rectangle (10, 20, 1, 16));
            _harness.Pump ();
        }

        private void Send (string name, params object[] args)
        {
            Server.Send ("zwp_text_input_v3", name, args);
            _harness.Pump ();
        }

        [Fact]
        public void NothingIsEnabledUntilThereIsBothFocusAndAField ()
        {
            Start ();
            Assert.Empty (Requests);

            Focus ();

            Assert.Equal (new[] { "enable", "set_content_type", "set_cursor_rectangle", "commit" }, Requests);
            Assert.Equal (new object[] { 10, 20, 1, 16 }, Server.Requests ("zwp_text_input_v3", "set_cursor_rectangle")[0].Args);
        }

        [Fact]
        public void APasswordIsDeclaredAsOne ()
        {
            Focus ();

            Start (TextPurpose.Password);

            Assert.Equal (new object[] { 0x40u | 0x80u, 8u }, Server.Requests ("zwp_text_input_v3", "set_content_type")[0].Args);
        }

        [Fact]
        public void OnlyAMovedCursorIsReported ()
        {
            Focus ();
            Start ();
            Server.Clear ();

            _window.MoveTextCursor (new Rectangle (10, 20, 1, 16));
            _window.MoveTextCursor (new Rectangle (18, 20, 1, 16));
            _harness.Pump ();

            Assert.Equal (new[] { "set_cursor_rectangle", "commit" }, Requests);
        }

        [Fact]
        public void TheCursorIsGivenInSurfaceCoordinates ()
        {
            var window = _harness.System.CreateToplevel ();
            window.Decorations = DecorationMode.Client;
            window.Show ();
            _harness.Pump ();
            Focus ();

            window.StartTextInput (TextPurpose.Normal, new Rectangle (10, 20, 1, 16));
            _harness.Pump ();

            var args = Server.Requests ("zwp_text_input_v3", "set_cursor_rectangle")[^1].Args;
            Assert.Equal (new object[] { 10 + window.Insets.Left, 20 + window.Insets.Top }, args[..2]);
        }

        [Fact]
        public void ComposingThenCommitting ()
        {
            Focus ();
            Start ();

            // Offsets are in bytes: each of these characters is three.
            Send ("preedit_string", "にほ", 3, 6);
            Assert.Empty (_events);
            Send ("done", 1u);
            Send ("commit_string", "日本");
            Send ("done", 1u);

            Assert.Equal (new[] { "preedit にほ 1-2", "preedit  -1--1", "commit 日本", "preedit  -1--1" }, _events);
        }

        [Fact]
        public void LosingFocusDisablesAndDropsThePreedit ()
        {
            Focus ();
            Start ();
            Send ("preedit_string", "ab", 2, 2);
            Send ("done", 1u);
            Server.Clear ();
            _events.Clear ();

            Send ("leave", _harness.SurfaceId);

            Assert.Equal (new[] { "disable", "commit" }, Requests);
            Assert.Equal (new[] { "preedit  -1--1" }, _events);

            // The window still has its field, so coming back picks up where it was.
            Server.Clear ();
            Focus ();
            Assert.Equal ("enable", Requests[0]);
        }

        [Fact]
        public void MovingToAnotherFieldStartsAfreshAndStoppingDisables ()
        {
            Focus ();
            Start ();
            Server.Clear ();

            Start (TextPurpose.Email);
            Assert.Equal ("enable", Requests[0]);

            Server.Clear ();
            _window.StopTextInput ();
            _harness.Pump ();
            Assert.Equal (new[] { "disable", "commit" }, Requests);

            _events.Clear ();
            Send ("commit_string", "late");
            Send ("done", 3u);
            Assert.Empty (_events);
        }
    }
}
