using System.Drawing;
using Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>
    /// Where a popup goes, relative to its parent's content. The compositor positions it: it hangs from the
    /// bottom left of <see cref="AnchorRectangle"/> by default, and is flipped or slid to stay on screen.
    /// </summary>
    public sealed record PopupPlacement
    {
        /// <summary>The area of the parent the popup belongs to; a point is a rectangle of size 1.</summary>
        public Rectangle AnchorRectangle { get; init; }

        /// <summary>The point of the anchor rectangle the popup is attached to.</summary>
        public Edges Anchor { get; init; } = Edges.Bottom | Edges.Left;

        /// <summary>The direction the popup extends from that point.</summary>
        public Edges Gravity { get; init; } = Edges.Bottom | Edges.Right;

        /// <summary>Added to the resulting position.</summary>
        public Point Offset { get; init; }

        /// <summary>Whether the compositor may move the popup to the other side to keep it visible.</summary>
        public bool AllowFlip { get; init; } = true;

        /// <summary>Whether the compositor may slide the popup along to keep it visible.</summary>
        public bool AllowSlide { get; init; } = true;
    }

    /// <summary>Sides of a rectangle; combine two for a corner.</summary>
    [Flags]
    public enum Edges
    {
        /// <summary>The centre.</summary>
        None = 0,
        /// <summary>Top.</summary>
        Top = 1,
        /// <summary>Bottom.</summary>
        Bottom = 2,
        /// <summary>Left.</summary>
        Left = 4,
        /// <summary>Right.</summary>
        Right = 8
    }

    /// <summary>A menu, drop-down or tooltip attached to another window.</summary>
    public sealed class Popup : Window
    {
        private XdgPopup? _popup;
        private PopupPlacement _placement = new ();
        private Point _pendingPosition;
        private uint _repositionToken;
        private bool _grabbed;

        internal Popup (Window parent) : base (parent.System) => Parent = parent;

        /// <summary>The window the popup belongs to.</summary>
        public Window Parent { get; }

        /// <summary>
        /// Whether the popup takes keyboard focus and is dismissed by a click outside the application, as a
        /// menu is and a tooltip is not. A grab only works when shown in response to a press.
        /// </summary>
        public bool Grabs { get; set; }

        /// <summary>Where to put the popup.</summary>
        public PopupPlacement Placement {
            get => _placement;
            set {
                _placement = value ?? throw new ArgumentNullException (nameof (value));
                Reposition ();
            }
        }

        /// <summary>Where the compositor put it, relative to the parent's content.</summary>
        public Point Position { get; private set; }

        /// <summary>The compositor closed the popup, for example on a click elsewhere.</summary>
        public event Action? Dismissed;

        /// <summary>
        /// The popup was hidden to make way for another grabbing popup: Wayland allows only one chain of
        /// them, each the child of the one before.
        /// </summary>
        public event Action? Displaced;

        private protected override void ValidateShow ()
        {
            if (!Parent.IsVisible)
                throw new InvalidOperationException ("The parent window must be shown first.");
        }

        private protected override void CreateRole (XdgSurface surface)
        {
            // A grab is only legal on a child of a toplevel or of another grabbing popup, and only at the top
            // of the chain. Breaking either rule disconnects the client.
            _grabbed = Grabs && System.InputSeat is not null && (Parent is Toplevel or LayerSurface || Parent is Popup { _grabbed: true });
            if (_grabbed)
                System.MakeWayForGrab (this);

            using var positioner = new Positioner (this);
            _popup = surface.GetPopup (Parent.XdgSurface, positioner.Proxy);
            // A layer surface is no xdg surface: it claims the popup itself.
            (Parent as LayerSurface)?.Adopt (_popup);
            _popup.Configure += (x, y, width, height) => {
                _pendingPosition = new Point (x - Parent.Insets.Left, y - Parent.Insets.Top);
                if (width > 0 && height > 0)
                    ApplySize (new Size (width, height));
            };
            _popup.PopupDone += () => {
                Hide ();
                Dismissed?.Invoke ();
            };

            if (_grabbed) {
                _popup.Grab (System.InputSeat!.Proxy, System.InputSeat.LastPressSerial);
                System.GrabChain.Add (this);
            }

            Parent.Add (this);
        }

        private protected override void DestroyRole ()
        {
            if (_grabbed) {
                // Whatever grabbed after this one has to go first.
                System.CutGrabChain (this);
                _grabbed = false;
            }

            _popup?.Destroy ();
            _popup = null;
            Parent.Remove (this);
        }

        internal void Displace ()
        {
            Hide ();
            Displaced?.Invoke ();
        }

        private protected override void OnConfigure () => Position = _pendingPosition;

        private protected override void OnSizeRequested () => Reposition ();

        // Older compositors cannot move a mapped popup; the new placement applies the next time it is shown.
        private void Reposition ()
        {
            if (_popup is null || _popup.Version < 3)
                return;

            using var positioner = new Positioner (this);
            _popup.Reposition (positioner.Proxy, ++_repositionToken);
        }

        private readonly struct Positioner : IDisposable
        {
            public Positioner (Popup popup)
            {
                var placement = popup.Placement;
                var area = placement.AnchorRectangle;
                var insets = popup.Parent.Insets;

                Proxy = popup.System.WmBase.CreatePositioner ();
                Proxy.SetSize (popup.Size.Width, popup.Size.Height);
                // The protocol rejects an empty anchor rectangle.
                Proxy.SetAnchorRect (area.X + insets.Left, area.Y + insets.Top, Math.Max (1, area.Width), Math.Max (1, area.Height));
                Proxy.SetAnchor ((XdgPositionerAnchor) Convert (placement.Anchor));
                Proxy.SetGravity ((XdgPositionerGravity) Convert (placement.Gravity));
                Proxy.SetOffset (placement.Offset.X, placement.Offset.Y);

                var adjustment = XdgPositionerConstraintAdjustment.None;
                if (placement.AllowFlip)
                    adjustment |= XdgPositionerConstraintAdjustment.FlipX | XdgPositionerConstraintAdjustment.FlipY;
                if (placement.AllowSlide)
                    adjustment |= XdgPositionerConstraintAdjustment.SlideX | XdgPositionerConstraintAdjustment.SlideY;
                Proxy.SetConstraintAdjustment (adjustment);
            }

            public XdgPositioner Proxy { get; }

            public void Dispose () => Proxy.Destroy ();

            // xdg_positioner numbers the eight directions rather than combining flags.
            private static uint Convert (Edges edges) => edges switch {
                Edges.Top => 1,
                Edges.Bottom => 2,
                Edges.Left => 3,
                Edges.Right => 4,
                Edges.Top | Edges.Left => 5,
                Edges.Bottom | Edges.Left => 6,
                Edges.Top | Edges.Right => 7,
                Edges.Bottom | Edges.Right => 8,
                _ => 0
            };
        }
    }
}
