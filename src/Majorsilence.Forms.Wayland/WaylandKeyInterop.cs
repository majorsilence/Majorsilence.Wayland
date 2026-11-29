using Majorsilence.Forms.Backends;
using Majorsilence.Wayland.Windowing;
using Majorsilence.Wayland.Windowing.Input;
using CursorType = Majorsilence.Forms.Backends.CursorType;
using MF = Majorsilence.Forms;
using WindowEdge = Majorsilence.Forms.Backends.WindowEdge;

namespace Majorsilence.Forms.Wayland
{
    // XKB keysyms and evdev codes to the WinForms enums, which use Windows virtual key values.
    internal static class WaylandKeyInterop
    {
        public static MF.Keys ToKeys (uint keySym, uint keyCode)
        {
            // Letters follow the layout; a layout without Latin letters falls back to the key's position.
            if (keySym is >= 'a' and <= 'z')
                return MF.Keys.A + (int) (keySym - 'a');
            if (keySym is >= 'A' and <= 'Z')
                return MF.Keys.A + (int) (keySym - 'A');

            // The digit row, whatever Shift or the layout turns it into.
            if (keyCode is >= 2 and <= 10)
                return MF.Keys.D1 + (int) (keyCode - 2);
            if (keyCode == 11)
                return MF.Keys.D0;

            if (keySym is >= 0xffb0 and <= 0xffb9)          // keypad digits
                return MF.Keys.NumPad0 + (int) (keySym - 0xffb0);
            if (keySym is >= 0xffbe and <= 0xffd5)          // F1 to F24
                return MF.Keys.F1 + (int) (keySym - 0xffbe);

            var special = keySym switch {
                0xff08 => MF.Keys.Back,
                0xff09 or 0xfe20 => MF.Keys.Tab,            // the second is Shift+Tab
                0xff0d or 0xff8d => MF.Keys.Return,
                0xff13 => MF.Keys.Pause,
                0xff14 => MF.Keys.Scroll,
                0xff1b => MF.Keys.Escape,
                0xff50 or 0xff95 => MF.Keys.Home,
                0xff51 or 0xff96 => MF.Keys.Left,
                0xff52 or 0xff97 => MF.Keys.Up,
                0xff53 or 0xff98 => MF.Keys.Right,
                0xff54 or 0xff99 => MF.Keys.Down,
                0xff55 or 0xff9a => MF.Keys.PageUp,
                0xff56 or 0xff9b => MF.Keys.PageDown,
                0xff57 or 0xff9c => MF.Keys.End,
                0xff63 or 0xff9e => MF.Keys.Insert,
                0xffff or 0xff9f => MF.Keys.Delete,
                0xff61 => MF.Keys.PrintScreen,
                0xff67 => MF.Keys.Apps,
                0xff7f => MF.Keys.NumLock,
                0xffaa => MF.Keys.Multiply,
                0xffab => MF.Keys.Add,
                0xffad => MF.Keys.Subtract,
                0xffae => MF.Keys.Decimal,
                0xffaf => MF.Keys.Divide,
                0xffe1 or 0xffe2 => MF.Keys.ShiftKey,
                0xffe3 or 0xffe4 => MF.Keys.ControlKey,
                0xffe5 => MF.Keys.CapsLock,
                0xffe9 or 0xffea => MF.Keys.Menu,
                0xffeb => MF.Keys.LWin,
                0xffec => MF.Keys.RWin,
                ' ' => MF.Keys.Space,
                _ => MF.Keys.None
            };
            if (special != MF.Keys.None)
                return special;

            // By position: punctuation, then letters for non-Latin layouts.
            return keyCode switch {
                12 => MF.Keys.OemMinus,
                13 => MF.Keys.Oemplus,
                16 => MF.Keys.Q, 17 => MF.Keys.W, 18 => MF.Keys.E, 19 => MF.Keys.R, 20 => MF.Keys.T,
                21 => MF.Keys.Y, 22 => MF.Keys.U, 23 => MF.Keys.I, 24 => MF.Keys.O, 25 => MF.Keys.P,
                26 => MF.Keys.OemOpenBrackets,
                27 => MF.Keys.OemCloseBrackets,
                30 => MF.Keys.A, 31 => MF.Keys.S, 32 => MF.Keys.D, 33 => MF.Keys.F, 34 => MF.Keys.G,
                35 => MF.Keys.H, 36 => MF.Keys.J, 37 => MF.Keys.K, 38 => MF.Keys.L,
                39 => MF.Keys.OemSemicolon,
                40 => MF.Keys.OemQuotes,
                41 => MF.Keys.Oemtilde,
                43 => MF.Keys.OemPipe,
                44 => MF.Keys.Z, 45 => MF.Keys.X, 46 => MF.Keys.C, 47 => MF.Keys.V, 48 => MF.Keys.B,
                49 => MF.Keys.N, 50 => MF.Keys.M,
                51 => MF.Keys.Oemcomma,
                52 => MF.Keys.OemPeriod,
                53 => MF.Keys.OemQuestion,
                _ => MF.Keys.None
            };
        }

