using System.Runtime.InteropServices;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // Drawing on the card with Skia, and on buffers a display controller can show.
    internal sealed unsafe partial class EglGpu
    {
        private const uint GlRenderer = 0x1f01, Rgba8 = 0x8058, Rgb8 = 0x8051;
        private const int SurfaceType = 0x3033, WindowBit = 4, RenderableType = 0x3040, OpenGlEs2Bit = 4,
            RedSize = 0x3024, GreenSize = 0x3023, BlueSize = 0x3022, AlphaSize = 0x3021, StencilSize = 0x3026,
            NativeVisualId = 0x302e;
        private const uint UseScanout = 1, UseRendering = 4;

        private readonly int _descriptor;
        private readonly HashSet<Screen> _screens = new ();
        private GRContext? _skia;
        private nint _drawing;

        /// <summary>False when the "card" is the processor pretending, where drawing on it gains nothing.</summary>
        public bool IsHardware {
            get {
                var name = Marshal.PtrToStringUTF8 (glGetString (GlRenderer)) ?? string.Empty;
                return !name.Contains ("llvmpipe", StringComparison.OrdinalIgnoreCase)
                    && !name.Contains ("softpipe", StringComparison.OrdinalIgnoreCase)
                    && !name.Contains ("swrast", StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>Gets ready to draw with Skia. False if it cannot.</summary>
        public bool TryStartDrawing ()
        {
            if (_skia is not null)
                return true;
            if (!MakeCurrent ())
                return false;

            using var gl = GRGlInterface.CreateGles (name => eglGetProcAddress (name));
            _skia = gl is null ? null : GRContext.CreateGl (gl);
            return _skia is not null;
        }

        public SKSurface? CreateSurface (int width, int height)
            => MakeCurrent () ? SKSurface.Create (_skia!, false, new SKImageInfo (width, height, SKColorType.Rgba8888, SKAlphaType.Premul)) : null;

        public SKImage? Upload (SKBitmap pixels)
        {
            using var image = SKImage.FromPixels (pixels.PeekPixels ());
            // A card has a largest size it will take, which a client may exceed.
            return image.ToTextureImage (_skia!);
        }

        public SKImage? Copy (IGpuBuffer buffer)
        {
            if (buffer is not Buffer imported || _skia is null || !MakeCurrent ())
                return null;

            var texture = new GRGlTextureInfo (Texture2D, imported.Texture, Rgba8);
            using var backend = new GRBackendTexture (imported.Width, imported.Height, false, texture);
            var opaque = DrmFormat.IsOpaque (imported.Format);
            // Read as having no alpha at all when the fourth byte means nothing.
            using var source = SKImage.FromTexture (_skia, backend, GRSurfaceOrigin.TopLeft,
                opaque ? SKColorType.Rgb888x : SKColorType.Rgba8888, opaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
            if (source is null)
                return null;

            using var target = CreateSurface (imported.Width, imported.Height);
            if (target is null)
                return null;

            using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
            if (imported.YInverted) {
                target.Canvas.Translate (0, imported.Height);
                target.Canvas.Scale (1, -1);
            }

            target.Canvas.DrawImage (source, 0, 0, SKSamplingOptions.Default, paint);
            // Submitted now: the client may draw on its buffer again as soon as it has it back.
            _skia.Flush (true, false);
            return target.Snapshot ();
        }

        /// <summary>Buffers to draw on and hand to the display controller, or null if they cannot be had.</summary>
        public Screen? CreateScreen (int width, int height)
        {
            if (!TryStartDrawing ())
                return null;

            var attributes = stackalloc int[] {
                SurfaceType, WindowBit, RenderableType, OpenGlEs2Bit,
                RedSize, 8, GreenSize, 8, BlueSize, 8, AlphaSize, 0, StencilSize, 8, None
            };
            int count;
            if (eglChooseConfig (_display, attributes, null, 0, &count) == 0 || count == 0)
                return null;

            var configs = new nint[count];
            fixed (nint* list = configs)
                if (eglChooseConfig (_display, attributes, list, count, &count) == 0)
                    return null;

            // GBM takes only the configuration whose layout is the buffers'.
            var config = configs.Take (count).FirstOrDefault (c => {
                int visual;
                return eglGetConfigAttrib (_display, c, NativeVisualId, &visual) != 0 && (uint) visual == DrmFormat.Xrgb8888;
            });
            if (config == 0)
                return null;

            var native = gbm_surface_create (_gbm, (uint) width, (uint) height, DrmFormat.Xrgb8888, UseScanout | UseRendering);
            if (native == 0)
                return null;

            var surface = eglCreatePlatformWindowSurface (_display, config, native, 0);
            if (surface == 0) {
                gbm_surface_destroy (native);
                return null;
            }

            var screen = new Screen (this, native, surface, width, height);
            _screens.Add (screen);
            return screen;
        }

        /// <summary>One buffer of a screen, drawn and waiting to be shown.</summary>
        internal readonly record struct Frame (nint Buffer, uint Width, uint Height, uint Format, ulong Modifier,
            uint[] Handles, uint[] Pitches, uint[] Offsets);

        /// <summary>A queue of buffers of one size, drawn on in turn.</summary>
        internal sealed class Screen (EglGpu gpu, nint native, nint surface, int width, int height) : IDisposable
        {
            private SKSurface? _canvas;
            private bool _disposed;

            /// <summary>Where to draw the next frame, or null if the card will not have it.</summary>
            public SKCanvas? Begin ()
            {
                if (_disposed)
                    return null;

                gpu._drawing = surface;
                if (!gpu.MakeCurrent ())
                    return null;

                gpu._skia!.ResetContext ();
                if (_canvas is null) {
                    using var target = new GRBackendRenderTarget (width, height, 0, 8, new GRGlFramebufferInfo (0, Rgb8));
                    _canvas = SKSurface.Create (gpu._skia, target, GRSurfaceOrigin.BottomLeft, SKColorType.Rgb888x);
                }

                return _canvas?.Canvas;
            }

            /// <summary>
            /// Finishes the frame. The buffer is not drawn on again until <see cref="Release"/> gives it back.
            /// </summary>
            public Frame? End ()
            {
                _canvas!.Flush ();
                gpu._skia!.Flush (true, false);
                if (eglSwapBuffers (gpu._display, surface) == 0)
                    return null;

                var buffer = gbm_surface_lock_front_buffer (native);
                if (buffer == 0)
                    return null;

                var planes = gbm_bo_get_plane_count (buffer);
                var (handles, pitches, offsets) = (new uint[4], new uint[4], new uint[4]);
                for (var i = 0; i < planes && i < 4; i++) {
                    handles[i] = (uint) gbm_bo_get_handle_for_plane (buffer, i);
                    pitches[i] = gbm_bo_get_stride_for_plane (buffer, i);
                    offsets[i] = gbm_bo_get_offset (buffer, i);
                }

                return new Frame (buffer, (uint) width, (uint) height, DrmFormat.Xrgb8888, gbm_bo_get_modifier (buffer),
                    handles, pitches, offsets);
            }

            public void Release (nint buffer)
            {
                if (!_disposed)
                    gbm_surface_release_buffer (native, buffer);
            }

            public void Dispose ()
            {
                if (_disposed)
                    return;

                _disposed = true;
                gpu._screens.Remove (this);
                _canvas?.Dispose ();
                if (gpu._drawing == surface)
                    gpu._drawing = 0;
                _ = gpu.MakeCurrent ();
                _ = eglDestroySurface (gpu._display, surface);
                gbm_surface_destroy (native);
            }
        }

        [LibraryImport (Egl)]
        private static partial int eglChooseConfig (nint display, int* attributes, nint* configs, int size, int* count);

        [LibraryImport (Egl)]
        private static partial int eglGetConfigAttrib (nint display, nint config, int attribute, int* value);

        [LibraryImport (Egl)]
        private static partial nint eglCreatePlatformWindowSurface (nint display, nint config, nint window, nint attributes);

        [LibraryImport (Egl)]
        private static partial int eglDestroySurface (nint display, nint surface);

        [LibraryImport (Egl)]
        private static partial int eglSwapBuffers (nint display, nint surface);

        [LibraryImport (Gbm)]
        private static partial nint gbm_surface_create (nint device, uint width, uint height, uint format, uint flags);

        [LibraryImport (Gbm)]
        private static partial void gbm_surface_destroy (nint surface);

        [LibraryImport (Gbm)]
        private static partial nint gbm_surface_lock_front_buffer (nint surface);

        [LibraryImport (Gbm)]
        private static partial void gbm_surface_release_buffer (nint surface, nint buffer);

        [LibraryImport (Gbm)]
        private static partial int gbm_bo_get_plane_count (nint buffer);

        // A union as wide as a pointer; the handle is its low half.
        [LibraryImport (Gbm)]
        private static partial ulong gbm_bo_get_handle_for_plane (nint buffer, int plane);

        [LibraryImport (Gbm)]
        private static partial uint gbm_bo_get_stride_for_plane (nint buffer, int plane);

        [LibraryImport (Gbm)]
        private static partial uint gbm_bo_get_offset (nint buffer, int plane);

        [LibraryImport (Gbm)]
        private static partial ulong gbm_bo_get_modifier (nint buffer);
    }
}
