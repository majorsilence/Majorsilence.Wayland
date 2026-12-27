using SkiaSharp;

namespace Majorsilence.Shell
{
    /// <summary>A program's icon on the panel.</summary>
    /// <param name="Key">Which it is, for as long as it is there.</param>
    /// <param name="Title">What it calls itself, for when there is no picture of it.</param>
    /// <param name="Icon">Its picture, if one could be had.</param>
    /// <param name="MenuIsAll">A click opens its menu, there being nothing else for one to do.</param>
    /// <param name="Menu">Where its menu is on the bus, if it has one to be read.</param>
    /// <param name="Quits">It is a program's, which its menu can offer to close.</param>
    internal sealed record TrayItem (string Key, string Title, SKBitmap? Icon, bool MenuIsAll, string? Menu, bool Quits = true);

    /// <summary>A line of an icon's menu.</summary>
    internal sealed record TrayEntry (
        int Id, string Label, bool Enabled = true, bool Separator = false, bool Checked = false, bool Submenu = false);

    /// <summary>The icons programs have asked to have shown.</summary>
    internal interface ITray
    {
        IReadOnlyList<TrayItem> Items { get; }

        /// <summary>Raised when <see cref="Items"/> are not what they were, on any thread.</summary>
        event Action? Changed;

        /// <summary>Asks its program to leave, or with <paramref name="force"/> ends it where it stands.</summary>
        Task QuitAsync (TrayItem item, bool force);

        /// <summary>A click, with the left button or the middle. False if only its menu answers to that.</summary>
        Task<bool> ActivateAsync (TrayItem item, bool secondary);

        /// <summary>Asks the program to show its own menu, where it has none we can read.</summary>
        void ContextMenu (TrayItem item);

        /// <summary>The lines of its menu, or of the one under <paramref name="parent"/>.</summary>
        Task<IReadOnlyList<TrayEntry>> MenuAsync (TrayItem item, int parent);

        void Choose (TrayItem item, int id);
    }
}
