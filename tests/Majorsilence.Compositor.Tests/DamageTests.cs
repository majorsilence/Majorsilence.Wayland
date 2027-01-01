using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    // Drawing again only what has changed. CompositorHost holds every frame drawn in part, in these tests and all the
    // others, against the whole drawn afresh.
    public sealed class DamageTests
    {
        private static void Until (WindowSystem system, Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                system.Loop.RunOnce (5);
            }
        }

        private static unsafe Toplevel Show (WindowSystem system, Size size, Func<SKColor> color, DecorationMode decorations = DecorationMode.None)
        {
            var window = system.CreateToplevel ();
            window.Decorations = decorations;
            window.Size = size;
            window.Render += frame => {
                for (var y = 0; y < frame.Height; y++)
                    new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) color ());
            };
            window.Show ();
            Until (system, () => window.HasFocus);
            return window;
        }

        // The largest part drawn in each frame while something is done.
        private static List<Damage> Watch (CompositorHost host, WindowSystem system, Action act)
        {
            // Until nothing is left over from before.
            for (var i = 0; i < 20; i++) {
                system.Connection.Roundtrip ();
                system.Loop.RunOnce (5);
            }

            var parts = new List<Damage> ();
            void Note (Output _, Damage part) => parts.Add (part);
            host.Do (compositor => compositor.Painted += Note);
            act ();
            host.Do (compositor => compositor.Painted -= Note);
            return parts;
        }

        [Fact]
        public void PartsAreKeptUntilThereAreTooManyAndThenOneIsPutAroundThem ()
        {
            var damage = new Damage ();
            Assert.True (damage.IsWhole);
            damage.Clear ();
            Assert.True (damage.IsEmpty);

            damage.Add (new SKRectI (0, 0, 10, 10));
            damage.Add (new SKRectI (2, 2, 5, 5));
            damage.Add (SKRectI.Empty);
            Assert.Equal ([new SKRectI (0, 0, 10, 10)], damage.Parts);
            damage.Add (new SKRectI (-5, -5, 20, 20));
            Assert.Equal ([new SKRectI (-5, -5, 20, 20)], damage.Parts);

            for (var i = 1; i <= 16; i++)
                damage.Add (SKRectI.Create (i * 100, 0, 10, 10));
            Assert.Equal ([new SKRectI (-5, -5, 1610, 20)], damage.Parts);
            using var within = damage.Within (new SKSizeI (50, 50));
            Assert.Equal (new SKRectI (0, 0, 50, 20), within.Bounds);

            damage.AddWhole ();
            damage.Add (new SKRectI (0, 0, 1, 1));
            Assert.True (damage is { IsWhole: true, Parts.Count: 0 });
        }

        [Theory]
        [InlineData (1, false)]
        [InlineData (1.25, false)]
        [InlineData (1.5, true)]
        [InlineData (2, true)]
        public void AWindowThatDrawsAgainHasOnlyItsOwnPlaceDrawnAgain (double scale, bool effects)
        {
            using var host = new CompositorHost (400, 300, scale);
            host.Do (compositor => compositor.Effects = effects);
            var system = host.ConnectWindows ();
            var color = SKColors.Red;
            Show (system, new Size (300, 200), () => SKColors.Blue, DecorationMode.Automatic);
            var window = Show (system, new Size (100, 60), () => color, DecorationMode.Automatic);
            Until (system, () => host.Compositor.Toplevels.All (w => !Effect.Arriving (w.Appeared)));
            Thread.Sleep (300);

            var at = host.Invoke (() => host.Compositor.Toplevels[^1] is var w ? new SKRectI (w.Position.X, w.Position.Y, w.Position.X + 100, w.Position.Y + 60) : default);
            var parts = Watch (host, system, () => {
                color = SKColors.Lime;
                window.Invalidate ();
                Until (system, () => host.Pixel ((int) ((at.Left + 50) * scale), (int) ((at.Top + 30) * scale)) == SKColors.Lime);
            });

            var drawn = Assert.Single (parts);
            Assert.False (drawn.IsWhole);
            using var region = drawn.Within (new SKSizeI ((int) (400 * scale), (int) (300 * scale)));
            Assert.InRange (region.Bounds.Width, 100 * scale, 100 * scale + 6);
            Assert.InRange (region.Bounds.Height, 60 * scale, 60 * scale + 6);
            Assert.True (host.PartialFrames > 0);
        }

        [Fact]
        public void OnlyWhatAClientSaysHasChangedIsDrawnAgain ()
        {
            using var host = new CompositorHost ();
            var connection = host.Connect ();
            var system = host.ConnectWindows ();
            var registry = connection.Display.GetRegistry ();
            var names = new Dictionary<string, uint> ();
            registry.Global += (name, iface, _) => names[iface] = name;
            connection.Roundtrip ();
            var surface = registry.Bind<WlCompositor> (names["wl_compositor"], 6).CreateSurface ();
            var shell = registry.Bind<XdgWmBase> (names["xdg_wm_base"], 6).GetXdgSurface (surface);
            shell.GetToplevel ();
            shell.Configure += shell.AckConfigure;
            surface.Commit ();
            connection.Roundtrip ();
            using var memory = new SharedMemory (64 * 64 * 4);
            var pool = registry.Bind<WlShm> (names["wl_shm"], 1).CreatePool (memory.Descriptor, memory.Size);

            List<Damage> Commit (SKColor color, Action describe) => Watch (host, system, () => {
                Fill (memory, color);
                surface.Attach (pool.CreateBuffer (0, 64, 64, 64 * 4, WlShmFormat.Argb8888), 0, 0);
                describe ();
                surface.Commit ();
                connection.Roundtrip ();
                Thread.Sleep (80);
            });

            Assert.Contains (Commit (SKColors.Red, () => { }), d => d.IsWhole);
            // Said in either way; the largest number there is stands for all of it.
            Assert.Equal ([new SKRectI (8, 18, 22, 27)], Assert.Single (Commit (SKColors.Red, () => surface.DamageBuffer (10, 20, 10, 5))).Parts);
            Assert.Equal ([new SKRectI (8, 18, 22, 27)], Assert.Single (Commit (SKColors.Red, () => surface.Damage (10, 20, 10, 5))).Parts);
            Assert.Equal ([new SKRectI (-2, -2, 66, 66)], Assert.Single (Commit (SKColors.Lime, () => surface.Damage (0, 0, int.MaxValue, int.MaxValue))).Parts);
            // Nothing said of a new picture: it may be all new.
            Assert.Equal ([new SKRectI (-2, -2, 66, 66)], Assert.Single (Commit (SKColors.Blue, () => { })).Parts);
            Assert.Equal (SKColors.Blue, host.Pixel (30, 30));

            // And only a wish to hear of the next frame draws nothing, but is answered.
            var heard = false;
            Assert.Empty (Watch (host, system, () => {
                surface.Frame ().Done += _ => heard = true;
                surface.Commit ();
                var clock = Stopwatch.StartNew ();
                while (!heard && clock.Elapsed < TimeSpan.FromSeconds (5))
                    connection.Roundtrip ();
            }));
            Assert.True (heard);
        }

        private static unsafe void Fill (SharedMemory memory, SKColor color)
            => new Span<uint> ((void*) memory.Address, (int) memory.Size / 4).Fill ((uint) color);

        [Fact]
        public void APointerThatMovesIsDrawnWhereItIsAndTakenAwayWhereItWas ()
        {
            using var host = new CompositorHost ();
            var system = host.ConnectWindows ();
            host.Do (compositor => {
                compositor.Seat.DrawsPointer = true;
                compositor.Seat.PointerMoved (50, 50);
            });
            var parts = Watch (host, system, () => {
                host.Do (compositor => compositor.Seat.PointerMoved (200, 200));
                Thread.Sleep (80);
            });

            var drawn = Assert.Single (parts);
            Assert.Equal (2, drawn.Parts.Count);
            Assert.Contains (drawn.Parts, p => p.Contains (52, 52) && p.Width < 80);
            Assert.Contains (drawn.Parts, p => p.Contains (202, 202) && p.Width < 80);
        }

        [Fact]
        public void AWindowOnAnotherWorkspaceDrawsWithoutTheScreenBeingDrawnAgain ()
        {
            using var host = new CompositorHost ();
            var system = host.ConnectWindows ();
            var window = Show (system, new Size (100, 60), () => SKColors.Red);
            host.Do (compositor => compositor.SwitchWorkspace (1));
            Assert.Empty (Watch (host, system, () => {
                window.PresentNow ();
                system.Connection.Roundtrip ();
                Thread.Sleep (80);
            }));
        }

        [Fact]
        public void WindowsUnderOthersThatHideThemShowAgainOnceThoseAreGone ()
        {
            using var host = new CompositorHost ();
            var system = host.ConnectWindows ();
            var under = SKColors.Red;
            var below = Show (system, new Size (100, 60), () => under);
            var above = Show (system, new Size (300, 200), () => SKColors.Blue);
            host.Do (compositor => compositor.Toplevels[1].MoveTo (new SKPointI (0, 0)));
            Until (system, () => host.Pixel (40, 40) == SKColors.Blue);

            under = SKColors.Lime;
            below.PresentNow ();
            system.Connection.Roundtrip ();
            Thread.Sleep (80);
            Assert.Equal (SKColors.Blue, host.Pixel (40, 40));
            above.Hide ();
            Until (system, () => host.Pixel (40, 40) == SKColors.Lime);
        }

        [Fact]
        public void FramesComeInStepHoweverLongTheClientTakesOverThem ()
        {
            using var host = new CompositorHost ();
            var system = host.ConnectWindows ();
            var frames = 0;
            var window = Show (system, new Size (100, 60), () => SKColors.Red);
            window.Render += _ => {
                frames++;
                // Well within a frame, but enough to cost one in three if it were added to the wait.
                Thread.Sleep (8);
                window.Invalidate ();
            };
            window.Invalidate ();
            Until (system, () => frames > 2);
            var (from, clock) = (frames, Stopwatch.StartNew ());
            while (clock.ElapsedMilliseconds < 1000)
                system.Loop.RunOnce (5);
            // 60 if nothing else were running; never more.
            Assert.InRange (frames - from, 46, 63);
        }
    }
}
