using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Majorsilence.Wayland.Windowing;
using Tmds.DBus.Protocol;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell
{
    /// <summary>The desktop, and the lock screen, as something to run.</summary>
    internal static class DesktopSession
    {
        /// <summary>
        /// Shows the desktop on <paramref name="display"/> and returns when it is closed. A compositor that goes
        /// away ends it with an exception.
        /// </summary>
        /// <param name="display">The compositor's socket, which whatever is started from here is given too.</param>
        /// <param name="terminal">The terminal for applications that need one.</param>
        /// <param name="lockArguments">What makes this program the lock screen when started again.</param>
        /// <param name="windows">The compositor's windows, for a panel to list; none on another compositor.</param>
        /// <param name="logOut">Ends the session, where it is ours to end.</param>
        /// <param name="power">Offer to sleep, restart and shut the machine down.</param>
        /// <param name="wallpaper">Show one; not where the compositor draws its own.</param>
        /// <param name="xDisplay">The X server's display, for X11 programs started from here.</param>
        public static void Run (string display, Color? color, string? image, string terminal, IReadOnlyList<string> lockArguments,
            IWindowList? windows = null, Action? logOut = null, bool power = false, bool wallpaper = true,
            string? xDisplay = null)
        {
            HarfBuzz.BindToItself ();
            WaylandApplication.Use (display);
            var language = Environment.GetEnvironmentVariable ("LC_MESSAGES") ?? Environment.GetEnvironmentVariable ("LANG") ?? string.Empty;
            // The lock screen is a process of its own, so that it stands whatever becomes of the panel.
            Action? lockScreen = WaylandApplication.CanLock && Pam.IsAvailable && Environment.ProcessPath is { } self
                ? () => Start (new ProcessStartInfo (self, lockArguments), display, xDisplay)
                : null;
            // Left to systemd, which asks for a password if others are logged in.
            Action? System (string verb) => power ? () => Start (new ProcessStartInfo ("systemctl") { ArgumentList = { verb } }, display, xDisplay) : null;
            // Where another desktop already has the tray, it stays with it.
            using var programs = TrayService.TryStart (Environment.GetEnvironmentVariable ("DBUS_SESSION_BUS_ADDRESS"));
            // What is said of drives waits for there to be somewhere to say it.
            Action<string, string> tell = static (_, _) => { };
            using var drives = DriveService.TryStart (DBusAddress.System, folder => {
                try {
                    Start (new ProcessStartInfo ("xdg-open") { ArgumentList = { folder } }, display, xDisplay);
                } catch (Exception ex) when (ex is Win32Exception or IOException) {
                    Console.Error.WriteLine ($"Could not open {folder}: {ex.Message}");
                }
            }, (summary, body) => tell (summary, body));
            ITray? tray = programs is null ? drives : drives is null ? programs : new JoinedTray (programs, drives);
            var path = Settings.DefaultPath ();
            Desktop? shown = null;
            void OpenCalendar ()
            {
                try {
                    if (shown!.Settings.Calendar is { Length: > 0 } command)
                        Start (new ProcessStartInfo ("/bin/sh") { ArgumentList = { "-c", command } }, display, xDisplay);
                    else if (Calendar.Default (Calendar.Lists (), DesktopEntry.Folders ().ToArray (), language) is { } chosen)
                        Start (chosen.StartInfo (terminal), display, xDisplay);
                    else
                        // Nothing to open: where to say what should be.
                        shown.OpenSettings ();
                } catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException) {
                    Console.Error.WriteLine ($"Could not open the calendar: {ex.Message}");
                }
            }

            void Save (Settings settings)
            {
                try {
                    settings.Save (path);
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    Console.Error.WriteLine ($"The settings could not be saved: {ex.Message}");
                }
            }

            // The full settings, from whichever desktop's programs are here for it.
            Action? More (StatusKind kind)
            {
                string[][] choices = kind switch {
                    StatusKind.Sound => [["pavucontrol"], ["gnome-control-center", "sound"]],
                    StatusKind.Wifi => [["nm-connection-editor"], ["gnome-control-center", "wifi"]],
                    _ => [["blueman-manager"], ["gnome-control-center", "bluetooth"]]
                };
                var folders = (Environment.GetEnvironmentVariable ("PATH") ?? string.Empty).Split (':', StringSplitOptions.RemoveEmptyEntries);
                var chosen = choices.FirstOrDefault (c => folders.Any (f => File.Exists (Path.Combine (f, c[0]))));
                return chosen is null ? null : () => {
                    var start = new ProcessStartInfo (chosen[0]);
                    foreach (var argument in chosen.Skip (1))
                        start.ArgumentList.Add (argument);
                    // GNOME's settings will not open for a desktop it does not know.
                    if (chosen[0] == "gnome-control-center")
                        start.Environment["XDG_CURRENT_DESKTOP"] = "GNOME";
                    try {
                        Start (start, display, xDisplay);
                    } catch (Exception ex) when (ex is Win32Exception or IOException) {
                        Console.Error.WriteLine ($"Could not start {chosen[0]}: {ex.Message}");
                    }
                };
            }

            // Watched, so that "System" changes as the system does.
            using var appearance = new GnomeAppearance ();
            using var profiles = PowerProfiles.TryStart (DBusAddress.System);
            using var pairing = BluetoothPairing.TryStart (DBusAddress.System);
            using var desktop = new Desktop (color, image, () => DesktopEntry.Load (DesktopEntry.Folders (), language),
                entry => Start (entry.StartInfo (terminal), display, xDisplay),
                new SessionActions (lockScreen, System ("suspend"), logOut, System ("reboot"), System ("poweroff")),
                windows, () => Battery.Describe (), wallpaper, tray, OpenCalendar, Settings.Load (path), Save,
                controls: new SystemControls (), more: More,
                appearance: appearance, power: profiles, pairing: pairing, apps: DefaultApps.Mine ());
            shown = desktop;
            // So that a screen reader can say what is on the panel and in the menus.
            using var accessibility = AccessibilityBridge.Start (Environment.GetEnvironmentVariable ("DBUS_SESSION_BUS_ADDRESS"), "Desktop");
            if (windows is not null) {
                // Heard on the compositor's thread.
                var backend = Platform.Backend;
                var reader = new ScreenReader (start => {
                    start.Environment["WAYLAND_DISPLAY"] = display;
                    return Process.Start (start);
                });
                windows.Asked += does => backend.Post (() => {
                    switch (does) {
                        case Shortcut.Launcher:
                            desktop.ToggleLauncher ();
                            break;
                        case Shortcut.Settings:
                            desktop.OpenSettings ();
                            break;
                        case Shortcut.Calendar:
                            OpenCalendar ();
                            break;
                        case Shortcut.ScreenReader:
                            reader.Toggle ();
                            break;
                        case Shortcut.Lock:
                            lockScreen?.Invoke ();
                            break;
                    }
                });
            }
            // Where another desktop already takes the notifications, they stay with it.
            using var notifications = NotificationService.TryStart (Environment.GetEnvironmentVariable ("DBUS_SESSION_BUS_ADDRESS"));
            using var popups = notifications is null ? null : new NotificationPopups (notifications.Closed, notifications.Invoked);
            if (notifications is not null && popups is not null) {
                desktop.Watch (popups);
                // Heard on the bus's thread; the windows belong to this one.
                notifications.Posted += n => Platform.Backend.Post (() => popups.Post (n));
                notifications.Withdrawn += id => Platform.Backend.Post (() => popups.Remove (id, NotificationClosed.Withdrawn));
            }

            if (popups is not null) {
                var screen = Platform.Backend;
                // Ids counting down from the top, where no program's will be.
                var last = BatteryWarning.Id;
                tell = (summary, body) => screen.Post (() => popups.Post (
                    new Notification (--last, "Drives", summary, body, [], Critical: false, TimeSpan.FromSeconds (8))));
            }

            // Looked at twice a minute: a battery takes far longer than that to get from low to empty.
            using var battery = new Majorsilence.Forms.Timer { Interval = 30_000 };
            if (popups is not null) {
                var warning = new BatteryWarning (popups.Post, id => popups.Remove (id, NotificationClosed.Withdrawn));
                battery.Tick += (_, _) => warning.Look (Battery.Measure ());
                battery.Start ();
                warning.Look (Battery.Measure ());
            }

            // What needs an administrator asks here; refused where another agent already answers.
            var desktopThread = Platform.Backend;
            using var polkit = PolkitAgent.TryStart (DBusAddress.System, Environment.GetEnvironmentVariable ("XDG_SESSION_ID"),
                (asked, cancel) => {
                    var proved = new TaskCompletionSource<Task<bool>> ();
                    desktopThread.Post (() => proved.SetResult (Authorizer.RunAsync (asked, Ask, PolkitHelper.ConnectAsync, cancel)));
                    return proved.Task.Unwrap ();
                });

            static void Ask (PasswordPrompt prompt)
            {
                WaylandApplication.ShowAsLayer (prompt, new LayerOptions {
                    Name = "session",
                    Layer = Layer.Overlay,
                    Keyboard = KeyboardInteractivity.Exclusive
                });
                prompt.Show ();
            }

            desktop.Wallpaper?.Show ();
            // The keys it speaks of are this compositor's.
            if (windows is not null)
                desktop.Welcome ();
            // The panel is the main form: the desktop lasts as long as it does.
            Application.Run (desktop.Panel);
        }

        /// <summary>Locks the screen until the password is typed. False if it could not.</summary>
        /// <param name="machine">The machine is ours: offer to switch user and to shut it down.</param>
        public static bool Lock (bool machine)
        {
            // Better not locked than locked with no way to check the password.
            if (!Pam.IsAvailable) {
                Console.Error.WriteLine ("Not locking: PAM is not available to check the password.");
                return false;
            }

            try {
                HarfBuzz.BindToItself ();
                WaylandApplication.Use ();
                // It says what is asked for, never what is typed.
                using var accessibility = AccessibilityBridge.Start (Environment.GetEnvironmentVariable ("DBUS_SESSION_BUS_ADDRESS"), "Lock screen");
                using (var appearance = new GnomeAppearance ())
                    Look.Apply (Palette.For (Settings.Load (Settings.DefaultPath ()), appearance));
                var (user, service) = (Environment.UserName, Pam.DefaultService);
                var offered = machine
                    ? Task.Run (() => LockActions.FindAsync (DBusAddress.System, Environment.GetEnvironmentVariable ("XDG_SEAT_PATH"),
                        Environment.GetEnvironmentVariable ("XDG_SESSION_ID")))
                    : null;
                if (Locker.Run (password => Task.Run (() => Pam.Check (service, user, password)), offered))
                    return true;

                Console.Error.WriteLine ("The screen was not locked: another lock program may be holding it.");
            } catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException) {
                Console.Error.WriteLine ($"The lock screen stopped: {ex.Message}");
            }

            return false;
        }

        // Started and forgotten about: it belongs to the person, not to us.
        private static void Start (ProcessStartInfo start, string display, string? xDisplay)
        {
            start.Environment["WAYLAND_DISPLAY"] = display;
            if (xDisplay is null)
                start.Environment.Remove ("DISPLAY");
            else
                start.Environment["DISPLAY"] = xDisplay;
            Process.Start (start)?.Dispose ();
        }
    }
}
