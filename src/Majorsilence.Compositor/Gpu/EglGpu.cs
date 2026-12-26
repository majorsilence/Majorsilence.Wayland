using System.Globalization;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// A graphics card through GBM, EGL and OpenGL ES, used to read buffers clients drew on it. It belongs to
    /// the thread that made it.
    /// </summary>
    internal sealed unsafe partial class EglGpu : IGpuRenderer
    {
        private const string Gbm = "libgbm.so.1", Egl = "libEGL.so.1", Gles = "libGLESv2.so.2";

        private const uint PlatformGbm = 0x31d7, OpenGlEs = 0x30a0, LinuxDmabuf = 0x3270;
        private const int Extensions = 0x3055, ContextClientVersion = 0x3098, None = 0x3038;
        private const uint Texture2D = 0x0de1, Framebuffer = 0x8d40, ColorAttachment = 0x8ce0, FramebufferComplete = 0x8cd5;
        private const uint Bgra = 0x80e1, UnsignedByte = 0x1401, GlExtensions = 0x1f03;

        // Descriptor, offset, pitch, then modifier low and high, for each of the four planes.
        private static readonly int[][] plane_attributes = [
            [0x3272, 0x3273, 0x3274, 0x3443, 0x3444], [0x3275, 0x3276, 0x3277, 0x3445, 0x3446],
            [0x3278, 0x3279, 0x327a, 0x3447, 0x3448], [0x3440, 0x3441, 0x3442, 0x3449, 0x344a]
        ];

        private static readonly uint[] offered = [DrmFormat.Argb8888, DrmFormat.Xrgb8888, DrmFormat.Abgr8888, DrmFormat.Xbgr8888];

        private readonly FileStream? _node;
        private readonly List<(uint Format, ulong Modifier)> _formats = new ();
        private readonly HashSet<Buffer> _buffers = new ();
        private nint _gbm, _display, _context;
        private delegate* unmanaged<nint, nint, uint, nint, int*, nint> _createImage;
        private delegate* unmanaged<nint, nint, int> _destroyImage;
        private delegate* unmanaged<uint, nint, void> _imageTargetTexture;

        private EglGpu (FileStream? node, int descriptor, string path, ulong device)
        {
            _node = node;
            _descriptor = descriptor;
            Path = path;
            Device = device;
        }

        public ulong Device { get; }

        /// <summary>The device node in use, for messages.</summary>
        public string Path { get; }

        public IReadOnlyList<(uint Format, ulong Modifier)> Formats => _formats;

        /// <summary>The first render node that can do the job, or null if none can.</summary>
        public static EglGpu? TryCreate ()
        {
            if (!Directory.Exists ("/dev/dri"))
                return null;

            foreach (var path in Directory.GetFiles ("/dev/dri", "renderD*").Order (StringComparer.Ordinal)) {
                EglGpu? gpu = null;
                try {
                    var device = DeviceOf ($"/sys/class/drm/{System.IO.Path.GetFileName (path)}");
                    var node = new FileStream (path, FileMode.Open, FileAccess.ReadWrite);
                    gpu = new EglGpu (node, (int) node.SafeFileHandle.DangerousGetHandle (), path, device);
                    if (gpu.Start ())
                        return gpu;
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException) {
                    // No driver, no permission or no libraries: clients will render in software.
                }

                gpu?.Dispose ();
            }

            return null;
        }

        /// <summary>
        /// The card that drives a monitor, through a descriptor that stays the caller's and must outlive this.
        /// Null if it cannot do the job.
        /// </summary>
        public static EglGpu? TryCreate (string cardPath, int descriptor)
        {
            EglGpu? gpu = null;
            try {
                // Clients are told to use the card's render node: they may not open the card itself.
                var nodes = Directory.GetDirectories ($"/sys/class/drm/{System.IO.Path.GetFileName (cardPath)}/device/drm", "renderD*");
                if (nodes.Length == 0)
                    return null;

                gpu = new EglGpu (null, descriptor, cardPath, DeviceOf (nodes[0]));
                if (gpu.Start ())
                    return gpu;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException) {
                // As above.
            }

            gpu?.Dispose ();
            return null;
        }

        private static ulong DeviceOf (string sysfs)
        {
            var numbers = File.ReadAllText ($"{sysfs}/dev").Trim ().Split (':');
            return DeviceNumber (ulong.Parse (numbers[0], CultureInfo.InvariantCulture), ulong.Parse (numbers[1], CultureInfo.InvariantCulture));
        }

        // As makedev () numbers devices.
        private static ulong DeviceNumber (ulong major, ulong minor)
            => ((major & 0xfff) << 8) | (minor & 0xff) | ((minor & ~0xfful) << 12) | ((major & ~0xffful) << 32);

        private bool Start ()
        {
            _gbm = gbm_create_device (_descriptor);
            if (_gbm == 0)
                return false;

            _display = eglGetPlatformDisplay (PlatformGbm, _gbm, 0);
            if (_display == 0 || eglInitialize (_display, out _, out _) == 0)
                return false;

            var extensions = (Marshal.PtrToStringUTF8 (eglQueryString (_display, Extensions)) ?? string.Empty).Split (' ');
            string[] needed = ["EGL_EXT_image_dma_buf_import", "EGL_EXT_image_dma_buf_import_modifiers", "EGL_KHR_surfaceless_context", "EGL_KHR_no_config_context"];
            if (needed.Except (extensions).Any () || eglBindAPI (OpenGlEs) == 0)
                return false;

            var attributes = stackalloc int[] { ContextClientVersion, 2, None };
            _context = eglCreateContext (_display, 0, 0, attributes);
            if (_context == 0 || !MakeCurrent ())
                return false;

            var gl = (Marshal.PtrToStringUTF8 (glGetString (GlExtensions)) ?? string.Empty).Split (' ');
            if (!gl.Contains ("GL_EXT_read_format_bgra") || !gl.Contains ("GL_OES_EGL_image"))
                return false;

            _createImage = (delegate* unmanaged<nint, nint, uint, nint, int*, nint>) eglGetProcAddress ("eglCreateImageKHR");
            _destroyImage = (delegate* unmanaged<nint, nint, int>) eglGetProcAddress ("eglDestroyImageKHR");
            _imageTargetTexture = (delegate* unmanaged<uint, nint, void>) eglGetProcAddress ("glEGLImageTargetTexture2DOES");
            var queryModifiers = (delegate* unmanaged<nint, int, int, ulong*, int*, int*, int>) eglGetProcAddress ("eglQueryDmaBufModifiersEXT");
            if (_createImage is null || _destroyImage is null || _imageTargetTexture is null || queryModifiers is null)
                return false;

            foreach (var format in offered) {
                int count;
                // Fails for a format the driver does not take at all.
                if (queryModifiers (_display, (int) format, 0, null, null, &count) == 0)
                    continue;

                // Some drivers name no layouts, and are left to know it themselves.
                var modifiers = new ulong[count];
                var external = new int[count];
                fixed (ulong* m = modifiers)
                fixed (int* e = external)
                    if (count > 0 && queryModifiers (_display, (int) format, count, m, e, &count) == 0)
                        continue;

                // Those only usable as "external" textures cannot be read back.
                for (var i = 0; i < count; i++)
                    if (external[i] == 0)
                        _formats.Add ((format, modifiers[i]));
                _formats.Add ((format, DrmFormat.ImplicitModifier));
            }

            return _formats.Count > 0;
        }

        // Drawing on the screen's surface, when there is one, and on none otherwise.
        private bool MakeCurrent () => eglMakeCurrent (_display, _drawing, _drawing, _context) != 0;

        public IGpuBuffer? Import (DmabufDescription description)
        {
            if (!MakeCurrent ())
                return null;

            var attributes = new List<int> {
                0x3057, description.Width, 0x3056, description.Height, 0x3271, (int) description.Format
            };
            for (var i = 0; i < description.Planes.Count; i++) {
                var (plane, names) = (description.Planes[i], plane_attributes[i]);
                attributes.AddRange ([names[0], plane.Descriptor, names[1], (int) plane.Offset, names[2], (int) plane.Stride]);
                if (description.Modifier != DrmFormat.ImplicitModifier)
                    attributes.AddRange ([names[3], (int) (uint) description.Modifier, names[4], (int) (uint) (description.Modifier >> 32)]);
            }

            attributes.Add (None);
            nint image;
            fixed (int* list = CollectionsMarshal.AsSpan (attributes))
                image = _createImage (_display, 0, LinuxDmabuf, 0, list);
            if (image == 0)
                return null;

            var buffer = new Buffer (this, image, description);
            _buffers.Add (buffer);
            var bound = buffer.Bind ();
            // Skia keeps track of what is bound, and has just been gone behind.
            _skia?.ResetContext ();
            if (bound)
                return buffer;

            buffer.Dispose ();
            _skia?.ResetContext ();
            return null;
        }

        public void Dispose ()
        {
            foreach (var screen in _screens.ToArray ())
                screen.Dispose ();
            foreach (var buffer in _buffers.ToArray ())
                buffer.Dispose ();
            _skia?.Dispose ();
            _skia = null;
            if (_context != 0) {
                _ = eglMakeCurrent (_display, 0, 0, 0);
                _ = eglDestroyContext (_display, _context);
            }

            if (_display != 0)
                _ = eglTerminate (_display);
            if (_gbm != 0)
                gbm_device_destroy (_gbm);
            (_context, _display, _gbm) = (0, 0, 0);
            _node?.Dispose ();
        }

        // The image as a texture attached to a framebuffer, which can be read.
        private sealed class Buffer (EglGpu gpu, nint image, DmabufDescription description) : IGpuBuffer
        {
            private uint _texture, _framebuffer;
            private bool _disposed;

            public int Width => description.Width;

            public int Height => description.Height;

            public uint Format => description.Format;

            public uint Texture => _texture;

            public bool YInverted => description.YInverted;

            public bool Bind ()
            {
                uint texture, framebuffer;
                glGenTextures (1, &texture);
                glBindTexture (Texture2D, texture);
                gpu._imageTargetTexture (Texture2D, image);
                glGenFramebuffers (1, &framebuffer);
                glBindFramebuffer (Framebuffer, framebuffer);
                glFramebufferTexture2D (Framebuffer, ColorAttachment, Texture2D, texture, 0);
                (_texture, _framebuffer) = (texture, framebuffer);
                return glCheckFramebufferStatus (Framebuffer) == FramebufferComplete;
            }

            public bool Read (SKBitmap target)
            {
                if (_disposed || target.Width != Width || target.Height != Height || target.RowBytes != Width * 4 || !gpu.MakeCurrent ())
                    return false;

                // Clear whatever went wrong before, so that only this read is judged.
                while (glGetError () != 0) { }

                glBindFramebuffer (Framebuffer, _framebuffer);
                // Waits, by the buffer's own fence, for the client's drawing to be done.
                glReadPixels (0, 0, Width, Height, Bgra, UnsignedByte, (void*) target.GetPixels ());
                gpu._skia?.ResetContext ();
                if (glGetError () != 0)
                    return false;

                // The first row in memory is read first, so it is already the right way up unless said otherwise.
                if (description.YInverted)
                    Flip (target);
                return true;
            }

            private static void Flip (SKBitmap bitmap)
            {
                var pixels = new Span<byte> ((void*) bitmap.GetPixels (), bitmap.RowBytes * bitmap.Height);
                var row = new byte[bitmap.RowBytes];
                for (int top = 0, bottom = bitmap.Height - 1; top < bottom; top++, bottom--) {
                    var upper = pixels.Slice (top * row.Length, row.Length);
                    var lower = pixels.Slice (bottom * row.Length, row.Length);
                    upper.CopyTo (row);
                    lower.CopyTo (upper);
                    row.CopyTo (lower);
                }
            }

            public void Dispose ()
            {
                if (_disposed)
                    return;

                _disposed = true;
                gpu._buffers.Remove (this);
                if (!gpu.MakeCurrent ())
                    return;

                var (texture, framebuffer) = (_texture, _framebuffer);
                glDeleteFramebuffers (1, &framebuffer);
                glDeleteTextures (1, &texture);
                _ = gpu._destroyImage (gpu._display, image);
            }
        }

        [LibraryImport (Gbm)]
        private static partial nint gbm_create_device (int descriptor);

        [LibraryImport (Gbm)]
        private static partial void gbm_device_destroy (nint device);

        [LibraryImport (Egl)]
        private static partial nint eglGetPlatformDisplay (uint platform, nint native, nint attributes);

        [LibraryImport (Egl)]
        private static partial int eglInitialize (nint display, out int major, out int minor);

        [LibraryImport (Egl)]
        private static partial int eglTerminate (nint display);

        [LibraryImport (Egl)]
        private static partial nint eglQueryString (nint display, int name);

        [LibraryImport (Egl)]
        private static partial int eglBindAPI (uint api);

        [LibraryImport (Egl)]
        private static partial nint eglCreateContext (nint display, nint config, nint share, int* attributes);

        [LibraryImport (Egl)]
        private static partial int eglDestroyContext (nint display, nint context);

        [LibraryImport (Egl)]
        private static partial int eglMakeCurrent (nint display, nint draw, nint read, nint context);

        [LibraryImport (Egl, StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint eglGetProcAddress (string name);

        [LibraryImport (Gles)]
        private static partial nint glGetString (uint name);

        [LibraryImport (Gles)]
        private static partial uint glGetError ();

        [LibraryImport (Gles)]
        private static partial void glGenTextures (int count, uint* textures);

        [LibraryImport (Gles)]
        private static partial void glBindTexture (uint target, uint texture);

        [LibraryImport (Gles)]
        private static partial void glDeleteTextures (int count, uint* textures);

        [LibraryImport (Gles)]
        private static partial void glGenFramebuffers (int count, uint* framebuffers);

        [LibraryImport (Gles)]
        private static partial void glBindFramebuffer (uint target, uint framebuffer);

        [LibraryImport (Gles)]
        private static partial void glDeleteFramebuffers (int count, uint* framebuffers);

        [LibraryImport (Gles)]
        private static partial void glFramebufferTexture2D (uint target, uint attachment, uint textureTarget, uint texture, int level);

        [LibraryImport (Gles)]
        private static partial uint glCheckFramebufferStatus (uint target);

        [LibraryImport (Gles)]
        private static partial void glReadPixels (int x, int y, int width, int height, uint format, uint type, void* pixels);
    }
}
