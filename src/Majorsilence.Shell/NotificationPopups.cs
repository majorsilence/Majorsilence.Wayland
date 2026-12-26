using Majorsilence.Forms;
using Majorsilence.Forms.Wayland;
using Majorsilence.Wayland.Windowing;
using Color = System.Drawing.Color;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>
    /// The notifications on screen, in the top right corner, newest first. Everything here belongs to the
    /// desktop's thread.
    /// </summary>
    internal sealed class NotificationPopups : IDisposable
    {
        private const int Width = 360, CardHeight = 76, ActionHeight = 30, Gap = 6, Shown = 4, Kept = 20;

        private readonly Action<uint, NotificationClosed> _closed;
        private readonly Action<uint, string> _invoked;
        // Newest first, each with when it goes.
        private readonly List<(Notification Notification, DateTime? Until)> _all = new ();
        private readonly Majorsilence.Forms.Timer _timer = new () { Interval = 250 };

        /// <param name="closed">Hears of each that goes.</param>
        /// <param name="invoked">Hears of each action chosen.</param>
        public NotificationPopups (Action<uint, NotificationClosed> closed, Action<uint, string> invoked)
        {
            _closed = closed;
            _invoked = invoked;
            _timer.Tick += (_, _) => Expire (DateTime.UtcNow);
        }

        /// <summary>The window they are shown in, while there are any.</summary>
        public Form? Window { get; private set; }

        /// <summary>The cards on screen, by <see cref="Notification.Id"/>.</summary>
        public Dictionary<uint, Panel> Cards { get; } = new ();

        /// <summary>The close buttons on them.</summary>
        public Dictionary<uint, Button> Dismissers { get; } = new ();

        public void Post (Notification notification)
        {
            _all.RemoveAll (n => n.Notification.Id == notification.Id);
            _all.Insert (0, (notification, notification.Expires is { } after ? DateTime.UtcNow + after : null));
            while (_all.Count > Kept) {
                var oldest = _all[^1].Notification.Id;
                _all.RemoveAt (_all.Count - 1);
                _closed (oldest, NotificationClosed.Expired);
            }

            Show ();
        }

        public void Remove (uint id, NotificationClosed reason)
        {
            if (_all.RemoveAll (n => n.Notification.Id == id) == 0)
                return;

            _closed (id, reason);
            Show ();
        }

        /// <summary>Takes away those whose time is up.</summary>
        public void Expire (DateTime now)
        {
            foreach (var (notification, until) in _all.ToArray ())
                if (until <= now)
                    Remove (notification.Id, NotificationClosed.Expired);
        }

        public void Dispose ()
        {
            _timer.Dispose ();
            Close ();
        }

        private void Close ()
        {
            var window = Window;
            Window = null;
            Cards.Clear ();
            Dismissers.Clear ();
            window?.Close ();
            window?.Dispose ();
        }

        // Made afresh each time, at the height the cards come to.
        private void Show ()
        {
            var before = Window;
            Window = null;
            Cards.Clear ();
            Dismissers.Clear ();
            _timer.Enabled = _all.Count > 0;
            if (_all.Count > 0) {
                var form = new Form { Text = "Notifications", BackColor = Color.FromArgb (0x11, 0x18, 0x27) };
                var top = 0;
                foreach (var (notification, _) in _all.Take (Shown))
                    top += AddCard (form, notification, top) + Gap;

                form.Size = new Size (Width, top - Gap);
                WaylandApplication.ShowAsLayer (form, new LayerOptions {
                    Name = "notifications",
                    Layer = Layer.Overlay,
                    Anchor = Edges.Top | Edges.Right,
                    Margin = new Margins (0, 8, 8, 0)
                });
                Window = form;
                form.Show ();
            }

            // The new one first, so that there is no moment without any.
            before?.Close ();
            before?.Dispose ();
        }

        private int AddCard (Form form, Notification notification, int top)
        {
            var height = CardHeight + (notification.Actions.Count > 0 ? ActionHeight : 0);
            var background = notification.Critical ? Color.FromArgb (0x7f, 0x1d, 0x1d) : Color.FromArgb (0x1f, 0x29, 0x37);
            var card = new Panel { BackColor = background };
            card.SetBounds (0, top, Width, height);

            Label Text (string text, int x, int y, int width, int tall, Color color)
            {
                // What programs send is shown as sent: an "&" is not the mark of a shortcut key.
                var label = new Label { UseMnemonic = false, Text = text, ForeColor = color, BackColor = background, TextAlign = ContentAlignment.TopLeft };
                label.SetBounds (x, y, width, tall);
                card.Controls.Add (label);
                return label;
            }

            var title = Text (notification.Summary.Length > 0 ? notification.Summary : notification.App, 10, 8, Width - 50, 20, Color.White);
            var body = Text (notification.Body, 10, 30, Width - 20, CardHeight - 34, Color.FromArgb (0xd1, 0xd5, 0xdb));
            var dismiss = new Button { Text = "×", ForeColor = Color.White, BackColor = background };
            dismiss.SetBounds (Width - 34, 6, 26, 24);
            dismiss.Click += (_, _) => Remove (notification.Id, NotificationClosed.Dismissed);
            card.Controls.Add (dismiss);

            var x = 10;
            foreach (var (key, label) in notification.Actions.Where (a => a.Key != "default")) {
                var button = new Button { Text = TaskList.Verbatim (label), ForeColor = Color.White, BackColor = Color.FromArgb (0x37, 0x41, 0x51) };
                button.SetBounds (x, CardHeight - 4, 108, ActionHeight - 4);
                button.Click += (_, _) => Choose (notification.Id, key);
                card.Controls.Add (button);
                x += 114;
            }

            // A click on the text does what the notification is for, if it says, and dismisses it.
            void Open (object? sender, EventArgs e)
            {
                if (notification.Actions.Any (a => a.Key == "default"))
                    Choose (notification.Id, "default");
                else
                    Remove (notification.Id, NotificationClosed.Dismissed);
            }

            card.Click += Open;
            title.Click += Open;
            body.Click += Open;
            form.Controls.Add (card);
            Cards[notification.Id] = card;
            Dismissers[notification.Id] = dismiss;
            return height;
        }

        private void Choose (uint id, string action)
        {
            _invoked (id, action);
            Remove (id, NotificationClosed.Dismissed);
        }
    }
}
