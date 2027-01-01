using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // The desktop around the windows: wallpapers, panels and the like, and the room they leave.
    internal sealed partial class Compositor
    {
        private readonly List<LayerSurface> _layers = new ();
        private LayerSurface? _focusedLayer;

        /// <summary>The panels, menus and the like, oldest first.</summary>
        public IReadOnlyList<LayerSurface> Layers => _layers;

        /// <summary>The part of the output that panels have not reserved: where windows go.</summary>
        public SKRectI WorkArea => PrimaryOutput.WorkArea;

        /// <summary>A panel or the like that the keyboard should go to ahead of any window.</summary>
        private LayerSurface? KeyboardLayer
            => _layers.LastOrDefault (l => l.IsMapped && l.Current.Keyboard == ZwlrLayerSurfaceV1KeyboardInteractivity.Exclusive
                    && l.Current.Layer >= ZwlrLayerShellV1Layer.Top)
                ?? (_focusedLayer is { IsMapped: true } && _focusedLayer.Current.Keyboard != ZwlrLayerSurfaceV1KeyboardInteractivity.None ? _focusedLayer : null);

        /// <summary>A press: the keyboard follows to a panel that takes it on demand, or away from one.</summary>
        public void FocusLayer (LayerSurface? layer)
        {
            _focusedLayer = layer;
            Seat.Refresh ();
        }

        /// <summary>Places every layer surface and works out what room is left on each screen.</summary>
        public void Arrange ()
        {
            foreach (var screen in _outputs)
                Arrange (screen);
            ScheduleFrame ();
        }

        private void Arrange (Output screen)
        {
            var output = screen.Bounds;
            var area = output;
            // Those that reserve room first, from the top layer down; the rest fit into what remains.
            var ordered = _layers.Where (l => l.Output == screen).OrderByDescending (l => l.Current.ExclusiveZone > 0).ThenByDescending (l => l.Current.Layer).ToList ();
            foreach (var layer in ordered) {
                var state = layer.Current;
                var box = Fit (state, state.ExclusiveZone < 0 ? output : area);
                layer.Place (box);
                if (layer.IsMapped && state.ExclusiveZone > 0)
                    area = Reserve (state, area);
            }

            if (area == screen.WorkArea)
                return;

            screen.WorkArea = area;
            foreach (var window in AllToplevels.Where (w => w.Home == screen))
                window.WorkAreaChanged ();
            Retile ();
        }

        /// <summary>A popup made without a parent is given a layer surface as one.</summary>
        public void Adopt (XdgPopup resource, LayerSurface parent)
        {
            if (_orphans.Remove (resource, out var adopt))
                adopt (parent);
        }

        public void Remove (LayerSurface layer)
        {
            _layers.Remove (layer);
            if (_focusedLayer == layer)
                _focusedLayer = null;
            Arrange ();
            Seat.Refresh ();
        }

        private static SKRectI Fit (LayerSurface.State state, SKRectI area)
        {
            var (top, right, bottom, left) = state.Margin;
            var (x, width) = Along (area.Left, area.Width, state.Size.Width, left, right,
                (state.Anchor & ZwlrLayerSurfaceV1Anchor.Left) != 0, (state.Anchor & ZwlrLayerSurfaceV1Anchor.Right) != 0);
            var (y, height) = Along (area.Top, area.Height, state.Size.Height, top, bottom,
                (state.Anchor & ZwlrLayerSurfaceV1Anchor.Top) != 0, (state.Anchor & ZwlrLayerSurfaceV1Anchor.Bottom) != 0);
            return SKRectI.Create (x, y, width, height);

            // One direction: stretched between two anchors, held against one, or centred.
            static (int At, int Length) Along (int start, int space, int wanted, int before, int after, bool nearStart, bool nearEnd)
            {
                var length = wanted > 0 ? wanted : Math.Max (1, space - before - after);
                if (nearStart && nearEnd)
                    return (wanted > 0 ? start + (space - length) / 2 : start + before, length);
                if (nearStart)
                    return (start + before, length);
                if (nearEnd)
                    return (start + space - length - after, length);
                return (start + (space - length) / 2, length);
            }
        }

        // The edge reserved against is the one it is anchored to and whose opposite it is not.
        private static SKRectI Reserve (LayerSurface.State state, SKRectI area)
        {
            var (top, right, bottom, left) = state.Margin;
            var anchor = state.Anchor;
            var horizontal = anchor & (ZwlrLayerSurfaceV1Anchor.Left | ZwlrLayerSurfaceV1Anchor.Right);
            var vertical = anchor & (ZwlrLayerSurfaceV1Anchor.Top | ZwlrLayerSurfaceV1Anchor.Bottom);
            var acrossWidth = horizontal is 0 or (ZwlrLayerSurfaceV1Anchor.Left | ZwlrLayerSurfaceV1Anchor.Right);
            var acrossHeight = vertical is 0 or (ZwlrLayerSurfaceV1Anchor.Top | ZwlrLayerSurfaceV1Anchor.Bottom);
            var zone = state.ExclusiveZone;
            if (acrossWidth && vertical == ZwlrLayerSurfaceV1Anchor.Top)
                area.Top = Math.Min (area.Bottom, area.Top + zone + top);
            else if (acrossWidth && vertical == ZwlrLayerSurfaceV1Anchor.Bottom)
                area.Bottom = Math.Max (area.Top, area.Bottom - zone - bottom);
            else if (acrossHeight && horizontal == ZwlrLayerSurfaceV1Anchor.Left)
                area.Left = Math.Min (area.Right, area.Left + zone + left);
            else if (acrossHeight && horizontal == ZwlrLayerSurfaceV1Anchor.Right)
                area.Right = Math.Max (area.Left, area.Right - zone - right);
            return area;
        }

        private void BindLayerShell (ZwlrLayerShellV1 shell)
        {
            shell.GetLayerSurface += (resource, wlSurface, wlOutput, layer, name) => {
                var surface = Find (wlSurface)!;
                if (surface.Role is not null) {
                    shell.PostError ((uint) ZwlrLayerShellV1Error.Role, "The surface already has a role.");
                    return;
                }

                if (surface.HasBuffer) {
                    shell.PostError ((uint) ZwlrLayerShellV1Error.AlreadyConstructed, "The surface already has a buffer.");
                    return;
                }

                if (layer > ZwlrLayerShellV1Layer.Overlay) {
                    shell.PostError ((uint) ZwlrLayerShellV1Error.InvalidLayer, "There is no such layer.");
                    return;
                }

                var created = new LayerSurface (this, resource, surface, layer) { Name = name, Asked = Find (wlOutput) };
                surface.Role = created;
                _layers.Add (created);
                // Asked for on a screen that has just gone.
                if (wlOutput is not null && created.Asked is null)
                    created.Close ();
            };
        }

        // What is on screen, bottom first.
        private IEnumerable<IShown> Scene ()
        {
            // Nothing but the lock, however it is asked for: to draw, to hit, or to capture.
            return _lock is { } held ? held.Surfaces.Where (s => s.IsMapped) : Unlocked ();
        }

        private IEnumerable<IShown> Unlocked ()
        {
            IEnumerable<IShown> At (ZwlrLayerShellV1Layer layer) => _layers.Where (l => l.IsMapped && l.Current.Layer == layer);

            foreach (var item in At (ZwlrLayerShellV1Layer.Background).Concat (At (ZwlrLayerShellV1Layer.Bottom)))
                yield return item;
            foreach (var window in Stacked ())
                if (!window.Minimized)
                    yield return window;
            // A window that fills a screen covers its panels, while it is in front there.
            foreach (var item in At (ZwlrLayerShellV1Layer.Top))
                if (Toplevels.LastOrDefault (w => !w.Minimized && w.Home == ((LayerSurface) item).Output) is not { IsFullscreen: true })
                    yield return item;
            foreach (var popup in Popups)
                yield return popup;
            foreach (var popup in XPopups)
                yield return popup;
            if (InputMethod.Popup is { IsMapped: true } candidates)
                yield return candidates;
            foreach (var item in At (ZwlrLayerShellV1Layer.Overlay))
                yield return item;
        }
    }
}
