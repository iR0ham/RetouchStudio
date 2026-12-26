using System.Windows.Input;
using RetouchStudio.Core.Design;

namespace RetouchStudio.App.Workspace;

/// <summary>
/// The tool bar's bare keys, in a form the window can actually install.
///
/// <c>ToolRailCatalog</c> advertises one character per pill, and the obvious host for that is a
/// <see cref="KeyGesture"/> on the window's <c>InputBindings</c>. It is not available: WPF refuses
/// to build a gesture for a bare digit-row key and throws
/// <c>NotSupportedException: 'None+D1' key and modifier combination is not supported for KeyGesture</c>
/// from <see cref="KeyGesture"/>'s constructor. Because the window builds its bindings while it is
/// still loading, that is not one dead shortcut but the whole window failing to open - the failure
/// the headless load check now reproduces, since the only way to see it is to construct the window.
/// So the press is matched in the window's <c>PreviewKeyDown</c>, which reads the key directly and
/// keeps no such table, and this class does only the part that can be shared: the character the
/// catalogue declares becomes the key that handler compares against.
///
/// The second reason to keep these off <c>InputBindings</c> is behaviour, not survival. A binding
/// with no modifier fires before a field ever sees the key, so typing <c>1080</c> into the export
/// length would move the inspector mid-number. <see cref="TryResolve"/> therefore takes the focus
/// state and refuses the press while something that accepts text owns it - the same reason the
/// reference holds its single-key shortcuts for the canvas and not for its fields.
/// </summary>
public static class ToolKeyMap
{
    /// <summary>
    /// The catalogue read once. <see cref="TryResolve"/> runs on every key press, and rebuilding
    /// twelve rows per press is work the catalogue never asks for.
    /// </summary>
    private static readonly Lazy<IReadOnlyDictionary<Key, string>> Cached = new(Build);

    /// <summary>
    /// Every pill shortcut this host can press, mapped to the pill it names. A character the
    /// translation does not know is dropped rather than guessed, so an unmapped pill advertises a
    /// key that does nothing instead of doing the wrong thing.
    /// </summary>
    public static IReadOnlyDictionary<Key, string> Build()
    {
        var map = new Dictionary<Key, string>();
        foreach (var entry in ToolRailCatalog.Entries)
        {
            if (TryKey(entry.Shortcut, out var key))
            {
                map[key] = entry.Id;
            }
        }

        return map;
    }

    /// <summary>
    /// Whether one press should move the panel. It must name a pill, arrive without a modifier -
    /// <c>Ctrl+1</c> is the catalog's zoom, not the first pill - and not be typed into a field.
    /// </summary>
    /// <param name="key">The key the window saw.</param>
    /// <param name="modifiers">The modifiers held with it.</param>
    /// <param name="textEntryFocused">Whether focus is on a control that takes text.</param>
    /// <param name="toolId">The pill the press selects, when it selects one.</param>
    public static bool TryResolve(Key key, ModifierKeys modifiers,
                                  bool textEntryFocused, out string toolId)
    {
        toolId = string.Empty;
        if (textEntryFocused || modifiers != ModifierKeys.None)
        {
            return false;
        }

        return Cached.Value.TryGetValue(key, out toolId!);
    }

    /// <summary>
    /// The <see cref="Key"/> for a character the catalogue advertises. Digit-row keys are named as
    /// <c>D1</c> rather than <c>NumPad1</c> because that is what the top row produces; the numpad
    /// is deliberately not claimed, since it is also the numeric entry some fields accept.
    /// </summary>
    public static bool TryKey(string shortcut, out Key key)
    {
        key = shortcut switch
        {
            "1" => Key.D1,
            "2" => Key.D2,
            "3" => Key.D3,
            "4" => Key.D4,
            "5" => Key.D5,
            "6" => Key.D6,
            "7" => Key.D7,
            "8" => Key.D8,
            "9" => Key.D9,
            "0" => Key.D0,
            "-" => Key.OemMinus,
            "=" => Key.OemPlus,
            _ => Key.None,
        };
        return key != Key.None;
    }
}
