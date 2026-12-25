using Majorsilence.Forms.Backends;

namespace Majorsilence.Forms.Wayland
{
    /// <summary>
    /// Selects the Wayland backend: call <see cref="Use"/> before creating any window, then run the
    /// application as usual (<c>Application.Run (new MainForm ())</c>).
    /// </summary>
    public static class WaylandApplication
    {
        /// <summary>Installs <see cref="WaylandPlatformBackend"/> as the platform backend (idempotent).</summary>
        public static void Use ()
        {
            // ConfiguredBackend, not Backend: the Backend getter resolves (and throws for) a default backend,
            // which is exactly the case this method exists to handle.
            if (Platform.ConfiguredBackend is not WaylandPlatformBackend)
                Platform.Backend = new WaylandPlatformBackend ();
        }

        /// <summary>
        /// Makes <paramref name="form"/> part of the desktop, such as a panel or wallpaper: it has no title bar,
        /// and goes where <paramref name="options"/> says once shown. Call <see cref="Use"/> first, and this
        /// before showing the form. Showing it needs a compositor with the layer shell.
        /// </summary>
        public static void ShowAsLayer (Form form, LayerOptions options)
        {
            ArgumentNullException.ThrowIfNull (form);
            ArgumentNullException.ThrowIfNull (options);
            if (((WindowBase) form).PresentationWindow.Backend is not WaylandWindowHost host)
                throw new InvalidOperationException ("The form does not use the Wayland backend.");

            form.FormBorderStyle = FormBorderStyle.None;
            host.Layer = options;
        }
    }
}
