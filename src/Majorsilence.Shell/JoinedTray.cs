namespace Majorsilence.Shell
{
    /// <summary>Two sources of icons in one row, each answering for its own.</summary>
    internal sealed class JoinedTray : ITray
    {
        private readonly ITray _first, _second;

        public JoinedTray (ITray first, ITray second)
        {
            (_first, _second) = (first, second);
            first.Changed += () => Changed?.Invoke ();
            second.Changed += () => Changed?.Invoke ();
        }

        public IReadOnlyList<TrayItem> Items => [.. _first.Items, .. _second.Items];

        public event Action? Changed;

        public Task QuitAsync (TrayItem item, bool force) => Whose (item).QuitAsync (item, force);

        public Task<bool> ActivateAsync (TrayItem item, bool secondary) => Whose (item).ActivateAsync (item, secondary);

        public void ContextMenu (TrayItem item) => Whose (item).ContextMenu (item);

        public Task<IReadOnlyList<TrayEntry>> MenuAsync (TrayItem item, int parent) => Whose (item).MenuAsync (item, parent);

        public void Choose (TrayItem item, int id) => Whose (item).Choose (item, id);

        private ITray Whose (TrayItem item) => _second.Items.Any (i => i.Key == item.Key) ? _second : _first;
    }
}
