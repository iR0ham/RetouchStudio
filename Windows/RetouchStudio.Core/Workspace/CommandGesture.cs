namespace RetouchStudio.Core.Workspace;

/// <summary>
/// The keys the command tree names. Tokens are platform-neutral on purpose: the
/// macOS authority spells them as <c>keyboardShortcut("o")</c> in
/// <c>App.swift:208-314</c> and the Windows host renders the same token with
/// Ctrl, so one catalog describes both hosts. The Windows side maps a token to
/// <c>System.Windows.Input.Key</c> by <see cref="WindowsKeyName"/>, which keeps
/// the whole WPF dependency out of this assembly.
/// </summary>
public enum CommandKey
{
    A,
    /// <summary>Numpad <c>+</c>; the same intent as <see cref="Plus"/>.</summary>
    Add,
    Comma,
    D0,
    E,
    Escape,
    Minus,
    /// <summary>Numpad <c>0</c>; the same intent as <see cref="D0"/>.</summary>
    NumPad0,
    O,
    Plus,
    R,
    S,
    /// <summary>
    /// The peek key. The host holds it for "show the original while pressed",
    /// so it is reserved: no menu command may claim it. See
    /// <see cref="EditorCommandCatalog.ReservedGestures"/>.
    /// </summary>
    Space,
    /// <summary>Numpad <c>-</c>; the same intent as <see cref="Minus"/>.</summary>
    Subtract,
    W,
    Y,
    Z,
}

/// <summary>The ⌘/Ctrl key, plus the optional Shift.</summary>
[Flags]
public enum CommandModifiers
{
    None = 0,
    Ctrl = 1,
    Shift = 2,
    CtrlShift = Ctrl | Shift,
}

/// <summary>
/// One keyboard gesture. Equality is by key and modifiers, which is exactly what
/// the collision checks compare: two commands holding the same gesture is a bug,
/// because the second one can never be reached.
/// </summary>
public readonly record struct CommandGesture(CommandKey Key,
                                             CommandModifiers Modifiers = CommandModifiers.Ctrl)
{
    /// <summary>Modifier order the Windows shell uses: Ctrl, then Shift.</summary>
    public string ModifierText => Modifiers switch
    {
        CommandModifiers.None => "",
        CommandModifiers.Ctrl => "Ctrl+",
        CommandModifiers.Shift => "Shift+",
        _ => "Ctrl+Shift+",
    };

    /// <summary>The gesture as a menu shows it, e.g. <c>Ctrl+Shift+O</c>.</summary>
    public string Display => ModifierText + KeyGlyph;

    /// <summary>The key half of the gesture text, punctuation and all.</summary>
    public string KeyGlyph => Key switch
    {
        CommandKey.D0 or CommandKey.NumPad0 => "0",
        CommandKey.Plus or CommandKey.Add => "+",
        CommandKey.Minus or CommandKey.Subtract => "-",
        CommandKey.Comma => ",",
        CommandKey.Escape => "Esc",
        var key => key.ToString(),
    };

    /// <summary>
    /// The <c>System.Windows.Input.Key</c> member name for this token. Named
    /// rather than referenced so this assembly stays free of WPF; the host
    /// parses it, and a token the host cannot name fails the catalog test.
    /// </summary>
    public string WindowsKeyName => Key switch
    {
        CommandKey.Plus => "OemPlus",
        CommandKey.Minus => "OemMinus",
        CommandKey.Comma => "OemComma",
        CommandKey.Escape => "Escape",
        _ => Key.ToString(),
    };

    /// <summary>
    /// How the same gesture reads on macOS, kept in the test corpus so a future
    /// shared catalog can be diffed against the Swift source instead of guessed.
    /// </summary>
    public string AppleDisplay =>
        (Modifiers.HasFlag(CommandModifiers.Shift) ? "⇧" : "") +
        (Modifiers.HasFlag(CommandModifiers.Ctrl) ? "⌘" : "") +
        Key switch
        {
            CommandKey.D0 or CommandKey.NumPad0 => "0",
            CommandKey.Plus or CommandKey.Add => "+",
            CommandKey.Minus or CommandKey.Subtract => "-",
            // macOS writes the comma key as the key itself: ⌘, is Settings.
            CommandKey.Comma => ",",
            CommandKey.Escape => "esc",
            var key => key.ToString().ToLowerInvariant(),
        };
}
