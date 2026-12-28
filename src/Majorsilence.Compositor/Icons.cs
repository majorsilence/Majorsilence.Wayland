using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // xdg-toplevel-icon: a window's own icon, shown on the title bar the compositor draws.
    internal sealed partial class Compositor
    {
        // Far larger than an icon is, and small enough to keep.
        private const int MaxIcon = 512;

        private static readonly int[] iconSizes = [48, 32, 64, 128, 24, 16];

        private readonly Dictionary<XdgToplevelIconV1, WindowIcon> _icons = new ();

        // What a client has put into an icon object so far.
        private sealed class WindowIcon
        {
            public string? Name;
            public SKBitmap? Pixels;
            public bool Used;
        }

        private void BindIcons (XdgToplevelIconManagerV1 manager)
        {
            manager.CreateIcon += resource => {
                var icon = new WindowIcon ();
                _icons[resource] = icon;
                resource.Destroyed += () => {
                    _icons.Remove (resource);
                    icon.Pixels?.Dispose ();
                };
                resource.SetName += name => {
                    if (!Immutable ())
                        icon.Name = name;
                };
                resource.AddBuffer += (buffer, _) => {
                    if (Immutable () || !buffer.TryAccessSharedMemory (out var access)) {
                        if (!icon.Used)
                            resource.PostError ((uint) XdgToplevelIconV1Error.InvalidBuffer, "An icon needs a shared memory buffer.");
                        return;
                    }

                    using (access) {
                        if (access.Width != access.Height || access.Width > MaxIcon) {
                            resource.PostError ((uint) XdgToplevelIconV1Error.InvalidBuffer, "An icon is square, and no larger than 512 pixels.");
                            return;
                        }

                        // The largest offered is kept; it is only ever drawn smaller.
                        if (icon.Pixels is { } held && held.Width >= access.Width)
                            return;

                        icon.Pixels?.Dispose ();
                        icon.Pixels = Copy (access);
                    }
                };

                bool Immutable ()
                {
                    if (icon.Used)
                        resource.PostError ((uint) XdgToplevelIconV1Error.Immutable, "The icon has already been given to a window.");
                    return icon.Used;
                }
            };
            manager.SetIcon += (toplevel, resource) => {
                var icon = resource is null ? null : _icons.GetValueOrDefault (resource);
                if (icon is not null)
                    icon.Used = true;
                // A name is what the theme draws best; pixels are what to use when it has none.
                _windows.GetValueOrDefault (toplevel)?.SetIcon (Named (icon?.Name) ?? icon?.Pixels?.Copy ());
            };
            manager.IconSize ((int) Math.Ceiling (16 * PrimaryOutput.Scale));
            manager.Done ();
        }

        private static unsafe SKBitmap Copy (Majorsilence.Wayland.Server.WaylandSharedMemoryAccess access)
        {
            var pixels = new SKBitmap (new SKImageInfo (access.Width, access.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            var row = access.Width * 4;
            for (var y = 0; y < access.Height; y++)
                access.Pixels.Slice (y * access.Stride, row).CopyTo (new Span<byte> ((byte*) pixels.GetPixels () + y * pixels.RowBytes, row));
            return pixels;
        }

        // Programs that install an icon nearly all put a PNG in one of these places.
        private static SKBitmap? Named (string? name)
        {
            // A name, not a path.
            if (string.IsNullOrEmpty (name) || name.Contains ('/'))
                return null;

            var path = iconSizes
                .Select (size => $"/usr/share/icons/hicolor/{size}x{size}/apps/{name}.png")
                .Append ($"/usr/share/pixmaps/{name}.png")
                .FirstOrDefault (File.Exists);
            return path is null ? null : SKBitmap.Decode (path);
        }
    }
}
