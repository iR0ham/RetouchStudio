namespace RetouchStudio.Core.Workspace;

/// <summary>The top-level menus, in the order the Windows menu bar shows them.</summary>
public enum CommandSection
{
    File,
    Edit,
    View,
    Retouch,
    Window,
    Help,
}

public enum CommandKind
{
    Push,
    /// <summary>Carries an on/off check mark, like the macOS <c>Toggle</c>.</summary>
    Toggle,
    /// <summary>Holds children; it is never invoked itself.</summary>
    Submenu,
    /// <summary>A divider in the menu. It has no title, gesture or action.</summary>
    Separator,
}

/// <summary>
/// What the editor looks like at the instant a menu is drawn or a key is
/// pressed. The host builds these flags from its view model and the catalog
/// turns them into enabled/disabled, so the rule "a command needs a document"
/// is written once instead of at every call site.
/// </summary>
[Flags]
public enum EditorFlags
{
    None = 0,
    HasDocument = 1,
    /// <summary>No export or batch is running, so a modal step is safe.</summary>
    IsIdle = 2,
    CanUndo = 4,
    CanRedo = 8,
    /// <summary>The document differs from the last thing written to disk.</summary>
    IsDirty = 16,
    IsComparing = 32,
    IsCropping = 64,
    /// <summary>The open recent list has at least one entry.</summary>
    HasRecents = 128,
    CanZoomIn = 256,
    CanZoomOut = 512,
    /// <summary>The window is maximised, which is what the Zoom item checks.</summary>
    IsMaximized = 1024,
    /// <summary>
    /// A folder batch is running. The cancel row needs this flag rather than the absence of
    /// <see cref="IsIdle"/>: <see cref="IsIdle"/> is already false while a batch runs, and a
    /// "must not be idle" requirement cannot be expressed as a flag that has to be set. Naming the
    /// running state directly is what makes the row appear exactly when pressing it can stop
    /// something, which is the second window's third item - a bar button that was always visible and
    /// did nothing while nothing ran.
    /// </summary>
    IsBatchRunning = 2048,
    /// <summary>A single-photo export is running, which the export cancel row needs. See <see cref="IsBatchRunning"/>.</summary>
    IsExportRunning = 4096,
}

/// <summary>
/// One menu item: its place in the tree, the macOS gesture it answers, the
/// editor state it needs, and - when the feature is not on Windows yet - the
/// reason it is shown disabled. The host renders this record and binds its id
/// to a handler, so a command with no handler is a test failure rather than a
/// silent dead button.
/// </summary>
public sealed record EditorCommand
{
    public required string Id { get; init; }
    public required CommandSection Section { get; init; }
    public required string Title { get; init; }
    public CommandKind Kind { get; init; } = CommandKind.Push;

    /// <summary>Parent item id for entries that live inside a submenu.</summary>
    public string? ParentId { get; init; }

    /// <summary>Every flag listed here must be set for the item to be enabled.</summary>
    public EditorFlags Required { get; init; } = EditorFlags.None;

    /// <summary>The primary gesture, mirroring the macOS <c>keyboardShortcut</c>.</summary>
    public CommandGesture? Gesture { get; init; }

    /// <summary>
    /// A second key for the same command. Used for Windows aliases of one
    /// physical intent (numpad <c>+</c> beside <c>Ctrl+=</c>) and for the
    /// <c>Ctrl+Y</c> redo the host already accepts.
    /// </summary>
    public CommandGesture? AlternateGesture { get; init; }

    /// <summary>
    /// Non-null when the Windows host has no implementation yet. The item is
    /// then shown disabled with this as its tooltip, and its gesture is never
    /// registered, so no key can be swallowed by a command that cannot run.
    /// </summary>
    public string? UnavailableReason { get; init; }

    /// <summary>
    /// The parity row that tracks the missing feature, for the disabled items. Held apart from
    /// <see cref="UnavailableReason"/> because that string is the menu tooltip a person reads, and
    /// an internal row id in a tooltip is noise. The checks and the evidence file cite this field.
    /// </summary>
    public string? ParityRow { get; init; }

    public bool IsSeparator => Kind == CommandKind.Separator;
    public bool IsAvailableOnWindows => UnavailableReason is null;

    /// <summary>
    /// Whether the renderer has to find a handler for this item. A separator carries
    /// no action and a submenu is a container, so neither is bound; every other row
    /// the host offers must be, or it is a dead button. The builder asks this and the
    /// suite asserts this, which is what keeps the render rule and the test rule from
    /// drifting - the host once demanded a command for the Open Recent submenu and
    /// threw on startup, with nothing open to show but a closed window.
    /// </summary>
    public bool RequiresHandler =>
        IsAvailableOnWindows && !IsSeparator && Kind != CommandKind.Submenu;

    /// <summary>
    /// For a <see cref="CommandKind.Toggle"/> item, the single flag whose value
    /// is the check mark. Naming it here rather than in the renderer is what lets
    /// a test prove the tick follows the feature state: a toggle with no flag
    /// would draw a check that never moves.
    /// </summary>
    public EditorFlags? ToggleFlag { get; init; }

    /// <summary>The state the check mark reads, or false for a push item.</summary>
    public bool IsChecked(EditorFlags state) =>
        Kind == CommandKind.Toggle && ToggleFlag is { } flag && state.HasFlag(flag);

    public bool IsEnabled(EditorFlags state) =>
        IsAvailableOnWindows && (Required & ~state) == EditorFlags.None;

    /// <summary>The gesture text the menu draws in its right column.</summary>
    public string? GestureText => Gesture?.Display;
}
