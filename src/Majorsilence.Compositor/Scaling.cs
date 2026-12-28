using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // viewporter and fractional-scale: a client hears that a logical unit is, say, one and a quarter pixels,
    // draws a buffer of just that size, and says how large it is to appear.
    internal sealed partial class Compositor
    {
        private void BindViewporter (WpViewporter viewporter)
        {
            viewporter.GetViewport += (viewport, wlSurface) => {
                var surface = Find (wlSurface)!;
                if (surface.Viewport is { IsDestroyed: false }) {
                    viewporter.PostError ((uint) WpViewporterError.ViewportExists, "The surface already has a viewport.");
                    return;
                }

                surface.Viewport = viewport;
                viewport.SetSource += (x, y, width, height) => {
                    if (!Gone ()) {
                        if (x == -1 && y == -1 && width == -1 && height == -1)
                            surface.SetSource (null);
                        else if (x < 0 || y < 0 || width <= 0 || height <= 0)
                            viewport.PostError ((uint) WpViewportError.BadValue, "The source rectangle is not one.");
                        else
                            surface.SetSource (SKRect.Create ((float) x, (float) y, (float) width, (float) height));
                    }
                };
                viewport.SetDestination += (width, height) => {
                    if (!Gone ()) {
                        if (width == -1 && height == -1)
                            surface.SetDestination (null);
                        else if (width <= 0 || height <= 0 || width > Surface.MaxSize || height > Surface.MaxSize)
                            viewport.PostError ((uint) WpViewportError.BadValue, "The destination size is not one.");
                        else
                            surface.SetDestination (new SKSizeI (width, height));
                    }
                };
                viewport.Destroyed += () => {
                    surface.Viewport = null;
                    surface.SetSource (null);
                    surface.SetDestination (null);
                };

                bool Gone ()
                {
                    var gone = surface.Resource.IsDestroyed;
                    if (gone)
                        viewport.PostError ((uint) WpViewportError.NoSurface, "The surface has been destroyed.");
                    return gone;
                }
            };
        }

        private void BindFractionalScale (WpFractionalScaleManagerV1 manager)
        {
            manager.GetFractionalScale += (scaling, wlSurface) => {
                var surface = Find (wlSurface)!;
                if (surface.FractionalScale is { IsDestroyed: false }) {
                    manager.PostError ((uint) WpFractionalScaleManagerV1Error.FractionalScaleExists, "The surface already has one.");
                    return;
                }

                surface.FractionalScale = scaling;
                scaling.PreferredScale ((uint) Math.Round (PrimaryOutput.Scale * 120));
            };
        }
    }
}