        public static MF.Keys ToKeys (Modifiers modifiers)
        {
            var keys = MF.Keys.None;
            if ((modifiers & Modifiers.Shift) != 0)
                keys |= MF.Keys.Shift;
            if ((modifiers & Modifiers.Control) != 0)
                keys |= MF.Keys.Control;
            if ((modifiers & Modifiers.Alt) != 0)
                keys |= MF.Keys.Alt;
            return keys;
        }

        public static MF.MouseButtons ToButton (PointerButtonCode button) => button switch {
            PointerButtonCode.Left => MF.MouseButtons.Left,
            PointerButtonCode.Right => MF.MouseButtons.Right,
            PointerButtonCode.Middle => MF.MouseButtons.Middle,
            PointerButtonCode.Back => MF.MouseButtons.XButton1,
            PointerButtonCode.Forward => MF.MouseButtons.XButton2,
            _ => MF.MouseButtons.None
        };

        public static MF.MouseButtons ToButtons (PointerButtons buttons)
        {
            var result = MF.MouseButtons.None;
            if ((buttons & PointerButtons.Left) != 0)
                result |= MF.MouseButtons.Left;
            if ((buttons & PointerButtons.Right) != 0)
                result |= MF.MouseButtons.Right;
            if ((buttons & PointerButtons.Middle) != 0)
                result |= MF.MouseButtons.Middle;
            if ((buttons & PointerButtons.Back) != 0)
                result |= MF.MouseButtons.XButton1;
            if ((buttons & PointerButtons.Forward) != 0)
                result |= MF.MouseButtons.XButton2;
            return result;
        }

        public static CursorShape ToShape (CursorType cursor) => cursor switch {
            CursorType.AppStarting => CursorShape.Progress,
            CursorType.Wait => CursorShape.Wait,
            CursorType.Cross => CursorShape.Crosshair,
            CursorType.Hand => CursorShape.Hand,
            CursorType.Help => CursorShape.Help,
            CursorType.Ibeam => CursorShape.Text,
            CursorType.No => CursorShape.NotAllowed,
            CursorType.UpArrow => CursorShape.ResizeNorth,
            CursorType.SizeAll or CursorType.DragMove => CursorShape.Move,
            CursorType.SizeNorthSouth or CursorType.TopSide or CursorType.BottomSide => CursorShape.ResizeVertical,
            CursorType.SizeWestEast or CursorType.LeftSide or CursorType.RightSide => CursorShape.ResizeHorizontal,
            CursorType.TopLeftCorner or CursorType.BottomRightCorner => CursorShape.ResizeFallingDiagonal,
            CursorType.TopRightCorner or CursorType.BottomLeftCorner => CursorShape.ResizeRisingDiagonal,
            CursorType.None => CursorShape.Hidden,
            _ => CursorShape.Default
        };

        public static ResizeEdge ToEdge (WindowEdge edge) => edge switch {
            WindowEdge.North => ResizeEdge.Top,
            WindowEdge.NorthEast => ResizeEdge.TopRight,
            WindowEdge.East => ResizeEdge.Right,
            WindowEdge.SouthEast => ResizeEdge.BottomRight,
            WindowEdge.South => ResizeEdge.Bottom,
            WindowEdge.SouthWest => ResizeEdge.BottomLeft,
            WindowEdge.West => ResizeEdge.Left,
            _ => ResizeEdge.TopLeft
        };

        public static TextPurpose ToPurpose (TextInputKind kind) => kind switch {
            TextInputKind.Multiline => TextPurpose.Multiline,
            TextInputKind.Password => TextPurpose.Password,
            TextInputKind.Email => TextPurpose.Email,
            TextInputKind.Number => TextPurpose.Number,
            TextInputKind.Url => TextPurpose.Url,
            TextInputKind.Phone => TextPurpose.Phone,
            TextInputKind.Pin => TextPurpose.Pin,
            _ => TextPurpose.Normal
        };
    }
}
