using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Tests
{
    public sealed class NotificationHistoryTests
    {
        private static Notification One (uint id, string summary, bool critical = false)
            => new (id, "Test", summary, "Body", [], critical, TimeSpan.FromSeconds (6));

        [Fact]
        public void WhatIsMissedIsKeptAndWhatIsQuietedWaitsBehindTheBell ()
        {
            using var host = new CompositorHost (800, 600);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            var closed = new List<(uint, NotificationClosed)> ();
            using var notices = new NotificationPopups ((id, why) => closed.Add ((id, why)), (_, _) => { });
            var saved = new List<Settings> ();
            using var desktop = new Desktop (Color.Black, null, () => [], _ => { }, save: saved.Add);
            desktop.Show ();
            desktop.Watch (notices);

            // Left alone until its time is up, it is missed; dismissed, it was not; withdrawn, it never was.
            notices.Post (One (1, "Left"));
            notices.Post (One (2, "Dismissed"));
            notices.Post (One (3, "Withdrawn"));
            notices.Remove (2, NotificationClosed.Dismissed);
            notices.Remove (3, NotificationClosed.Withdrawn);
            notices.Expire (DateTime.UtcNow.AddMinutes (1));
            Assert.Equal (["Left"], notices.History.Select (n => n.Notification.Summary));
            Assert.Equal ("Notifications, 1 missed", desktop.Bell!.AccessibleName);

            desktop.ToggleNotices ();
            var menu = desktop.NoticesOpen!;
            Assert.Single (menu.Entries);
            Assert.Equal (0, notices.Unseen);

            menu.Quiet.PerformClick ();
            Assert.True (saved[^1].DoNotDisturb);
            Assert.EndsWith ("do not disturb", desktop.Bell.AccessibleName);
            closed.Clear ();
            notices.Post (One (4, "Quiet"));
            Assert.Empty (notices.Cards);
            Assert.Equal ([(4u, NotificationClosed.Expired)], closed);
            Assert.Equal (2, menu.Entries.Count);
            // What cannot wait is shown all the same.
            notices.Post (One (5, "Urgent", critical: true));
            Assert.True (notices.Cards.ContainsKey (5));

            menu.ClearAll!.PerformClick ();
            Assert.Empty (menu.Entries);

            var file = Path.GetTempFileName ();
            try {
                saved[^1].Save (file);
                Assert.True (Settings.Load (file).DoNotDisturb);
            } finally {
                File.Delete (file);
            }

            desktop.ToggleNotices ();
            Assert.Null (desktop.NoticesOpen);
            Assert.Empty (host.Failures);
        }
    }
}
