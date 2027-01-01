using System.Diagnostics;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// A compositor with one output that exists only in memory. It belongs to one thread, which calls
    /// <see cref="Dispatch"/>.
    /// </summary>
    internal sealed partial class Compositor : IDisposable
    {
        private const int CascadeStep = 32;

        private readonly WaylandTimer _frame;
        private readonly long _started = Stopwatch.GetTimestamp ();
        private readonly List<Surface> _surfaces = new ();
        private readonly Dictionary<WlSurface, Surface> _bySurface = new ();
        private readonly Dictionary<WlRegion, Region> _regions = new ();
        private readonly Dictionary<XdgToplevel, Toplevel> _windows = new ();
        // Popups made without a parent, waiting for another protocol to name one.
        private readonly Dictionary<XdgPopup, Action<IShown>> _orphans = new ();
        private bool _frameScheduled;
        private int _placed;

        private Wallpaper? _wallpaper;

        /// <param name="width">The output's width, in logical units.</param>
        /// <param name="height">The output's height, in logical units.</param>
        /// <param name="scale">Pixels to a logical unit.</param>
        /// <param name="gpu">What accepts buffers made on the graphics card, if anything.</param>
        /// <param name="composeOnGpu">Whether it also draws the picture.</param>
        /// <param name="pixels">The monitor's mode, where there is one.</param>
        public Compositor (int width = 1280, int height = 720, double scale = 1, IGpu? gpu = null, bool composeOnGpu = false, SKSizeI? pixels = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (width);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (height);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (scale);
            _outputs.Add (new Output (width, height, scale, pixels ?? PixelsFor (width, height, scale)));
            Server = WaylandServer.Create ();
            Server.InitializeSharedMemory ();
            _frame = Server.CreateTimer (Present);
            Server.CreateGlobal<WlCompositor> (6, BindCompositor);
            Offer (PrimaryOutput);
            Server.CreateGlobal<ZxdgOutputManagerV1> (3, BindExtendedOutputs);
            Server.CreateGlobal<XdgWmBase> (6, resource => _ = new Shell (this, resource));
            Server.CreateGlobal<WlSubcompositor> (1, BindSubcompositor);
            Server.CreateGlobal<ZxdgDecorationManagerV1> (1, BindDecorations);
            Server.CreateGlobal<ZwlrLayerShellV1> (4, BindLayerShell);
            Server.CreateGlobal<ZwlrScreencopyManagerV1> (3, BindScreencopy);
            Server.CreateGlobal<ExtSessionLockManagerV1> (1, BindSessionLock);
            Server.CreateGlobal<XdgActivationV1> (1, BindActivation);
            Server.CreateGlobal<XdgToplevelIconManagerV1> (1, BindIcons);
            Server.CreateGlobal<WpViewporter> (1, BindViewporter);
            Server.CreateGlobal<WpFractionalScaleManagerV1> (1, BindFractionalScale);
            Server.CreateGlobal<ZwpIdleInhibitManagerV1> (1, BindIdleInhibit);
            Server.CreateGlobal<XwaylandShellV1> (1, BindXWaylandShell);
            CreateIdleGlobals ();
            CreateDialogGlobals ();
            Server.CreateGlobal<ZwlrGammaControlManagerV1> (1, BindGamma);
            Server.CreateGlobal<WpPresentation> (1, BindPresentation);
            _gpu = gpu;
            Renderer = composeOnGpu ? (IGpuRenderer) gpu! : null;
            if (gpu is not null)
                Server.CreateGlobal<ZwpLinuxDmabufV1> (4, BindDmabuf);
            PrimaryOutput.WorkArea = PrimaryOutput.Bounds;
            Clipboard = new Clipboard (this);
            PrimarySelection = new PrimarySelection (this);
            DataControl = new DataControl (this);
            Bindings = new KeyBindings (this);
            InputMethod = new InputMethod (this);
            Seat = new Seat (this);
            Present ();
        }

        /// <summary>Raised when <see cref="Picture"/> has been drawn again.</summary>
        public event Action? Presented;

        /// <summary>What screen readers have asked of the keyboard.</summary>
        public KeyMonitor KeyMonitor { get; } = new ();

        /// <summary>What can be changed while running, as it was started; see <see cref="Configure"/>.</summary>
        public Majorsilence.Shell.Preferences Machine { get; set; } = new ();

        /// <summary>Puts preferences in force, where there is something that can.</summary>
        public Action<Majorsilence.Shell.Preferences>? Configure { get; set; }

        /// <summary>Draws everything larger or smaller on the same pixels, on every screen.</summary>
        public void SetScale (double scale) => SetScale (_ => scale);

        /// <summary>Changes how large everything is drawn on each screen, whose pixels stay as they are.</summary>
        public void SetScale (Func<Output, double> scale)
        {
            var scales = _outputs.ToDictionary (o => o, scale);
            if (_outputs.All (o => o.Scale == scales[o]))
                return;

            var units = XUnits;
            foreach (var output in _outputs)
                output.Scale = scales[output];
            foreach (var surface in _surfaces)
                surface.TellScale ();

            ChangeOutputs (() => {
                foreach (var output in _outputs)
                    output.Resize ((int) Math.Round (output.Pixels.Width / output.Scale), (int) Math.Round (output.Pixels.Height / output.Scale), output.Pixels);
            });
            RescaleX11 (units);
        }

        /// <summary>A key has changed the volume or the brightness; see <see cref="Adjust"/>.</summary>
        public event Action<Majorsilence.Shell.LevelKind, int?>? Adjusted;

        /// <summary>For whoever shows it. May be called from any thread.</summary>
        public void Adjust (Majorsilence.Shell.LevelKind kind, int? percent = null) => Adjusted?.Invoke (kind, percent);

        public WaylandServer Server { get; }

        public Seat Seat { get; }

        public InputMethod InputMethod { get; }

        /// <summary>Where cursors asked for by shape come from. Disposed with the compositor.</summary>
        public CursorTheme Cursors { get; set; } = new ();

        public Clipboard Clipboard { get; }

        public PrimarySelection PrimarySelection { get; }

        public DataControl DataControl { get; }

        public KeyBindings Bindings { get; }

        /// <summary>What is on the first screen, as of the last frame. Replaced when the screen changes size.</summary>
        public SKBitmap Picture => PictureOf (PrimaryOutput);

        /// <summary>What is on a screen, as of the last frame. Replaced when the screen changes size.</summary>
        public SKBitmap PictureOf (Output output)
        {
            // Drawn on the GPU, it is only fetched when somebody wants it.
            var picture = output.TakePicture ();
            if (output.Stale) {
                if (Renderer is null) {
                    Repaint (output);
                } else {
                    output.Stale = false;
                    Render (output, picture, cursor: true);
                    Painted?.Invoke (output, new Damage ());
                }
            }

            return picture;
        }

        /// <summary>Drawn under everything, if anything is. Disposed with the compositor.</summary>
        /// <summary>Puts the picture chosen in the desktop's settings behind everything.</summary>
        public Action<string>? ChooseWallpaper { get; set; }

        public Wallpaper? Wallpaper {
            get => _wallpaper;
            set {
                _wallpaper?.Dispose ();
                _wallpaper = value;
                ScheduleFrame ();
            }
        }

        /// <summary>What draws the picture when the GPU does, or null when it is drawn in memory.</summary>
        public IGpuRenderer? Renderer { get; }

        /// <summary>The popups on screen, in the order they appeared.</summary>
        public List<Popup> Popups { get; } = new ();

        public void Dispatch (int timeoutMilliseconds = -1) => Server.Dispatch (timeoutMilliseconds);

        public Region? Find (WlRegion resource) => _regions.GetValueOrDefault (resource);

        public Surface? Find (WlSurface resource) => _bySurface.GetValueOrDefault (resource);

        /// <summary>The topmost popup that has taken input for itself, if any.</summary>
        public Popup? Grab => IsLocked ? null : Popups.LastOrDefault (p => p.Grabbed);

        /// <summary>Where the keyboard belongs: an open menu, or else the active window.</summary>
        public Surface? KeyboardTarget => IsLocked ? LockTarget : Grab?.Surface ?? KeyboardLayer?.Surface ?? Active?.Surface;

        /// <summary>Closes every menu that holds the grab.</summary>
        public void DismissGrab () => Popups.FirstOrDefault (p => p.Grabbed)?.Dismiss ();

        /// <summary>Raises a window, bringing it back if it was put away, and gives it the keyboard.</summary>
        public void Activate (Toplevel window)
        {
            if (!Toplevels.Contains (window))
                return;

            window = Blocking (window);
            if (Active == window)
                return;

            var previous = Active;
            RaiseParents (window);
            Toplevels.Remove (window);
            Toplevels.Add (window);
            if (window.Minimized) {
                window.Minimized = false;
                // Coming back into view it arrives again. Only being given the keyboard, it stays as it is.
                if (Effects)
                    window.Appeared = Stopwatch.GetTimestamp ();
                window.Surface.EnterOutput ();
                Retile ();
            }

            previous?.Configure ();
            window.Configure ();
            Seat.Refresh ();
            ScheduleFrame ();
        }

        /// <summary>The topmost surface that takes input at a point of the output.</summary>
        public Surface? SurfaceAt (double x, double y) => At (x, y).Surface;

        /// <summary>What is at a point: a client's surface, or the frame the compositor drew around a window.</summary>
        public (Surface? Surface, Toplevel? Framed, FramePart Part, XdgToplevelResizeEdge Edges) At (double x, double y)
        {
            foreach (var item in Scene ().Reverse ()) {
                var origin = item.Origin;
                if (item.Surface.At ((int) Math.Floor (x - origin.X), (int) Math.Floor (y - origin.Y)) is { } hit)
                    return (hit, null, FramePart.None, default);

                if (item is Toplevel toplevel && toplevel.FrameAt (x, y) is { Part: not FramePart.None } frame)
                    return (null, toplevel, frame.Part, frame.Edges);
            }

            return default;
        }

        /// <summary>Keeps a popup made without a parent until one is named.</summary>
        public void AwaitParent (XdgPopup resource, Action<IShown> adopt)
        {
            _orphans[resource] = adopt;
            resource.Destroyed += () => _orphans.Remove (resource);
        }

        public Toplevel? Find (XdgToplevel resource) => _windows.GetValueOrDefault (resource);

        /// <summary>Remembers which window a client's object stands for.</summary>
        public void Register (XdgToplevel resource, Toplevel window)
        {
            _windows[resource] = window;
            resource.Destroyed += () => _windows.Remove (resource);
        }

        /// <summary>Where the top left of a window's surface is on the output.</summary>
        public SKPointI OriginOf (Surface surface)
        {
            if (surface.Role is Subsurface { Parent: { } parent } child) {
                var origin = OriginOf (parent);
                return new SKPointI (origin.X + child.Position.X, origin.Y + child.Position.Y);
            }

            return surface.Role switch {
                IWindowRole role => role.Window?.Origin ?? (role as XWayland.XSurface)?.Popup?.Origin ?? default,
                LayerSurface layer => layer.Origin,
                InputPopup candidates => candidates.Origin,
                _ => default
            };
        }

        /// <summary>Where applications' windows were; without it every new window is placed afresh.</summary>
        public WindowMemory? Memory { get; set; }

        /// <summary>Where the next new window goes.</summary>
        public SKPointI NextPosition ()
        {
            // On the screen the pointer is on.
            var area = OutputAt (Seat.PointerPosition).WorkArea;
            var step = CascadeStep * (_placed++ % 8);
            return new SKPointI (area.Left + step, area.Top + step);
        }

        // The newest window is the active one; the others are told they no longer are.
        public void Map (Toplevel window)
        {
            CloseAssist ();
            var previous = Active;
            // Those that name themselves only now are put in their place here.
            window.Recall ();
            Toplevels.Add (window);
            if (Effects)
                window.Appeared = Stopwatch.GetTimestamp ();
            Retile ();
            previous?.Configure ();
            window.Configure ();
            window.CentreOnParent ();
            window.Settle ();
            window.Surface.EnterOutput ();
            Seat.Refresh ();
            ScheduleFrame ();
        }

        public void Unmap (Toplevel window)
        {
            var list = _workspaces.FirstOrDefault (w => w.Contains (window));
            if (list is null)
                return;

            CloseAssist ();
            var wasActive = list[^1] == window;
            window.RememberPlace ();
            list.Remove (window);
            ForgetTile (window);
            // Its dialogs belong to whatever it belonged to.
            foreach (var child in AllToplevels.Where (t => t.Parent == window).ToArray ())
                child.Parent = window.Parent;
            Retile ();
            if (wasActive && list == Toplevels)
                Active?.Configure ();
            Seat.Refresh ();
            ScheduleFrame ();
        }

        /// <summary>Gives the first screen another size, in logical units.</summary>
        public void Resize (int width, int height, SKSizeI? pixels = null) => Resize (PrimaryOutput, width, height, pixels);

        /// <summary>Gives a screen another size, in logical units.</summary>
        public void Resize (Output output, int width, int height, SKSizeI? pixels = null)
        {
            var size = pixels ?? PixelsFor (width, height, output.Scale);
            if (width != output.Width || height != output.Height || size != output.Pixels)
                ChangeOutputs (() => output.Resize (width, height, size));
        }

        public void Dispose ()
        {
            Server.Dispose ();
            foreach (var surface in _surfaces.ToArray ())
                surface.Dispose ();
            _gpu?.Dispose ();
            Cursors.Dispose ();
            _wallpaper?.Dispose ();
            foreach (var output in _outputs)
                output.DropPicture ();
        }

        private static SKSizeI PixelsFor (int width, int height, double scale)
            => new (checked ((int) Math.Round (width * scale, MidpointRounding.AwayFromZero)), checked ((int) Math.Round (height * scale, MidpointRounding.AwayFromZero)));

        internal static SKBitmap NewPicture (SKSizeI pixels)
            => new (new SKImageInfo (pixels.Width, pixels.Height, SKColorType.Bgra8888, SKAlphaType.Premul));

        private void BindCompositor (WlCompositor compositor)
        {
            compositor.CreateRegion += resource => {
                var region = new Region ();
                _regions[resource] = region;
                resource.Destroyed += () => _regions.Remove (resource);
                resource.Add += (x, y, width, height) => Change (x, y, width, height, add: true);
                resource.Subtract += (x, y, width, height) => Change (x, y, width, height, add: false);

                void Change (int x, int y, int width, int height, bool add)
                {
                    if (!region.Change (x, y, width, height, add))
                        resource.Client.PostNoMemory ();
                }
            };
            compositor.CreateSurface += resource => {
                var surface = new Surface (this, resource);
                _surfaces.Add (surface);
                _bySurface[resource] = surface;
                resource.Destroyed += () => {
                    _surfaces.Remove (surface);
                    _bySurface.Remove (resource);
                    // A window must not outlive its surface, in whatever order the client lets them go.
                    (surface.Role as ShellSurface)?.Detach ();
                    (surface.Role as XWayland.XSurface)?.Manager.Gone (surface);
                    (surface.Role as Subsurface)?.Remove ();
                    (surface.Role as InputPopup)?.Gone ();
                    if (surface.Role is LayerSurface layer)
                        layer.Gone ();
                    if (surface.Role is LockSurface locking)
                        locking.Gone ();
                    foreach (var child in surface.PendingStack.Where (s => s != surface).ToArray ())
                        (child.Role as Subsurface)?.Remove ();
                    Seat.Forget (surface);
                    surface.Dispose ();
                    ScheduleFrame ();
                };
            };
        }

        private void BindDecorations (ZxdgDecorationManagerV1 manager)
            => manager.GetToplevelDecoration += (decoration, toplevel) => (_windows.GetValueOrDefault (toplevel) as XdgWindow)?.Decorate (decoration);

        private void BindSubcompositor (WlSubcompositor subcompositor)
        {
            subcompositor.GetSubsurface += (created, wlSurface, wlParent) => {
                var surface = Find (wlSurface)!;
                var parent = Find (wlParent)!;
                if (surface.Role is not null) {
                    subcompositor.PostError ((uint) WlSubcompositorError.BadSurface, "The surface already has a role.");
                    return;
                }

                // A tree, not a loop.
                if (parent.Root == surface) {
                    subcompositor.PostError ((uint) WlSubcompositorError.BadParent, "A surface cannot be inside itself.");
                    return;
                }

                surface.Role = new Subsurface (this, created, surface, parent);
            };
        }

        /// <summary>Draws a screen into a bitmap of its size.</summary>
        private void Render (Output output, SKBitmap target, bool cursor)
        {
            if (Renderer is null) {
                using var canvas = new SKCanvas (target);
                Paint (output, canvas, cursor);
                return;
            }

            using var surface = Renderer.CreateSurface (target.Width, target.Height);
            surface?.Canvas.Clear ();
            if (surface is not null)
                Paint (output, surface.Canvas, cursor);
            if (surface is null || !surface.ReadPixels (target.Info, target.GetPixels (), target.RowBytes, 0, 0))
                Console.Error.WriteLine ("The picture could not be read from the GPU.");
        }

        private static readonly double[] Zooms = [1, 1.5, 2, 3, 4, 6];

        /// <summary>How much the screen is magnified about the pointer: 1 for not at all.</summary>
        public double Zoom { get; private set; } = 1;

        /// <summary>A step more magnified (1) or less (-1).</summary>
        public void Magnify (int way)
        {
            var next = Zooms[Math.Clamp (Array.IndexOf (Zooms, Zoom) + way, 0, Zooms.Length - 1)];
            if (next == Zoom)
                return;

            Zoom = next;
            ScheduleFrame ();
        }

        private Output? _drawn;

        /// <summary>The screen being drawn, whose pixels what is drawn should fit.</summary>
        public Output Drawn => _drawn ?? PrimaryOutput;

        /// <summary>Draws a screen, at its scale.</summary>
        public void Paint (Output output, SKCanvas canvas, bool cursor)
        {
            _drawn = output;
            try {
                PaintDrawn (output, canvas, cursor);
            } finally {
                _drawn = null;
            }
        }

        // With a region, only that of it is wanted, and the canvas is held to it. What is hidden is then left out.
        private void PaintDrawn (Output output, SKCanvas canvas, bool cursor, SKRegion? region = null)
        {
            var scale = (float) output.Scale;
            canvas.Save ();
            canvas.Clear (IsLocked ? SKColors.Black : new SKColor (0x33, 0x41, 0x55));
            if (IsBlanked) {
                canvas.Clear (SKColors.Black);
                canvas.Restore ();
                return;
            }

            // The point under the pointer stays where it is, so what is pointed at is what is clicked. Other
            // screens stay as they are.
            if (Zoom > 1 && Seat is not null && OutputAt (Seat.PointerPosition) == output) {
                var (x, y) = (Seat.Position.X - output.Location.X, Seat.Position.Y - output.Location.Y);
                var about = (float) (Zoom - 1) * scale;
                canvas.Translate (-(float) x * about, -(float) y * about);
                canvas.Scale ((float) Zoom);
            }

            // Magnified, what hides what is not where it says it is.
            var uncovered = region is not null && Zoom <= 1 ? Uncovered (Scene ().ToList (), output, region) : null;
            if (!IsLocked && (uncovered is null || !region!.IsEmpty)) {
                canvas.Save ();
                if (uncovered is not null)
                    canvas.ClipRegion (region!);
                _wallpaper?.Draw (canvas, output.Pixels, output.Scale, keep: Renderer is null);
                canvas.Restore ();
            }

            canvas.Scale (scale);
            canvas.Translate (-output.Location.X, -output.Location.Y);
            if (uncovered is null)
                foreach (var item in Scene ())
                    item.Draw (canvas);
            else
                foreach (var (item, seen) in uncovered) {
                    using (seen) {
                        if (seen.IsEmpty)
                            continue;

                        canvas.Save ();
                        canvas.ClipRegion (seen);
                        item.Draw (canvas);
                        canvas.Restore ();
                    }
                }
            if (!IsLocked) {
                DrawSnapping (canvas);
                DrawArea (canvas);
            }
            if (cursor)
                Seat?.DrawCursor (canvas);
            canvas.Restore ();
        }

        private void Present ()
        {
            _frameScheduled = false;
            var begun = Stopwatch.GetTimestamp ();
            CountFrame ();
            _frames++;
            // Whatever moved has asked for this frame.
            foreach (var surface in _surfaces)
                surface.FollowOutputs ();
            ShownAtOnce ();
            foreach (var output in _outputs) {
                if (Renderer is null)
                    Repaint (output);
                else
                    output.Stale = true;
            }

            RestAfter (begun);
            // Every client that asked is told to draw its next frame.
            var time = (uint) Stopwatch.GetElapsedTime (_started).TotalMilliseconds;
            // Those out of sight are not: they can rest until they are shown.
            foreach (var surface in _surfaces)
                // Nothing need draw for a dark screen.
                if (!IsBlanked && !IsHidden (surface))
                    surface.FrameDone (time);

            // Surfaces can appear and go under a pointer that is not moving. Not while being constructed.
            Seat?.Refresh ();
            Presented?.Invoke ();
            CompleteWaiting ();
            ConfirmLock ();
        }
    }
}
