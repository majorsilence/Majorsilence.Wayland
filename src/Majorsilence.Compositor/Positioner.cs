using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>The rules of an <c>xdg_positioner</c>.</summary>
    internal sealed class Positioner
    {
        private SKSizeI _size;
        private SKRectI? _anchorRectangle;
        private XdgPositionerAnchor _anchor;
        private XdgPositionerGravity _gravity;
        private XdgPositionerConstraintAdjustment _adjustment;
        private SKPointI _offset;

        public Positioner (XdgPositioner resource)
        {
            resource.SetSize += (width, height) => {
                if (width <= 0 || height <= 0)
                    resource.PostError ((uint) XdgPositionerError.InvalidInput, "The size must be positive.");
                else
                    _size = new SKSizeI (width, height);
            };
            resource.SetAnchorRect += (x, y, width, height) => {
                if (width < 0 || height < 0)
                    resource.PostError ((uint) XdgPositionerError.InvalidInput, "The anchor rectangle has a negative size.");
                else
                    _anchorRectangle = SKRectI.Create (x, y, width, height);
            };
            resource.SetAnchor += anchor => _anchor = anchor;
            resource.SetGravity += gravity => _gravity = gravity;
            resource.SetConstraintAdjustment += adjustment => _adjustment = adjustment;
            resource.SetOffset += (x, y) => _offset = new SKPointI (x, y);
        }

        public bool IsComplete => !_size.IsEmpty && _anchorRectangle is not null;

        /// <summary>
        /// Where the popup goes, kept within <paramref name="bounds"/> as far as the rules allow. Both are
        /// relative to the parent's window geometry.
        /// </summary>
        public SKRectI Place (SKRectI bounds)
        {
            var anchor = _anchorRectangle.GetValueOrDefault ();
            // xdg_positioner numbers the directions: top, bottom, left, right, then the corners.
            var (anchorX, anchorY) = Direction ((uint) _anchor);
            var (gravityX, gravityY) = Direction ((uint) _gravity);

            var x = Axis (anchor.Left, anchor.Width, _size.Width, anchorX, gravityX, _offset.X, bounds.Left, bounds.Right,
                _adjustment.HasFlag (XdgPositionerConstraintAdjustment.FlipX), _adjustment.HasFlag (XdgPositionerConstraintAdjustment.SlideX));
            var y = Axis (anchor.Top, anchor.Height, _size.Height, anchorY, gravityY, _offset.Y, bounds.Top, bounds.Bottom,
                _adjustment.HasFlag (XdgPositionerConstraintAdjustment.FlipY), _adjustment.HasFlag (XdgPositionerConstraintAdjustment.SlideY));
            return SKRectI.Create (x, y, _size.Width, _size.Height);
        }

        private static (int X, int Y) Direction (uint value) => value switch {
            1 => (0, -1),
            2 => (0, 1),
            3 => (-1, 0),
            4 => (1, 0),
            5 => (-1, -1),
            6 => (-1, 1),
            7 => (1, -1),
            8 => (1, 1),
            _ => (0, 0)
        };

        private static int Axis (
            int start, int length, int size, int anchor, int gravity, int offset, int low, int high, bool flip, bool slide)
        {
            int At (int side, int direction, int shift)
                => start + (side + 1) * length / 2 + (direction - 1) * size / 2 + shift;

            bool Fits (int at) => at >= low && at + size <= high;

            var position = At (anchor, gravity, offset);
            if (Fits (position))
                return position;

            // A flip is used only if it solves the problem.
            if (flip && Fits (At (-anchor, -gravity, -offset)))
                return At (-anchor, -gravity, -offset);
            // Sliding keeps the start on screen when the popup is larger than the screen.
            if (slide)
                position = Math.Max (low, Math.Min (position, high - size));
            return position;
        }
    }
}
