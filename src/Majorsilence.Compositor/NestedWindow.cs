using System.Drawing;
using Majorsilence.Wayland.Windowing;
using Majorsilence.Wayland.Windowing.Input;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// Shows the compositor's output in a window on another desktop, and gives its clients that window's
    /// input. One thread serves both sides.
    /// </summary>
    internal sealed class NestedWindow : IDisposable
    {
        private readonly Compositor _compositor;
        private readonly WindowSystem _desktop;
        private readonly Majorsilence.Wayland.Windowing.Toplevel _window;

        public NestedWindow (Compositor compositor, WindowSystem desktop)
        {
            _compositor = compositor;
            _desktop = desktop;
            _window = desktop.CreateToplevel ();
            _window.Title = "Majorsilence.Compositor";
            _window.AppId = "com.majorsilence.compositor";
            _window.Size = new Size (compositor.Output.Width, compositor.Output.Height);
            _window.Resizable = false;
            _window.Render += Draw;
            _window.CloseRequested += desktop.Loop.Stop;
            compositor.Presented += _window.Invalidate;

            var seat = compositor.Seat;
            if (desktop.Keymap is { } keymap)
                seat.SetKeymap (keymap);
            desktop.KeymapReceived += map => seat.SetKeymap (map);
            desktop.ModifiersReceived += seat.Modifiers;
            _window.PointerMoved += move => Pointer (move.X, move.Y);
            _window.PointerLeft += seat.PointerLeft;
            _window.PointerButton += input => {
                seat.PointerMoved (input.X, input.Y);
                seat.PointerButton ((uint) input.Button, input.Pressed);
            };
            _window.Scroll += input => seat.PointerScroll (input.DeltaX, input.DeltaY);
            _window.KeyDown += key => {
                // Each client repeats held keys itself.
                if (!key.IsRepeat)
                    seat.Key (key.KeyCode, true);
            };
            _window.KeyUp += key => seat.Key (key.KeyCode, false);
            _window.FocusChanged += focused => {
                if (!focused)
                    seat.KeyboardLost ();
            };

            desktop.Loop.Watched = (compositor.Server.FileDescriptor, () => compositor.Dispatch (0));
            _window.Show ();
        }

        public void Dispose ()
        {
            _desktop.Loop.Watched = null;
            _compositor.Presented -= _window.Invalidate;
            _window.Dispose ();
        }

        private void Pointer (double x, double y)
        {
            _compositor.Seat.PointerMoved (x, y);
            // The desktop's cursor stands in wherever no client draws one.
            _window.Cursor = _compositor.Seat.ClientCursor ? CursorShape.Hidden : CursorShape.Default;
        }

        private void Draw (Frame frame)
        {
            var info = new SKImageInfo (frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create (info, frame.Pixels, frame.Stride);
            if (surface is null)
                return;

            using var picture = SKImage.FromPixels (_compositor.Picture.PeekPixels ());
            surface.Canvas.DrawImage (picture, SKRect.Create (frame.Width, frame.Height), SKSamplingOptions.Default);
            surface.Canvas.Flush ();
        }
    }
}
