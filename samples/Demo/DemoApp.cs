using System.Drawing;
using Majorsilence.Wayland.Windowing;
using Majorsilence.Wayland.Windowing.Input;
using SkiaSharp;

namespace Demo
{
    internal sealed class DemoApp
    {
        // Hovering one of these boxes shows its cursor.
        private static readonly (string Label, CursorShape Cursor)[] boxes = {
            ("Text", CursorShape.Text), ("Hand", CursorShape.Hand),
            ("Wait", CursorShape.Wait), ("Move", CursorShape.Move)
        };

        private static readonly string[] menu_items = { "Maximize", "Full screen", "Quit" };

        private readonly WindowSystem _system;
        private readonly Toplevel _window;
        private Popup? _menu;
        private int _menuHover = -1;
        private string _typed = string.Empty;
        private string _status = "Type, scroll, right click for a menu.";
        private int _framesDrawn;
        private int _menuFramesDrawn;

        public DemoApp (WindowSystem system)
        {
            _system = system;
            _window = system.CreateToplevel ();
            _window.Title = "Majorsilence.Wayland demo";
            _window.AppId = "com.majorsilence.wayland.demo";
            _window.Size = new Size (520, 340);
            _window.MinimumSize = new Size (360, 240);
            _window.CloseRequested += system.Loop.Stop;
            _window.Render += Draw;
            _window.PointerMoved += OnMove;
            _window.PointerButton += OnButton;
            _window.Scroll += input => Report ($"Scroll {input.DeltaX:0.##}, {input.DeltaY:0.##}");
            _window.Touch += input => Report ($"Touch {input.Id} {input.Phase} at {input.X:0}, {input.Y:0}");
            _window.KeyDown += OnKey;
            _window.FocusChanged += focused => Report (focused ? "Keyboard focus" : "Focus lost");
        }

        public int Run ()
        {
            _window.Show ();
            _system.Loop.Run ();
            return 0;
        }

        public int Smoke ()
        {
            _window.Show ();
            if (!Wait (() => _framesDrawn > 0))
                return Fail ("The window was not drawn.");

            OpenMenu (new Point (40, 40), grab: false);
            if (!Wait (() => _menuFramesDrawn > 0))
                return Fail ("The popup was not drawn.");

            var position = _menu!.Position;
            CloseMenu ();
            // Any protocol error caused by the above arrives before this returns.
            _system.Connection.Roundtrip ();

            Console.WriteLine ($"OK: window {_window.Size.Width}x{_window.Size.Height} at scale {_window.Scale}, "
                + $"{(_window.HasClientDecorations ? "our" : "compositor")} decorations, popup at {position.X},{position.Y}.");
            return 0;

            static int Fail (string message)
            {
                Console.Error.WriteLine (message);
                return 1;
            }
        }

        private bool Wait (Func<bool> condition)
        {
            var deadline = Environment.TickCount64 + 10_000;
            while (!condition () && Environment.TickCount64 < deadline)
                _system.Loop.RunOnce (100);
            return condition ();
        }

        private static SKRect Box (int index) => SKRect.Create (20 + index * 82, 20, 72, 48);

        private void OnMove (PointerMove move)
        {
            var cursor = CursorShape.Default;
            for (var i = 0; i < boxes.Length; i++)
                if (Box (i).Contains ((float) move.X, (float) move.Y))
                    cursor = boxes[i].Cursor;

            if (_window.Cursor != cursor)
                _window.Cursor = cursor;
        }

        private void OnButton (PointerButtonInput input)
        {
            if (!input.Pressed)
                return;

            CloseMenu ();
            if (input.Button == PointerButtonCode.Right)
                OpenMenu (new Point ((int) input.X, (int) input.Y), grab: true);
            else
                Report ($"{input.Button} click at {input.X:0}, {input.Y:0}");
        }

        private void OnKey (KeyInput key)
        {
            if (key.KeySym == 0xff1b)          // Escape
                CloseMenu ();
            else if (key.KeySym == 0xff08)     // Backspace
                _typed = _typed.Length > 0 ? _typed[..^1] : _typed;
            else if (key.Text is not null)
                _typed += key.Text;

            Report ($"Key 0x{key.KeySym:x} {key.Modifiers}{(key.IsRepeat ? " (repeat)" : "")}");
        }

