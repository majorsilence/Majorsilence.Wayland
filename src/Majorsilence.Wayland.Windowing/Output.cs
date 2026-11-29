using System.Drawing;
using Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>A connected display.</summary>
    public sealed class Output
    {
        private Point _position;
        private Size _modeSize;
        private int _transform;
        private Point? _logicalPosition;
        private Size? _logicalSize;

        internal Output (uint globalName, WlOutput proxy)
        {
            GlobalName = globalName;
            Proxy = proxy;
            proxy.Geometry += (x, y, _, _, _, _, _, transform) => {
                _position = new Point (x, y);
                _transform = (int) transform;
            };
            proxy.Mode += (flags, width, height, _) => {
                if (flags.HasFlag (WlOutputMode.Current))
                    _modeSize = new Size (width, height);
            };
            proxy.Scale += factor => IntegerScale = Math.Max (1, factor);
            proxy.Name += name => Name = name;
        }

        /// <summary>The connector name, such as <c>DP-1</c>; empty if the compositor does not say.</summary>
        public string Name { get; private set; } = string.Empty;

        /// <summary>The whole-number scale the compositor advertises for this output.</summary>
        public int IntegerScale { get; private set; } = 1;

        /// <summary>The output's area in the compositor's logical coordinates.</summary>
        public Rectangle Bounds => new (_logicalPosition ?? _position, _logicalSize ?? FallbackSize ());

        /// <summary>The panel's resolution in pixels, as rotated.</summary>
        public Size PixelSize => (_transform & 1) != 0 ? new Size (_modeSize.Height, _modeSize.Width) : _modeSize;

        internal uint GlobalName { get; }

        internal WlOutput Proxy { get; }

        internal ZxdgOutputV1? XdgOutput { get; private set; }

        internal void Attach (ZxdgOutputManagerV1 manager)
        {
            XdgOutput = manager.GetXdgOutput (Proxy);
            XdgOutput.LogicalPosition += (x, y) => _logicalPosition = new Point (x, y);
            XdgOutput.LogicalSize += (width, height) => _logicalSize = new Size (width, height);
        }

        // Without xdg-output: the mode, rotated for the 90 and 270 degree transforms, then unscaled.
        private Size FallbackSize ()
        {
            var size = (_transform & 1) != 0 ? new Size (_modeSize.Height, _modeSize.Width) : _modeSize;
            return new Size (size.Width / IntegerScale, size.Height / IntegerScale);
        }
    }
}
