using System.Globalization;
using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;
using Color = System.Drawing.Color;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;
using RectangleF = System.Drawing.RectangleF;

namespace Majorsilence.Shell.Files
{
    internal enum FileLayout {
        /// <summary>In rows, which scroll.</summary>
        Icons,
        /// <summary>One to a line, with its size and when it was changed.</summary>
        List,
        /// <summary>Over the wallpaper: in columns, with nothing behind them.</summary>
        Desktop
    }

    /// <summary>Files and folders to choose from, in a window or on the desktop.</summary>
    internal sealed class FileView : Control
    {
        public const int Cell = 108, CellHeight = 112;
        private const int Pad = 8, Row = 32, Head = 30, Bar = 10, Picture = 52;

        private readonly Thumbnails _thumbnails;
        private readonly Dictionary<string, string[]> _lines = new (StringComparer.Ordinal);
        private readonly HashSet<string> _selected = new (StringComparer.Ordinal);
        private IReadOnlyList<FileItem> _items = [];
        private FileLayout _layout;
        // The one the keyboard is at, and where a run of them began.
        private int _at = -1, _from = -1, _over = -1, _scroll, _barHeld = -1;
        // Held down on one: chosen alone when let go, unless they are all dragged off first.
        private Point _pressed;
        private int _held = -1, _alone = -1;
        private bool _dragging;
        // Dragging a box round some, in the coordinates of the whole list, and what was chosen before.
        private Point? _boxFrom;
        private Point _boxTo;
        private HashSet<string> _boxed = [];

        public FileView (FileLayout layout)
        {
            _layout = layout;
            _thumbnails = new Thumbnails (Invalidate);
            TabStop = true;
            AllowDrop = true;
            BackColor = layout == FileLayout.Desktop ? Color.Transparent : Palette.Current.Ink;
            AccessibleName = "Files";
        }

        /// <summary>It was double-clicked, or Enter pressed.</summary>
        public event Action<FileItem>? Opened;

        /// <summary>A right click, at that point of this control.</summary>
        public event Action<Point>? MenuWanted;

        public event Action? Chosen;

        /// <summary>Files dropped here from another program, and the folder they were dropped on, if any.</summary>
        public event Action<IReadOnlyList<string>, FileItem?>? Brought;

