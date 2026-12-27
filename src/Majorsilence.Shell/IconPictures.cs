using System.Runtime.InteropServices;
using SkiaSharp;

namespace Majorsilence.Shell
{
    /// <summary>
    /// An icon's file as pixels. Skia reads the PNG ones; the SVG ones are drawn by librsvg, where the system
    /// has it.
    /// </summary>
    internal static partial class IconPictures
    {
        private const int Side = 64;

        public static SKBitmap? Load (string path)
        {
            if (!path.EndsWith (".svg", StringComparison.OrdinalIgnoreCase))
                return SKBitmap.Decode (path);

            try {
                return Draw (path);
            } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) {
                return null;
            }
        }

        private static SKBitmap? Draw (string path)
        {
            var handle = Open (path, 0);
            if (handle == 0)
                return null;

            // cairo's ARGB32 is, on the machines this runs on, blue first and multiplied by the alpha.
            var picture = new SKBitmap (new SKImageInfo (Side, Side, SKColorType.Bgra8888, SKAlphaType.Premul));
            picture.Erase (SKColors.Transparent);
            var surface = SurfaceFor (picture.GetPixels (), 0, Side, Side, picture.RowBytes);
            var context = Context (surface);
            var all = new Rectangle { Width = Side, Height = Side };
            var drawn = Render (handle, context, in all, 0) != 0;
            Destroy (context);
            Flush (surface);
            DestroySurface (surface);
            Release (handle);
            if (drawn)
                return picture;

            picture.Dispose ();
            return null;
        }

        [StructLayout (LayoutKind.Sequential)]
        private struct Rectangle
        {
            public double X, Y, Width, Height;
        }

        [LibraryImport ("librsvg-2.so.2", EntryPoint = "rsvg_handle_new_from_file", StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint Open (string path, nint error);

        [LibraryImport ("librsvg-2.so.2", EntryPoint = "rsvg_handle_render_document")]
        private static partial int Render (nint handle, nint context, in Rectangle viewport, nint error);

        [LibraryImport ("libgobject-2.0.so.0", EntryPoint = "g_object_unref")]
        private static partial void Release (nint handle);

        [LibraryImport ("libcairo.so.2", EntryPoint = "cairo_image_surface_create_for_data")]
        private static partial nint SurfaceFor (nint pixels, int format, int width, int height, int stride);

        [LibraryImport ("libcairo.so.2", EntryPoint = "cairo_create")]
        private static partial nint Context (nint surface);

        [LibraryImport ("libcairo.so.2", EntryPoint = "cairo_destroy")]
        private static partial void Destroy (nint context);

        [LibraryImport ("libcairo.so.2", EntryPoint = "cairo_surface_flush")]
        private static partial void Flush (nint surface);

        [LibraryImport ("libcairo.so.2", EntryPoint = "cairo_surface_destroy")]
        private static partial void DestroySurface (nint surface);
    }
}
