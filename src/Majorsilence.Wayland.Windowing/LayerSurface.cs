using Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>Where a <see cref="LayerSurface"/> sits among the windows.</summary>
    public enum Layer
    {
        /// <summary>Under everything, as a wallpaper is.</summary>
        Background,
        /// <summary>Above the wallpaper, under windows.</summary>
        Bottom,
        /// <summary>Above windows, as a panel usually is. Full screen windows cover it.</summary>
        Top,
        /// <summary>Above everything.</summary>
        Overlay
    }

    /// <summary>Whether a <see cref="LayerSurface"/> takes the keyboard.</summary>
    public enum KeyboardInteractivity
    {
        /// <summary>Never.</summary>
        None,
        /// <summary>Always, while it is shown on the top or overlay layer, as a launcher does.</summary>
        Exclusive,
        /// <summary>When clicked, like a window.</summary>
        OnDemand
    }

    /// <summary>Space left between a <see cref="LayerSurface"/> and the edges it is anchored to.</summary>
    public readonly record struct Margins (int Left, int Top, int Right, int Bottom);

    /// <summary>
    /// Part of the desktop rather than a window: a wallpaper, panel, launcher or notification, placed against
    /// the edges of the screen. Needs a compositor with <c>zwlr_layer_shell_v1</c>.
    /// </summary>
    public sealed class LayerSurface : Window
    {
        private ZwlrLayerSurfaceV1? _layer;
        private Layer _level;
        private Edges _anchor;
        private Margins _margin;
        private int _exclusiveZone;
        private KeyboardInteractivity _keyboard;

        internal LayerSurface (WindowSystem system, Layer layer, string name) : base (system)
        {
            _level = layer;
            Name = name;
        }

        /// <summary>What it is, for the compositor: "panel", "wallpaper" and so on.</summary>
        public string Name { get; }

        /// <summary>Where it sits among the windows. Older compositors apply a change only when next shown.</summary>
        public Layer Layer {
            get => _level;
            set {
                _level = value;
                if (_layer is { Version: >= 2 } layer) {
                    layer.SetLayer ((ZwlrLayerShellV1Layer) value);
                    Apply ();
                }
            }
        }

        /// <summary>
        /// The screen edges it is held against. Anchored to two opposite ones it is stretched between them,
        /// and <see cref="Window.Size"/> follows; anchored to neither it is centred.
        /// </summary>
        public Edges Anchor {
            get => _anchor;
            set {
                _anchor = value;
                SendState ();
            }
        }

        /// <summary>Space between it and the edges it is anchored to.</summary>
        public Margins Margin {
            get => _margin;
            set {
                _margin = value;
                SendState ();
            }
        }

        /// <summary>
        /// How much of the screen, from the edge it is anchored to, windows should leave to it. 0 stays out
        /// of other surfaces' reserved room; -1 ignores it and covers the whole screen, as a wallpaper should.
        /// </summary>
        public int ExclusiveZone {
            get => _exclusiveZone;
            set {
                _exclusiveZone = value;
                SendState ();
            }
        }

        /// <summary>Whether it takes the keyboard.</summary>
        public KeyboardInteractivity Keyboard {
            get => _keyboard;
            set {
                _keyboard = value;
                SendState ();
            }
        }

        /// <summary>The compositor took it away, for example because its screen was unplugged.</summary>
        public event Action? Closed;

        private protected override void ValidateShow ()
        {
            if (System.LayerShell is null)
                throw new NotSupportedException ("The compositor does not offer the layer shell.");
        }

        private protected override void CreateShellSurface (WlSurface surface)
        {
            _layer = System.LayerShell!.GetLayerSurface (surface, null, (ZwlrLayerShellV1Layer) _level, Name);
            _layer.Configure += (serial, width, height) => {
                // Nothing means the size is ours to choose.
                if (width > 0 && height > 0)
                    ApplySize (new ((int) width, (int) height));
                _layer?.AckConfigure (serial);
                Configured ();
            };
            _layer.Closed += () => {
                Hide ();
                Closed?.Invoke ();
            };
            SendRequests ();
        }

        private protected override void DestroyShellSurface ()
        {
            _layer?.Destroy ();
            _layer = null;
        }

        // A stretched side is as long as the compositor made it, whatever is asked.
        private protected override System.Drawing.Size Constrain (System.Drawing.Size requested)
        {
            if (!IsConfigured)
                return requested;

            return new (_anchor.HasFlag (Edges.Left | Edges.Right) ? Size.Width : requested.Width,
                _anchor.HasFlag (Edges.Top | Edges.Bottom) ? Size.Height : requested.Height);
        }

        private protected override void OnSizeRequested () => SendState ();

        internal void Adopt (XdgPopup popup) => _layer!.GetPopup (popup);

        private void SendState ()
        {
            if (_layer is null)
                return;

            SendRequests ();
            Apply ();
        }

        private void SendRequests ()
        {
            var layer = _layer!;
            var stretchedAcross = _anchor.HasFlag (Edges.Left | Edges.Right);
            var stretchedDown = _anchor.HasFlag (Edges.Top | Edges.Bottom);
            layer.SetSize (stretchedAcross ? 0 : (uint) Size.Width, stretchedDown ? 0 : (uint) Size.Height);
            layer.SetAnchor ((ZwlrLayerSurfaceV1Anchor) (uint) _anchor);
            layer.SetMargin (_margin.Top, _margin.Right, _margin.Bottom, _margin.Left);
            layer.SetExclusiveZone (_exclusiveZone);
            // "On demand" is newer than the rest.
            var keyboard = _keyboard == KeyboardInteractivity.OnDemand && layer.Version < 4 ? KeyboardInteractivity.None : _keyboard;
            layer.SetKeyboardInteractivity ((ZwlrLayerSurfaceV1KeyboardInteractivity) keyboard);
        }

        private void Apply () => Surface?.Commit ();
    }
}