        private void Report (string status)
        {
            _status = status;
            _window.Invalidate ();
        }

        private void OpenMenu (Point at, bool grab)
        {
            var menu = _system.CreatePopup (_window);
            menu.Size = new Size (150, menu_items.Length * 28 + 8);
            menu.Grabs = grab;
            menu.Placement = new PopupPlacement { AnchorRectangle = new Rectangle (at, new Size (1, 1)) };
            menu.Render += DrawMenu;
            menu.Dismissed += CloseMenu;
            menu.KeyDown += OnKey;
            menu.PointerMoved += move => {
                _menuHover = (int) (move.Y - 4) / 28;
                menu.Invalidate ();
            };
            menu.PointerButton += input => {
                if (!input.Pressed)
                    Choose ((int) (input.Y - 4) / 28);
            };
            _menu = menu;
            _menuHover = -1;
            menu.Show ();
        }

        private void CloseMenu ()
        {
            var menu = _menu;
            _menu = null;
            menu?.Dispose ();
        }

        private void Choose (int item)
        {
            CloseMenu ();
            if (item == 0) {
                if (_window.States.HasFlag (ToplevelStates.Maximized))
                    _window.Unmaximize ();
                else
                    _window.Maximize ();
            } else if (item == 1) {
                if (_window.States.HasFlag (ToplevelStates.Fullscreen))
                    _window.Unfullscreen ();
                else
                    _window.Fullscreen ();
            } else if (item == 2) {
                _system.Loop.Stop ();
            }
        }

        private void Draw (Frame frame)
        {
            using var surface = Surface (frame);
            var canvas = surface.Canvas;
            canvas.Clear (new SKColor (0xf8, 0xfa, 0xfc));

            using var paint = new SKPaint { IsAntialias = true };
            using var font = new SKFont (SKTypeface.Default, 15);
            for (var i = 0; i < boxes.Length; i++) {
                paint.Color = new SKColor (0xe2, 0xe8, 0xf0);
                canvas.DrawRoundRect (Box (i), 8, 8, paint);
                paint.Color = SKColors.Black;
                canvas.DrawText (boxes[i].Label, Box (i).MidX, Box (i).MidY + 5, SKTextAlign.Center, font, paint);
            }

            paint.Color = SKColors.Black;
            canvas.DrawText ($"Typed: {_typed}", 20, 110, SKTextAlign.Left, font, paint);
            canvas.DrawText (_status, 20, 140, SKTextAlign.Left, font, paint);
            canvas.DrawText ($"{_window.Size.Width}x{_window.Size.Height} at scale {frame.Scale:0.##}", 20, 170, SKTextAlign.Left, font, paint);
            canvas.Flush ();
            _framesDrawn++;
        }

        private void DrawMenu (Frame frame)
        {
            using var surface = Surface (frame);
            var canvas = surface.Canvas;
            canvas.Clear (SKColors.White);

            using var paint = new SKPaint { IsAntialias = true };
            using var font = new SKFont (SKTypeface.Default, 15);
            for (var i = 0; i < menu_items.Length; i++) {
                if (i == _menuHover) {
                    paint.Color = new SKColor (0xbf, 0xdb, 0xfe);
                    canvas.DrawRect (0, 4 + i * 28, 150, 28, paint);
                }

                paint.Color = SKColors.Black;
                canvas.DrawText (menu_items[i], 12, 23 + i * 28, SKTextAlign.Left, font, paint);
            }

            canvas.Flush ();
            _menuFramesDrawn++;
        }

        // A Skia surface over the frame, scaled so that drawing is in logical units.
        private static SKSurface Surface (Frame frame)
        {
            var info = new SKImageInfo (frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var surface = SKSurface.Create (info, frame.Pixels, frame.Stride)
                ?? throw new InvalidOperationException ("Skia could not draw into the window.");
            surface.Canvas.Scale ((float) frame.Scale);
            return surface;
        }
    }
}
