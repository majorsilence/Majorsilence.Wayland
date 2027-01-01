using Majorsilence.Forms.Backends;
using Majorsilence.Wayland.Windowing;

namespace Majorsilence.Forms.Wayland
{
    /// <summary>
    /// Selects the Wayland backend: call <see cref="Use()"/> before creating any window, then run the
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

        /// <summary>The same, for the compositor listening on <paramref name="display"/>.</summary>
        public static void Use (string display)
        {
            if (Platform.ConfiguredBackend is not WaylandPlatformBackend)
                Platform.Backend = new WaylandPlatformBackend (display);
        }

        /// <summary>
        /// What windows say they belong to, which is the name of a desktop file; null for this program's own name.
        /// Set it before showing any.
        /// </summary>
        public static string? ApplicationId { get; set; }

        /// <summary>
        /// What the key with this evdev code types in the layout in use, with or without Shift, or null if nothing.
        /// </summary>
        public static string? KeyLabel (uint keyCode, bool shift) => Backend ().System.KeyLabel (keyCode, shift);

        /// <summary>The files and folders on the clipboard, or null if it has none.</summary>
        public static CopiedFiles? GetClipboardFiles () => Backend ().System.Clipboard.GetFiles ();

        /// <summary>Puts files and folders on the clipboard, for this or another application to paste.</summary>
        public static void SetClipboardFiles (CopiedFiles files) => Backend ().System.Clipboard.SetFiles (files);

        /// <summary>Whether the compositor can lock the session.</summary>
        public static bool CanLock => Backend ().System.SupportsSessionLock;

        /// <summary>The screens, for covering each with a lock screen.</summary>
        public static IReadOnlyList<Output> Outputs => Backend ().System.Outputs;

        /// <summary>Raised when a screen comes, goes or changes.</summary>
        public static event Action? OutputsChanged {
            add => Backend ().System.OutputsChanged += value;
            remove => Backend ().System.OutputsChanged -= value;
        }

        /// <summary>
        /// Asks to lock the session. Give a form to <see cref="ShowAsLock"/> for every screen and show them.
        /// </summary>
        public static SessionLock LockSession () => Backend ().System.LockSession ();

        /// <summary>
        /// Makes <paramref name="form"/> what covers <paramref name="output"/> while the session is locked. Call
        /// this before showing the form.
        /// </summary>
        public static void ShowAsLock (Form form, SessionLock session, Output output)
        {
            ArgumentNullException.ThrowIfNull (form);
            ArgumentNullException.ThrowIfNull (session);
            ArgumentNullException.ThrowIfNull (output);
            Host (form).Lock = (session, output);
        }

        private static WaylandPlatformBackend Backend ()
        {
            Use ();
            return (WaylandPlatformBackend) Platform.Backend;
        }

        // The window behind a form, with the title bar Forms would draw taken off it.
        private static WaylandWindowHost Host (Form form)
        {
            if (((WindowBase) form).PresentationWindow.Backend is not WaylandWindowHost host)
                throw new InvalidOperationException ("The form does not use the Wayland backend.");

            form.FormBorderStyle = FormBorderStyle.None;
            return host;
        }

        /// <summary>
        /// Makes <paramref name="form"/> part of the desktop, such as a panel or wallpaper: it has no title bar,
        /// and goes where <paramref name="options"/> says once shown. Call <see cref="Use()"/> first, and this
        /// before showing the form. Showing it needs a compositor with the layer shell.
        /// </summary>
        public static void ShowAsLayer (Form form, LayerOptions options)
        {
            ArgumentNullException.ThrowIfNull (form);
            ArgumentNullException.ThrowIfNull (options);
            Host (form).Layer = options;
        }

        /// <summary>
        /// Shows <paramref name="form"/> in front of <paramref name="over"/>, in its middle, and returns at once:
        /// unlike a dialog, it leaves the other window in use.
        /// </summary>
        public static void ShowOver (Form form, Form over)
        {
            ArgumentNullException.ThrowIfNull (form);
            ArgumentNullException.ThrowIfNull (over);
            Host (form).Over = Host (over);
            form.Show ();
        }
    }
}
