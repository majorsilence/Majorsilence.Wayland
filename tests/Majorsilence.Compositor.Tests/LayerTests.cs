using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    // Inside the namespace, or the compositor's own types would be found first.
    using LayerSurface = Majorsilence.Wayland.Windowing.LayerSurface;
    using Popup = Majorsilence.Wayland.Windowing.Popup;
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;
    using Window = Majorsilence.Wayland.Windowing.Window;

    public sealed class LayerTests : IDisposable
    {
        private const uint Left = 0x110;
        private static readonly SKColor background = new (0x33, 0x41, 0x55);

        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;

        public LayerTests () => _system = _host.ConnectWindows ();

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private static unsafe void Fill (Window window, SKColor color) => window.Render += frame => {
            for (var y = 0; y < frame.Height; y++)
                new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) color);
        };

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (10);
            }
        }

        private void Shows (int x, int y, SKColor color) => Until (() => _host.Pixel (x, y) == color);

        private LayerSurface Panel (Edges edge = Edges.Top)
        {
            var panel = _system.CreateLayerSurface (Layer.Top, "panel");
            panel.Anchor = edge | Edges.Left | Edges.Right;
            panel.Size = new Size (1, 30);
            panel.ExclusiveZone = 30;
            Fill (panel, SKColors.Blue);
            panel.Show ();
            return panel;
        }

        private Toplevel Window (DecorationMode decorations = DecorationMode.None)
        {
            var window = _system.CreateToplevel ();
            window.Decorations = decorations;
            window.Size = new Size (100, 80);
            Fill (window, SKColors.Red);
            window.Show ();
            return window;
        }

        private void Click (double x, double y) => _host.Do (compositor => {
            compositor.Seat.PointerMoved (x, y);
            compositor.Seat.PointerButton (Left, true);
            compositor.Seat.PointerButton (Left, false);
        });

        [Fact]
        public void APanelSpansTheScreenAndWindowsKeepClearOfIt ()
        {
            var panel = Panel ();
            Until (() => panel.Size == new Size (400, 30));
            Shows (399, 29, SKColors.Blue);

            var window = Window (DecorationMode.Automatic);
            // Below the panel: the title bar, then the contents.
            Shows (0, 58, SKColors.Red);
            Assert.Equal (SKColors.Blue, _host.Pixel (200, 15));

            window.Maximize ();
            Until (() => window.Size == new Size (400, 242));
            Shows (399, 299, SKColors.Red);

            // A taller panel keeps its width while the compositor is told, and the window makes way.
            var sizes = new List<Size> ();
            panel.Resized += sizes.Add;
            panel.Size = new Size (1, 40);
            panel.ExclusiveZone = 40;
            Until (() => window.Size == new Size (400, 232));
            Assert.Equal (new[] { new Size (400, 40) }, sizes);

            // With the panel gone, the window has its room.
            panel.Hide ();
            Until (() => window.Size == new Size (400, 272));
        }

        [Fact]
        public void AFullScreenWindowCoversThePanel ()
        {
            var panel = Panel (Edges.Bottom);
            Shows (200, 299, SKColors.Blue);
            var window = Window ();
            Shows (0, 0, SKColors.Red);

            window.Fullscreen ();
            Until (() => window.Size == new Size (400, 300));
            Shows (200, 299, SKColors.Red);
        }

        [Fact]
        public void AWallpaperLiesUnderEverythingAndIgnoresPanels ()
        {
            Panel ();
            var wallpaper = _system.CreateLayerSurface (Layer.Background, "wallpaper");
            wallpaper.Anchor = Edges.Top | Edges.Bottom | Edges.Left | Edges.Right;
            wallpaper.ExclusiveZone = -1;
            Fill (wallpaper, SKColors.Lime);
            wallpaper.Show ();
            Window ();

            Until (() => wallpaper.Size == new Size (400, 300));
            Shows (399, 299, SKColors.Lime);
            Shows (0, 30, SKColors.Red);
            Shows (0, 0, SKColors.Blue);
        }

        [Fact]
        public void MarginsAndCentringPlaceASurface ()
        {
            var notice = _system.CreateLayerSurface (Layer.Overlay, "notice");
            notice.Anchor = Edges.Top | Edges.Right;
            notice.Margin = new Margins (0, 10, 20, 0);
            notice.Size = new Size (50, 40);
            Fill (notice, SKColors.Yellow);
            notice.Show ();
            Shows (330, 10, SKColors.Yellow);
            Shows (379, 49, SKColors.Yellow);
            Assert.Equal (background, _host.Pixel (380, 10));

            notice.Anchor = Edges.None;
            Shows (175, 130, SKColors.Yellow);
            Shows (330, 10, background);
        }

        [Fact]
        public void TheKeyboardGoesWhereTheSurfaceAsks ()
        {
            var window = Window ();
            Until (() => window.HasFocus);

            var panel = Panel (Edges.Bottom);
            panel.Keyboard = KeyboardInteractivity.OnDemand;
            Shows (200, 299, SKColors.Blue);
            Assert.True (window.HasFocus);

            Click (200, 290);
            Until (() => panel.HasFocus && !window.HasFocus);
            Click (10, 10);
            Until (() => window.HasFocus && !panel.HasFocus);

            // A launcher takes it for as long as it is there.
            var launcher = _system.CreateLayerSurface (Layer.Overlay, "launcher");
            launcher.Keyboard = KeyboardInteractivity.Exclusive;
            launcher.Size = new Size (100, 100);
            Fill (launcher, SKColors.Lime);
            launcher.Show ();
            Until (() => launcher.HasFocus);
            Click (10, 10);
            Shows (200, 150, SKColors.Lime);
            Assert.True (launcher.HasFocus);
            launcher.Hide ();
            Until (() => window.HasFocus);
        }

        [Fact]
        public void APanelCanOpenAMenu ()
        {
            var panel = Panel ();
            Shows (0, 0, SKColors.Blue);

            var menu = _system.CreatePopup (panel);
            menu.Placement = new PopupPlacement { AnchorRectangle = new Rectangle (10, 0, 40, 30) };
            menu.Size = new Size (80, 60);
            Fill (menu, SKColors.Yellow);
            menu.Show ();

            Shows (10, 30, SKColors.Yellow);
            Shows (89, 89, SKColors.Yellow);
        }

        [Fact]
        public void ClientsCanLeaveWithPanelsAndMaximizedWindows ()
        {
            var other = _host.ConnectWindows ();
            var window = Window ();
            window.Maximize ();
            Until (() => window.Size == new Size (400, 300));
            var panel = other.CreateLayerSurface (Layer.Top, "panel");
            panel.Anchor = Edges.Top | Edges.Left | Edges.Right;
            panel.Size = new Size (1, 30);
            panel.ExclusiveZone = 30;
            Fill (panel, SKColors.Blue);
            panel.Show ();
            Until (() => {
                other.Loop.RunOnce (0);
                return window.Size == new Size (400, 270);
            });

            other.Dispose ();

            Until (() => window.Size == new Size (400, 300));
        }
    }
}
