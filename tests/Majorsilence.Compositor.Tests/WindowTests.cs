using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

[assembly: CollectionBehavior (DisableTestParallelization = true)]

namespace Majorsilence.Compositor.Tests
{
    // Inside the namespace, or the compositor's own Toplevel would be found first.
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class WindowTests : IDisposable
    {
        private static readonly SKColor background = new (0x33, 0x41, 0x55);

        private CompositorHost _host = new ();

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private static Toplevel Window (WindowSystem system, int width, int height, SKColor color)
        {
            var window = system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (width, height);
            window.Render += frame => Fill (frame, color);
            window.Show ();
            return window;
        }

        private static unsafe void Fill (Frame frame, SKColor color)
        {
            for (var y = 0; y < frame.Height; y++)
                new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) color);
        }

        private static void Until (WindowSystem system, Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                system.Loop.RunOnce (10);
            }
        }

        private void Shows (WindowSystem system, int x, int y, SKColor color)
            => Until (system, () => _host.Pixel (x, y) == color);

        [Fact]
        public void AnApplicationsFirstWindowComesBackWhereAndAsItWasClosed ()
        {
            var file = Path.GetTempFileName ();
            try {
                _host.Do (compositor => compositor.Memory = new WindowMemory (file));
                var system = _host.ConnectWindows ();
                Toplevel Open (string app, SKColor color)
                {
                    var window = system.CreateToplevel ();
                    window.AppId = app;
                    window.Decorations = DecorationMode.None;
                    window.Size = new Size (100, 80);
                    window.Render += frame => Fill (frame, color);
                    window.Show ();
                    return window;
                }

                var first = Open ("org.example.notes", SKColors.Red);
                Shows (system, 0, 0, SKColors.Red);
                _host.Do (compositor => {
                    var shown = compositor.Toplevels[0];
                    shown.MoveTo (new SKPointI (150, 120));
                });
                first.Dispose ();
                Until (system, () => _host.Invoke (() => _host.Compositor.Toplevels.Count == 0));

                // Kept in the file, for the next session too.
                Assert.Equal (new WindowPlace (new SKPointI (150, 120), new SKSizeI (100, 80), false),
                    new WindowMemory (file).Find ("org.example.notes"));

                Open ("org.example.notes", SKColors.Blue);
                Shows (system, 150, 120, SKColors.Blue);
                // A second of the same is placed like any new window.
                Open ("org.example.notes", SKColors.Lime);
                Until (system, () => _host.Invoke (() => _host.Compositor.Toplevels.Count == 2));
                Assert.NotEqual (new SKPointI (150, 120), _host.Invoke (() => _host.Compositor.Toplevels[1].Position));
            } finally {
                File.Delete (file);
            }
        }

        [Fact]
        public void AWindowIsPutOnTheOutput ()
        {
            var system = _host.ConnectWindows ();

            var window = Window (system, 100, 80, SKColors.Red);

            Shows (system, 0, 0, SKColors.Red);
            Assert.Equal (SKColors.Red, _host.Pixel (99, 79));
            Assert.Equal (background, _host.Pixel (100, 79));
            Assert.Equal (background, _host.Pixel (99, 80));
            Assert.True (window.States.HasFlag (ToplevelStates.Activated));
        }

        [Fact]
        public void AWindowCanDrawAgainAndAgain ()
        {
            var system = _host.ConnectWindows ();
            var color = SKColors.Red;
            var window = system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Render += frame => Fill (frame, color);
            window.Show ();
            Shows (system, 0, 0, SKColors.Red);

            // More frames than there are buffers, so they must be released and frame callbacks answered.
            for (var i = 1; i <= 10; i++) {
                color = new SKColor ((byte) (i * 20), 0, 0);
                window.Invalidate ();
                Shows (system, 0, 0, color);
            }
        }

        [Fact]
        public void AScaledOutputGetsAScaledWindow ()
        {
            _host.Dispose ();
            _host = new CompositorHost (scale: 2);
            var system = _host.ConnectWindows ();

            var window = Window (system, 100, 80, SKColors.Red);

            Shows (system, 199, 159, SKColors.Red);
            Assert.Equal (background, _host.Pixel (200, 159));
            Assert.Equal (2, window.Scale);
        }

        [Fact]
        public void TheNewestWindowIsOnTopAndActiveUntilItGoes ()
        {
            var system = _host.ConnectWindows ();
            var first = Window (system, 100, 80, SKColors.Red);
            Shows (system, 0, 0, SKColors.Red);

            var second = Window (system, 100, 80, SKColors.Blue);
            Shows (system, 40, 40, SKColors.Blue);
            Until (system, () => !first.States.HasFlag (ToplevelStates.Activated));
            Assert.True (second.States.HasFlag (ToplevelStates.Activated));
            Assert.Equal (SKColors.Red, _host.Pixel (10, 10));

            second.Hide ();
            Shows (system, 40, 40, SKColors.Red);
            Until (system, () => first.States.HasFlag (ToplevelStates.Activated));
        }

        [Fact]
        public void AMaximizedWindowFillsTheOutputAndComesBack ()
        {
            var system = _host.ConnectWindows ();
            var window = Window (system, 100, 80, SKColors.Red);
            Shows (system, 0, 0, SKColors.Red);

            window.Maximize ();
            Shows (system, 399, 299, SKColors.Red);
            Assert.Equal (new Size (400, 300), window.Size);

            window.Unmaximize ();
            Shows (system, 399, 299, background);
            Assert.Equal (new Size (100, 80), window.Size);
        }

        [Fact]
        public void TheOutputCanChangeSizeUnderItsWindows ()
        {
            var system = _host.ConnectWindows ();
            var window = Window (system, 100, 80, SKColors.Red);
            Shows (system, 0, 0, SKColors.Red);
            var other = Window (system, 100, 80, SKColors.Blue);
            Shows (system, 40, 40, SKColors.Blue);
            other.Maximize ();
            Shows (system, 399, 299, SKColors.Blue);

            _host.Do (compositor => compositor.Resize (600, 400));
            Until (system, () => other.Size == new Size (600, 400));
            Shows (system, 599, 399, SKColors.Blue);

            other.Hide ();
            _host.Do (compositor => compositor.Resize (48, 40));
            Shows (system, 47, 39, SKColors.Red);
        }

        [Theory]
        // Room below: it hangs from the anchor.
        [InlineData (10, 10, 10, 11)]
        // No room below or to the right: it flips to the other side of the anchor.
        [InlineData (390, 290, 341, 260)]
        public void APopupIsPlacedByItsAnchorAndKeptOnScreen (int anchorX, int anchorY, int x, int y)
        {
            var system = _host.ConnectWindows ();
            var window = Window (system, 400, 300, SKColors.Red);
            Shows (system, 0, 0, SKColors.Red);

            var popup = system.CreatePopup (window);
            popup.Size = new Size (50, 30);
            popup.Placement = new PopupPlacement { AnchorRectangle = new Rectangle (anchorX, anchorY, 1, 1) };
            popup.Render += frame => Fill (frame, SKColors.Lime);
            popup.Show ();

            Shows (system, x, y, SKColors.Lime);
            Assert.Equal (new Point (x, y), popup.Position);
            Assert.Equal (SKColors.Lime, _host.Pixel (x + 49, y + 29));

            popup.Hide ();
            Shows (system, x, y, SKColors.Red);
        }

        [Fact]
        public void ALostClientTakesItsWindowsWithIt ()
        {
            var system = _host.ConnectWindows ();
            var window = Window (system, 100, 80, SKColors.Red);
            var popup = system.CreatePopup (window);
            popup.Size = new Size (50, 30);
            popup.Show ();
            Until (system, () => _host.Invoke (() => _host.Compositor.Popups.Count) == 1);

            system.Connection.Dispose ();

            var other = _host.ConnectWindows ();
            Shows (other, 0, 0, background);
            Assert.Equal ((0, 0), _host.Invoke (() => (_host.Compositor.Toplevels.Count, _host.Compositor.Popups.Count)));
        }

        // A client that speaks the protocol itself, to do what the windowing layer never would.
        private sealed class RawClient
        {
            public RawClient (CompositorHost host)
            {
                Connection = host.Connect ();
                var registry = Connection.Display.GetRegistry ();
                var names = new Dictionary<string, uint> ();
                registry.Global += (name, iface, _) => names[iface] = name;
                Connection.Roundtrip ();
                Compositor = registry.Bind<WlCompositor> (names["wl_compositor"], 6);
                Shm = registry.Bind<WlShm> (names["wl_shm"], 1);
                Shell = registry.Bind<XdgWmBase> (names["xdg_wm_base"], 6);
                Subcompositor = registry.Bind<WlSubcompositor> (names["wl_subcompositor"], 1);
            }

            public WaylandConnection Connection { get; }

            public WlCompositor Compositor { get; }

            public WlShm Shm { get; }

            public XdgWmBase Shell { get; }

            public WlSubcompositor Subcompositor { get; }

            public WlBuffer Buffer (SharedMemory memory)
                => Shm.CreatePool (memory.Descriptor, memory.Size).CreateBuffer (0, 4, 4, 16, WlShmFormat.Argb8888);

            // Takes an xdg_surface that has its role through the handshake and puts a buffer on it.
            public void Map (WlSurface surface, XdgSurface shellSurface, SharedMemory memory)
            {
                shellSurface.Configure += shellSurface.AckConfigure;
                surface.Commit ();
                Connection.Roundtrip ();
                surface.Attach (Buffer (memory), 0, 0);
                surface.Commit ();
                Connection.Roundtrip ();
            }
        }

        private static unsafe SharedMemory Solid (SKColor color)
        {
            var memory = new SharedMemory (64);
            new Span<uint> ((void*) memory.Address, 16).Fill ((uint) color);
            return memory;
        }

        [Fact]
        public unsafe void TheUnusedByteOfAnOpaqueBufferDoesNotMakeItSeeThrough ()
        {
            var client = new RawClient (_host);
            // Wider than a vector, with some over, and the unused byte zero as X programs leave it.
            using var memory = new SharedMemory (19 * 4);
            new Span<uint> ((void*) memory.Address, 19).Fill (0x00ff0000);
            var surface = client.Compositor.CreateSurface ();
            var shellSurface = client.Shell.GetXdgSurface (surface);
            shellSurface.GetToplevel ();
            shellSurface.Configure += shellSurface.AckConfigure;
            surface.Commit ();
            client.Connection.Roundtrip ();

            surface.Attach (client.Shm.CreatePool (memory.Descriptor, memory.Size).CreateBuffer (0, 19, 1, 19 * 4, WlShmFormat.Xrgb8888), 0, 0);
            surface.Commit ();
            client.Connection.Roundtrip ();
            Thread.Sleep (100);

            for (var x = 0; x < 19; x++)
                Assert.Equal (SKColors.Red, _host.Pixel (x, 0));
        }

        [Fact]
        public void ASubsurfaceChangesWithItsParentUntilItIsDesynchronized ()
        {
            var client = new RawClient (_host);
            using var red = Solid (SKColors.Red);
            using var blue = Solid (SKColors.Blue);
            using var lime = Solid (SKColors.Lime);
            var parent = client.Compositor.CreateSurface ();
            var shellSurface = client.Shell.GetXdgSurface (parent);
            shellSurface.GetToplevel ();
            client.Map (parent, shellSurface, red);

            var child = client.Compositor.CreateSurface ();
            var subsurface = client.Subcompositor.GetSubsurface (child, parent);
            subsurface.SetPosition (2, 2);
            void Commit (WlSurface surface, SharedMemory? memory)
            {
                if (memory is not null)
                    surface.Attach (client.Buffer (memory), 0, 0);
                surface.Commit ();
                client.Connection.Roundtrip ();
                // The output is drawn a frame later.
                Thread.Sleep (100);
            }

            Commit (child, blue);
            Assert.Equal (SKColors.Red, _host.Pixel (3, 3));
            Commit (parent, null);
            Assert.Equal (SKColors.Blue, _host.Pixel (3, 3));
            // It may reach outside its parent.
            Assert.Equal (SKColors.Blue, _host.Pixel (5, 5));
            Assert.Equal (SKColors.Red, _host.Pixel (1, 1));

            subsurface.SetDesync ();
            Commit (child, lime);
            Assert.Equal (SKColors.Lime, _host.Pixel (3, 3));

            subsurface.PlaceBelow (parent);
            Commit (parent, null);
            Assert.Equal (SKColors.Red, _host.Pixel (3, 3));
            Assert.Equal (SKColors.Lime, _host.Pixel (5, 5));

            subsurface.Destroy ();
            Commit (parent, null);
            Assert.Equal (background, _host.Pixel (5, 5));
        }

        [Fact]
        public void ASurfaceCannotBeMadeItsOwnAncestor ()
        {
            var client = new RawClient (_host);
            var outer = client.Compositor.CreateSurface ();
            var inner = client.Compositor.CreateSurface ();
            client.Subcompositor.GetSubsurface (inner, outer);

            client.Subcompositor.GetSubsurface (outer, inner);

            Assert.Throws<WaylandProtocolException> (() => client.Connection.Roundtrip (2000));
        }

        [Fact]
        public void ABufferBeforeTheFirstConfigureIsAProtocolError ()
        {
            var client = new RawClient (_host);
            using var memory = new SharedMemory (64);
            var surface = client.Compositor.CreateSurface ();
            client.Shell.GetXdgSurface (surface).GetToplevel ();

            surface.Attach (client.Buffer (memory), 0, 0);
            surface.Commit ();

            Assert.Throws<WaylandProtocolException> (() => client.Connection.Roundtrip (2000));
        }

        [Fact]
        public void AWindowDoesNotOutliveItsSurface ()
        {
            var client = new RawClient (_host);
            using var memory = new SharedMemory (64);
            var surface = client.Compositor.CreateSurface ();
            var shellSurface = client.Shell.GetXdgSurface (surface);
            shellSurface.GetToplevel ();
            client.Map (surface, shellSurface, memory);
            Assert.Equal (1, _host.Invoke (() => _host.Compositor.Toplevels.Count));

            // Out of order: the role objects are still there.
            surface.Destroy ();
            client.Connection.Roundtrip ();

            Assert.Equal (0, _host.Invoke (() => _host.Compositor.Toplevels.Count));
        }

        [Fact]
        public void APopupOfAWindowThatIsNotShownIsDismissed ()
        {
            var client = new RawClient (_host);
            using var memory = new SharedMemory (64);
            var parent = client.Shell.GetXdgSurface (client.Compositor.CreateSurface ());
            parent.GetToplevel ();
            var surface = client.Compositor.CreateSurface ();
            var shellSurface = client.Shell.GetXdgSurface (surface);
            var positioner = client.Shell.CreatePositioner ();
            positioner.SetSize (4, 4);
            positioner.SetAnchorRect (0, 0, 1, 1);
            var popup = shellSurface.GetPopup (parent, positioner);
            var dismissed = false;
            popup.PopupDone += () => dismissed = true;

            client.Map (surface, shellSurface, memory);

            Assert.True (dismissed);
            Assert.Equal (0, _host.Invoke (() => _host.Compositor.Popups.Count));
        }
    }
}