        protected override void OnDragOver (DragEventArgs e)
        {
            base.OnDragOver (e);
            // Copied, never moved: what they are to the other program is not known.
            e.Effect = e.Data?.GetDataPresent (DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        }

        protected override void OnDragEnter (DragEventArgs e)
        {
            base.OnDragEnter (e);
            OnDragOver (e);
        }

        protected override void OnDragDrop (DragEventArgs e)
        {
            base.OnDragDrop (e);
            if (e.Data?.GetData (DataFormats.FileDrop) is not string[] { Length: > 0 } files)
                return;

            var hit = HitTest (PointToClient (new Point (e.X, e.Y)));
            Brought?.Invoke (files, hit >= 0 && _items[hit].IsFolder ? _items[hit] : null);
        }

        /// <summary>What was chosen was dragged onto a folder.</summary>
        public event Action<FileItem>? Dropped;

        /// <summary>The heading of a column was pressed.</summary>
        public event Action<FileOrder>? OrderWanted;

        public FileOrder Order { get; set; }

        public bool Backwards { get; set; }

        /// <summary>What to say when there is nothing.</summary>
        public string Empty { get; set; } = string.Empty;

        /// <summary>Those cut, which are shown faint until they are pasted.</summary>
        public IReadOnlySet<string> Faint { get; set; } = new HashSet<string> ();

        public FileLayout Arrangement {
            get => _layout;
            set {
                _layout = value;
                _scroll = 0;
                if (_at >= 0)
                    Reveal (_at);
                Invalidate ();
            }
        }

        public IReadOnlyList<FileItem> Items => _items;

        public IReadOnlyList<FileItem> Picked => _items.Where (i => _selected.Contains (i.Path)).ToArray ();

        /// <summary>Shows these. What was chosen and is still there stays chosen.</summary>
        /// <param name="fresh">Another folder: from the top, with nothing chosen.</param>
        public void Show (IReadOnlyList<FileItem> items, bool fresh = false)
        {
            var at = _at >= 0 && _at < _items.Count ? _items[_at].Path : null;
            _items = items;
            _lines.Clear ();
            if (fresh)
                (_scroll, at) = (0, null);
            var there = fresh ? [] : items.Select (i => i.Path).ToHashSet (StringComparer.Ordinal);
            _selected.IntersectWith (there);
            _at = _from = at is null ? -1 : IndexOf (at);
            (_over, _held, _alone, _dragging) = (-1, -1, -1, false);
            Scroll (0);
            Invalidate ();
            Chosen?.Invoke ();
        }

        private int IndexOf (string path)
        {
            for (var i = 0; i < _items.Count; i++)
                if (_items[i].Path == path)
                    return i;
            return -1;
        }

        public void Choose (IEnumerable<string> paths)
        {
            _selected.Clear ();
            _selected.UnionWith (paths);
            _at = _from = _selected.Count == 0 ? -1 : IndexOf (_selected.First ());
            if (_at >= 0)
                Reveal (_at);
            Changed ();
        }

        public void ChooseAll () => Choose (_items.Select (i => i.Path).ToArray ());

        private void Changed ()
        {
            // For a screen reader: which one, and what it is.
            AccessibleName = _at < 0 || _at >= _items.Count ? "Files"
                : _items[_at].Name + (_items[_at].IsFolder ? ", folder" : "") + (_selected.Contains (_items[_at].Path) ? ", chosen" : "");
            Invalidate ();
            Chosen?.Invoke ();
        }

        private int Columns => Math.Max (1, (Width - 2 * Pad - Bar) / Cell);

        /// <summary>How many fit down a column of the desktop.</summary>
        public static int Rows (int height) => Math.Max (1, (height - 2 * Pad) / CellHeight);

        // Where one is, in the coordinates of the whole list.
        private Rectangle Place (int index)
        {
            if (_layout == FileLayout.List)
                return new Rectangle (Pad, Head + index * Row, Math.Max (1, Width - 2 * Pad - Bar), Row);
            if (_layout == FileLayout.Desktop) {
                var rows = Rows (Height);
                return new Rectangle (Pad + index / rows * Cell, Pad + index % rows * CellHeight, Cell, CellHeight);
            }

            // What is left over is shared out between them.
            var across = (Width - 2 * Pad - Bar) / Columns;
            return new Rectangle (Pad + index % Columns * across, Pad + index / Columns * CellHeight, across, CellHeight);
        }

        /// <summary>Where one is on this control.</summary>
        public Rectangle BoundsOf (int index)
        {
            var place = Place (index);
            return place with { Y = place.Y - _scroll };
        }

        private int Extent => _items.Count == 0 || _layout == FileLayout.Desktop ? 0 : Place (_items.Count - 1).Bottom + Pad;

        private int Furthest => Math.Max (0, Extent - Height);

        private void Scroll (int by)
        {
            var to = Math.Clamp (_scroll + by, 0, Furthest);
            if (to == _scroll)
                return;

            _scroll = to;
            Invalidate ();
        }

        private void Reveal (int index)
        {
            var place = Place (index);
            var top = _layout == FileLayout.List ? Head : 0;
            if (place.Top - top < _scroll)
                Scroll (place.Top - top - _scroll);
            else if (place.Bottom > _scroll + Height)
                Scroll (place.Bottom - _scroll - Height);
        }

        /// <summary>The one at a point, or -1. Between icons there is nothing, so that a box can be begun there.</summary>
        public int HitTest (Point point)
        {
            if (_layout == FileLayout.List && point.Y < Head)
                return -1;

            for (var i = First (); i < _items.Count; i++) {
                var bounds = BoundsOf (i);
                if (bounds.Top > Height)
                    break;
                if (_layout != FileLayout.List)
                    bounds.Inflate (-6, -4);
                if (bounds.Contains (point))
                    return i;
            }

            return -1;
        }

        // The first that can be seen, so that a folder of thousands costs no more than a screenful.
        private int First () => _layout switch {
            FileLayout.List => _scroll / Row,
            FileLayout.Icons => _scroll / CellHeight * Columns,
            _ => 0
        };

        protected override void OnMouseWheel (MouseEventArgs e)
        {
            base.OnMouseWheel (e);
            Scroll (-Math.Sign (e.Delta) * (_layout == FileLayout.List ? 3 * Row : CellHeight));
        }

        protected override void OnSizeChanged (EventArgs e)
        {
            base.OnSizeChanged (e);
            Scroll (0);
            Invalidate ();
        }

        // The columns of the list, from the right: when it was changed, then its size.
        private int DateLeft => Width - Bar - Pad - 150;

        private int SizeLeft => DateLeft - 90;

        protected override void OnMouseDown (MouseEventArgs e)
        {
            base.OnMouseDown (e);
            Focus ();
            if (e.Button == MouseButtons.Left && Furthest > 0 && e.X >= Width - Bar) {
                _barHeld = e.Y;
                return;
            }

            if (_layout == FileLayout.List && e.Y < Head) {
                if (e.Button == MouseButtons.Left)
                    OrderWanted?.Invoke (e.X >= DateLeft ? FileOrder.Modified : e.X >= SizeLeft ? FileOrder.Size : FileOrder.Name);
                return;
            }

            var hit = HitTest (e.Location);
            var (add, run) = ((ModifierKeys & Keys.Control) != 0, (ModifierKeys & Keys.Shift) != 0);
            if (hit < 0) {
                if (!add && !run)
                    _selected.Clear ();
                if (e.Button == MouseButtons.Left) {
                    _boxFrom = _boxTo = new Point (e.X, e.Y + _scroll);
                    _boxed = new HashSet<string> (_selected, StringComparer.Ordinal);
                }

                _at = -1;
                Changed ();
                return;
            }

            var path = _items[hit].Path;
            if (e.Button == MouseButtons.Left && !add && !run) {
                (_held, _pressed) = (hit, e.Location);
                if (_selected.Contains (path)) {
                    _alone = hit;
                    return;
                }
            }

            // The menu is for all that is chosen, if it is asked for on one of them.
            if (e.Button == MouseButtons.Right && _selected.Contains (path))
                _at = hit;
            else
                Go (hit, add, run);
        }

        private void Go (int to, bool add, bool run)
        {
            if (run && _from >= 0) {
                if (!add)
                    _selected.Clear ();
                for (var i = Math.Min (_from, to); i <= Math.Max (_from, to); i++)
                    _selected.Add (_items[i].Path);
            } else {
                if (!add)
                    _selected.Clear ();
                if (!_selected.Add (_items[to].Path) && add)
                    _selected.Remove (_items[to].Path);
                _from = to;
            }

            _at = to;
            Reveal (to);
            Changed ();
        }

        protected override void OnMouseMove (MouseEventArgs e)
        {
            base.OnMouseMove (e);
            if (_barHeld >= 0) {
                Scroll ((int) ((long) (e.Y - _barHeld) * Extent / Math.Max (1, Height)));
                _barHeld = e.Y;
                return;
            }

            if (_boxFrom is { } from) {
                // Held past an edge, the rest comes into view.
                if (e.Y < 0 || e.Y > Height)
                    Scroll (e.Y < 0 ? -Row : Row);
                _boxTo = new Point (e.X, e.Y + _scroll);
                var box = Box (from, _boxTo);
                _selected.Clear ();
                _selected.UnionWith (_boxed);
                for (var i = 0; i < _items.Count; i++) {
                    var place = Place (i);
                    if (_layout != FileLayout.List)
                        place.Inflate (-6, -4);
                    if (place.IntersectsWith (box))
                        _selected.Add (_items[i].Path);
                }

                Changed ();
                return;
            }

            var over = HitTest (e.Location);
            if (_held >= 0 && Math.Abs (e.X - _pressed.X) + Math.Abs (e.Y - _pressed.Y) > 8 && !_dragging) {
                _dragging = true;
                Cursor = Cursors.Hand;
            }

            if (over == _over)
                return;

            _over = over;
            Invalidate ();
        }

        private static Rectangle Box (Point one, Point other)
            => Rectangle.FromLTRB (Math.Min (one.X, other.X), Math.Min (one.Y, other.Y), Math.Max (one.X, other.X) + 1, Math.Max (one.Y, other.Y) + 1);

        protected override void OnMouseUp (MouseEventArgs e)
        {
            base.OnMouseUp (e);
            var (dragged, alone) = (_dragging, _alone);
            (_barHeld, _boxFrom, _held, _alone, _dragging) = (-1, null, -1, -1, false);
            Invalidate ();
            if (dragged) {
                Cursor = Cursors.Default;
                if (HitTest (e.Location) is >= 0 and var on && _items[on].IsFolder && !_selected.Contains (_items[on].Path))
                    Dropped?.Invoke (_items[on]);
                return;
            }

            if (e.Button == MouseButtons.Left && alone >= 0 && alone < _items.Count)
                Go (alone, add: false, run: false);
            if (e.Button == MouseButtons.Right && !(_layout == FileLayout.List && e.Y < Head))
                MenuWanted?.Invoke (e.Location);
        }

        protected override void OnMouseLeave (EventArgs e)
        {
            base.OnMouseLeave (e);
            _over = -1;
            Invalidate ();
        }

        protected override void OnDoubleClick (MouseEventArgs e)
        {
            base.OnDoubleClick (e);
            if (e.Button == MouseButtons.Left && HitTest (e.Location) is >= 0 and var hit)
                Opened?.Invoke (_items[hit]);
        }

        protected override bool IsInputKey (Keys keyData) => (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Enter;

        protected override void OnKeyDown (KeyEventArgs e)
        {
            base.OnKeyDown (e);
            if (e.Handled || e.Alt || _items.Count == 0)
                return;

            var (down, across) = _layout switch { FileLayout.List => (1, 0), FileLayout.Icons => (Columns, 1), _ => (1, Rows (Height)) };
            var page = Math.Max (1, Height / (_layout == FileLayout.List ? Row : CellHeight) - 1) * down;
            int? by = e.KeyCode switch {
                Keys.Up => -down, Keys.Down => down, Keys.Left => -across, Keys.Right => across,
                Keys.PageUp => -page, Keys.PageDown => page, Keys.Home => -_items.Count, Keys.End => _items.Count, _ => null
            };
            if (by is { } step)
                Go (_at < 0 ? 0 : Math.Clamp (_at + step, 0, _items.Count - 1), add: false, run: e.Shift);
            else if (e.KeyCode == Keys.Space && e.Control && _at >= 0)
                Go (_at, add: true, run: false);
            else if (e.KeyCode == Keys.Enter && Picked is { Count: 1 } one)
                Opened?.Invoke (one[0]);
            else
                return;

            e.Handled = true;
        }

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            var graphics = e.Graphics;
            var state = graphics.Save ();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var palette = Palette.Current;
            using var font = new Font (Font.FontFamily, 10);
            using var words = new SolidBrush (palette.Words);
            using var faint = new SolidBrush (palette.Faint);
            if (_layout != FileLayout.Desktop) {
                using var ground = new SolidBrush (palette.Ink);
                graphics.FillRectangle (ground, 0, 0, Width, Height);
            }

            if (_items.Count == 0 && Empty.Length > 0) {
                using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                graphics.DrawString (Empty, font, faint, new RectangleF (0, 0, Width, Height), middle);
            }

            for (var i = First (); i < _items.Count; i++) {
                var bounds = BoundsOf (i);
                if (bounds.Top > Height)
                    break;

                var chosen = _selected.Contains (_items[i].Path);
                if (chosen || i == _over || i == _at && Focused) {
                    // Over a wallpaper, enough to be seen whatever is behind.
                    using var ground = new SolidBrush (chosen ? Color.FromArgb (_layout == FileLayout.Desktop ? 150 : 90, palette.Mark)
                        : Color.FromArgb (_layout == FileLayout.Desktop ? 60 : 22, palette.Dark || _layout == FileLayout.Desktop ? Color.White : Color.Black));
                    if (_layout == FileLayout.List)
                        Shapes.FillRounded (graphics, ground, bounds.X, bounds.Y + 1, bounds.Width, bounds.Height - 2, 7);
                    else
                        Shapes.FillRounded (graphics, ground, bounds.X + 4, bounds.Y + 2, bounds.Width - 8, bounds.Height - 6, 10);
                }

                if (_layout == FileLayout.List)
                    Line (graphics, _items[i], bounds, font, words, faint);
                else
                    Icon (graphics, _items[i], bounds, font, words);
            }

            if (_layout == FileLayout.List && _items.Count > 0)
                Headings (graphics, font, faint);
            if (_boxFrom is { } from) {
                var box = Box (from, _boxTo);
                using var fill = new SolidBrush (Color.FromArgb (50, palette.Mark));
                using var edge = new Pen (palette.Mark, 1);
                graphics.FillRectangle (fill, box.X, box.Y - _scroll, box.Width, box.Height);
                graphics.DrawRectangle (edge, box.X, box.Y - _scroll, box.Width, box.Height);
            }

            if (Furthest > 0) {
                using var bar = new SolidBrush (Color.FromArgb (_barHeld >= 0 ? 190 : 110, palette.Faint));
                var length = Math.Max (28f, (float) Height * Height / Extent);
                Shapes.FillRounded (graphics, bar, Width - Bar + 2, (Height - length) * _scroll / Furthest + 2, Bar - 5, length - 4, (Bar - 5) / 2f);
            }

            graphics.Restore (state);
        }

        private void Icon (Graphics graphics, FileItem item, Rectangle bounds, Font font, SolidBrush words)
        {
            var (left, top) = (bounds.X + (bounds.Width - Picture) / 2f, bounds.Y + 9f);
            Show (graphics, item, left, top, Picture);
            var lines = Lines (graphics, item.Name, font, bounds.Width - 14);
            using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            using var white = new SolidBrush (Color.White);
            using var shadow = new SolidBrush (Color.FromArgb (150, Color.Black));
            for (var i = 0; i < lines.Length; i++) {
                var line = new RectangleF (bounds.X + 2, top + Picture + 4 + i * 17, bounds.Width - 4, 18);
                if (_layout != FileLayout.Desktop) {
                    graphics.DrawString (lines[i], font, words, line, middle);
                    continue;
                }

                // White with a dark edge, to be read over any picture.
                foreach (var (x, y) in ((float, float)[]) [(1, 1), (-1, 1), (1, -1), (-1, -1), (0, 1.6f)])
                    graphics.DrawString (lines[i], font, shadow, line with { X = line.X + x, Y = line.Y + y }, middle);
                graphics.DrawString (lines[i], font, white, line, middle);
            }
        }

        private void Show (Graphics graphics, FileItem item, float x, float y, float side)
        {
            if (_thumbnails.Of (item) is not { } picture) {
                FilePicture.Draw (graphics, item.Kind, x, y, side, Path.GetExtension (item.Path).TrimStart ('.'));
            } else {
                var scale = Math.Min (side / picture.Width, side / picture.Height);
                var (width, height) = (picture.Width * scale, picture.Height * scale);
                graphics.DrawImage (picture, new Rectangle ((int) (x + (side - width) / 2), (int) (y + (side - height) / 2), Math.Max (1, (int) width), Math.Max (1, (int) height)));
            }

            if (!Faint.Contains (item.Path))
                return;

            using var veil = new SolidBrush (Color.FromArgb (150, Palette.Current.Ink));
            graphics.FillRectangle (veil, x, y, side, side);
        }

        // A name in two lines at most, broken where it has to be, as file names have few spaces.
        private string[] Lines (Graphics graphics, string name, Font font, int width)
        {
            // Kept by width as well, as a window that is resized shares the room out anew.
            var key = $"{width}/{name}";
            if (_lines.TryGetValue (key, out var known))
                return known;

            bool Fits (string text) => graphics.MeasureString (text, font).Width <= width;
            // Never through the middle of a character.
            int Most (int[] starts, string text, string after)
            {
                var (low, high) = (1, starts.Length);
                while (low < high) {
                    var half = (low + high + 1) / 2;
                    if (Fits (text[..(half == starts.Length ? text.Length : starts[half])] + after))
                        low = half;
                    else
                        high = half - 1;
                }

                return low == starts.Length ? text.Length : starts[low];
            }

            var shown = TaskList.Verbatim (name.ReplaceLineEndings (" "));
            string[] lines;
            if (shown.Length == 0 || Fits (shown)) {
                lines = [shown];
            } else {
                var cut = Most (StringInfo.ParseCombiningCharacters (shown), shown, "");
                // At a space or the like, if there is one not too far back.
                var better = shown.LastIndexOfAny ([' ', '-', '_', '.'], cut - 1);
                if (better > cut / 2)
                    cut = shown[better] == '.' ? better : better + 1;
                var rest = shown[cut..].TrimStart ();
                if (rest.Length > 0 && !Fits (rest))
                    rest = rest[..Most (StringInfo.ParseCombiningCharacters (rest), rest, "…")] + "…";
                lines = rest.Length == 0 ? [shown[..cut]] : [shown[..cut], rest];
            }

            if (_lines.Count > 5000)
                _lines.Clear ();
            return _lines[key] = lines;
        }

        private void Line (Graphics graphics, FileItem item, Rectangle bounds, Font font, SolidBrush words, SolidBrush faint)
        {
            Show (graphics, item, bounds.X + 8, bounds.Y + 5, 22);
            using var left = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
            using var right = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            graphics.DrawString (TaskList.Verbatim (item.Name.ReplaceLineEndings (" ")), font, words,
                new RectangleF (bounds.X + 40, bounds.Y, Math.Max (10, SizeLeft - bounds.X - 48), bounds.Height), left);
            if (!item.IsFolder)
                graphics.DrawString (FileItem.Describe (item.Size), font, faint, new RectangleF (SizeLeft, bounds.Y, 80, bounds.Height), right);
            graphics.DrawString (When (item.Modified), font, faint, new RectangleF (DateLeft + 14, bounds.Y, 136, bounds.Height), left);
        }

        internal static string When (DateTime at)
            => at.Date == DateTime.Today ? "Today " + at.ToString ("t", CultureInfo.CurrentCulture)
                : at.Date == DateTime.Today.AddDays (-1) ? "Yesterday " + at.ToString ("t", CultureInfo.CurrentCulture)
                : at.ToString ("d MMM yyyy", CultureInfo.CurrentCulture);

        private void Headings (Graphics graphics, Font font, SolidBrush faint)
        {
            using var ground = new SolidBrush (Palette.Current.Ink);
            graphics.FillRectangle (ground, 0, 0, Width, Head);
            using var rule = new SolidBrush (Palette.Current.Line);
            graphics.FillRectangle (rule, Pad, Head - 1, Width - 2 * Pad - Bar, 1);
            using var left = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            using var right = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            // Names and kinds begin with the least; dates and sizes with the most.
            string Mark (FileOrder order) => Order != order ? "" : Backwards == order is FileOrder.Name ? "  ▾" : "  ▴";
            graphics.DrawString ("Name" + Mark (FileOrder.Name), font, faint, new RectangleF (Pad + 40, 0, 200, Head), left);
            graphics.DrawString ("Size" + Mark (FileOrder.Size), font, faint, new RectangleF (SizeLeft - 20, 0, 100, Head), right);
            graphics.DrawString ("Changed" + Mark (FileOrder.Modified), font, faint, new RectangleF (DateLeft + 14, 0, 136, Head), left);
        }

        protected override void Dispose (bool disposing)
        {
            if (disposing)
                _thumbnails.Dispose ();
            base.Dispose (disposing);
        }
    }
}
