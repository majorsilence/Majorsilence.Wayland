using System.Buffers.Binary;
using Majorsilence.Wayland.Windowing.Input;
using Xunit;

namespace Majorsilence.Wayland.Windowing.Tests
{
    public class LoopTests
    {
        [Fact]
        public async Task Posting_from_another_thread_wakes_a_waiting_loop ()
        {
            using var harness = new Harness ();
            var ran = false;
            var poster = Task.Run (async () => {
                await Task.Delay (50, TestContext.Current.CancellationToken);
                harness.System.Loop.Post (() => ran = true);
            }, TestContext.Current.CancellationToken);

            var started = Environment.TickCount64;
            while (!ran && Environment.TickCount64 - started < 3000)
                harness.System.Loop.RunOnce (5000);
            var elapsed = Environment.TickCount64 - started;
            await poster;

            Assert.True (ran);
            Assert.True (elapsed < 2000, $"The wait was not interrupted ({elapsed} ms).");
        }

        [Fact]
        public void Run_returns_when_stopped_by_a_timer ()
        {
            using var harness = new Harness ();
            var ticks = 0;
            using var timer = harness.System.Loop.CreateTimer ();
            timer.IntervalMilliseconds = 10;
            timer.Tick += () => {
                if (++ticks == 3)
                    harness.System.Loop.Stop ();
            };
            timer.Start ();
            using var limit = new CancellationTokenSource (5000);

            harness.System.Loop.Run (limit.Token);

            Assert.Equal (3, ticks);
            Assert.False (limit.IsCancellationRequested);
        }
    }

    public class XCursorTests
    {
        // One theme file holding a 1x1 and a 2x2 image.
        private static byte[] File ()
        {
            var values = new uint[] {
                0x72756358, 16, 0x10000, 2,
                0xfffd0002, 24, 40,
                0xfffd0002, 48, 80,
                36, 0xfffd0002, 24, 1, 1, 1, 0, 0, 0, 0xff112233,
                36, 0xfffd0002, 48, 1, 2, 2, 1, 1, 0, 1, 2, 3, 4
            };
            var bytes = new byte[values.Length * 4];
            for (var i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian (bytes.AsSpan (i * 4), values[i]);
            return bytes;
        }

        [Theory]
        [InlineData (24, 1)]
        [InlineData (64, 2)]
        public void The_nearest_size_is_chosen (int wanted, int width)
        {
            var image = XCursorTheme.Parse (File (), wanted)!;

            Assert.Equal (width, image.Size.Width);
        }

        [Fact]
        public void Truncated_or_foreign_files_are_rejected_without_throwing ()
        {
            var file = File ();
            for (var length = 0; length < file.Length - 4 * 4; length++)
                XCursorTheme.Parse (file.AsSpan (0, length), 48);

            Assert.Null (XCursorTheme.Parse (file.AsSpan (0, file.Length - 1), 48));
            Assert.Null (XCursorTheme.Parse ("not a cursor file"u8, 24));
        }

        [Fact]
        public void An_inherited_theme_is_searched ()
        {
            var root = Directory.CreateTempSubdirectory ("xcursor-test").FullName;
            try {
                Directory.CreateDirectory (Path.Combine (root, "child"));
                Directory.CreateDirectory (Path.Combine (root, "parent", "cursors"));
                System.IO.File.WriteAllText (Path.Combine (root, "child", "index.theme"), "[Icon Theme]\nInherits=parent\n");
                System.IO.File.WriteAllBytes (Path.Combine (root, "parent", "cursors", "xterm"), File ());

                var image = new XCursorTheme ([root], "child").Load (CursorShape.Text, 24);

                Assert.NotNull (image);
            } finally {
                Directory.Delete (root, recursive: true);
            }
        }
    }
}
