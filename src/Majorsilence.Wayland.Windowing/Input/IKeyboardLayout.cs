namespace Majorsilence.Wayland.Windowing.Input
{
    /// <summary>What a key means under the current layout.</summary>
    public readonly record struct KeyTranslation (uint KeySym, string? Text);

    /// <summary>
    /// Turns key codes into symbols and text. The default is libxkbcommon; this seam is where a managed
    /// implementation would go.
    /// </summary>
    public interface IKeyboardLayout : IDisposable
    {
        /// <summary>Loads the compositor's keymap, in XKB text format.</summary>
        void LoadKeymap (ReadOnlySpan<byte> keymap);

        /// <summary>Applies the modifier and layout state the compositor reports.</summary>
        void UpdateModifiers (uint depressed, uint latched, uint locked, uint group);

        /// <summary>The modifiers in effect.</summary>
        Modifiers Modifiers { get; }

        /// <summary>
        /// Translates an evdev key code. With <paramref name="compose"/>, the key takes part in dead-key and
        /// compose sequences, as a fresh press should and a release or repeat should not.
        /// </summary>
        KeyTranslation Translate (uint keyCode, bool compose);

        /// <summary>Whether holding the key repeats it.</summary>
        bool Repeats (uint keyCode);

        /// <summary>
        /// What a key types, with or without Shift, in the layout in use, for labelling a keyboard on screen.
        /// Null where it types nothing, or the layout cannot say.
        /// </summary>
        string? Label (uint keyCode, bool shift) => null;

        /// <summary>Abandons a compose sequence, as when focus moves.</summary>
        void ResetCompose ();
    }
}
