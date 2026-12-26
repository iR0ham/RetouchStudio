using System.Windows.Input;
using RetouchStudio.Core.Workspace;

namespace RetouchStudio.App.Workspace;

/// <summary>
/// One menu command: the catalog's rule for when it applies, the window's action
/// for what it does, and a change event the window raises when its state moves.
///
/// It is deliberately not a WPF <c>RoutedCommand</c> and does not listen to
/// <c>CommandManager.RequerySuggested</c>. The enabled state comes from
/// <see cref="EditorFlags"/>, which is the same value the catalog test asserts, and
/// it is refreshed at the moments the editor actually changes. A command that
/// re-asked the view model on every input event would make the menu's state depend
/// on where the pointer happened to be.
/// </summary>
public sealed class WorkspaceCommand : ICommand
{
    private readonly Func<EditorFlags> _state;
    private readonly Action _action;

    public WorkspaceCommand(EditorCommand definition, Func<EditorFlags> state, Action action)
    {
        Definition = definition;
        _state = state;
        _action = action;
    }

    public EditorCommand Definition { get; }

    public string Id => Definition.Id;

    public event EventHandler? CanExecuteChanged;

    /// <summary>The catalog rule, applied to the editor as it is right now.</summary>
    public bool CanExecute(object? parameter) => Definition.IsEnabled(_state());

    /// <summary>
    /// Runs the action only while the rule allows it. A gesture cannot fire a
    /// command whose feature is not reachable, which is the property that keeps a
    /// key from being swallowed by a disabled item.
    /// </summary>
    public void Execute(object? parameter)
    {
        if (CanExecute(parameter))
        {
            _action();
        }
    }

    /// <summary>Called by the window once per editor-state change.</summary>
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// The catalog ids this host binds, and the bindings themselves.
/// </summary>
public sealed class WorkspaceCommandMap
{
    private readonly Dictionary<string, WorkspaceCommand> _commands = new(StringComparer.Ordinal);

    /// <summary>
    /// Binds every catalog id the renderer will ask to run. An id that needs a
    /// handler and has none, or a handler with no catalog entry, throws here: that is
    /// the point of building the map from the catalog rather than from the call sites.
    /// <see cref="EditorCommand.RequiresHandler"/> is the same question the builder
    /// asks, so the two cannot disagree about which rows carry an action - a submenu
    /// is a container and is deliberately not bound.
    /// </summary>
    public WorkspaceCommandMap(IEditorCommandTarget target, Func<EditorFlags> state)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(state);
        foreach (var definition in EditorCommandCatalog.All.Where(
                     command => command.RequiresHandler))
        {
            var action = Resolve(target, definition.Id)
                ?? throw new InvalidOperationException(
                    $"the menu offers {definition.Id} but no handler is bound to it");
            _commands[definition.Id] = new WorkspaceCommand(definition, state, action);
        }
    }

    public IReadOnlyDictionary<string, WorkspaceCommand> Commands => _commands;

    public WorkspaceCommand? Find(string id) =>
        _commands.TryGetValue(id, out var command) ? command : null;

    /// <summary>
    /// The keyboard map the window installs, straight from the catalog. Building it
    /// here rather than writing <c>KeyGesture</c>s in XAML is what keeps the menu
    /// text and the actual binding from drifting apart.
    /// </summary>
    public IReadOnlyList<InputBinding> InputBindings()
    {
        var bindings = new List<InputBinding>();
        foreach (var (gesture, id) in EditorCommandCatalog.Gestures)
        {
            if (Find(id) is not { } command)
            {
                throw new InvalidOperationException(
                    $"the gesture {gesture.Display} names {id}, which has no command");
            }
            var key = (Key)Enum.Parse(typeof(Key), gesture.WindowsKeyName);
            var modifiers = gesture.Modifiers switch
            {
                CommandModifiers.None => ModifierKeys.None,
                CommandModifiers.Ctrl => ModifierKeys.Control,
                CommandModifiers.Shift => ModifierKeys.Shift,
                _ => ModifierKeys.Control | ModifierKeys.Shift,
            };
            // InputGestureText is set on the menu item separately, so the gesture
            // here only carries the key; no text, or the menu would show Ctrl+O in
            // its own column twice.
            bindings.Add(new InputBinding(command, new KeyGesture(key, modifiers)));
        }
        return bindings;
    }

    /// <summary>Refreshes every item's enabled state after the editor changed.</summary>
    public void Refresh()
    {
        foreach (var command in _commands.Values)
        {
            command.RaiseCanExecuteChanged();
        }
    }

    /// <summary>
    /// The one place a catalog id meets the window method that answers it. Adding a
    /// command means adding an interface method and an arm here; forgetting either
    /// is a failure at construction, not a menu item that does nothing.
    /// </summary>
    private static Action? Resolve(IEditorCommandTarget target, string id) => id switch
    {
        EditorCommandCatalog.FileOpenImage => target.OpenImage,
        EditorCommandCatalog.FileOpenProject => target.OpenProject,
        EditorCommandCatalog.FileRecentClear => target.ClearRecents,
        EditorCommandCatalog.FileCloseWindow => target.CloseWindow,
        EditorCommandCatalog.FileSaveProject => target.SaveProject,
        EditorCommandCatalog.FileSaveProjectAs => target.SaveProjectAs,
        EditorCommandCatalog.FileExport => target.Export,
        EditorCommandCatalog.FileBatchExport => target.BatchExport,
        EditorCommandCatalog.FileCancelBatch => target.CancelBatchExport,
        EditorCommandCatalog.FileCancelExport => target.CancelExport,
        EditorCommandCatalog.RetouchModels => target.ShowModelManager,
        EditorCommandCatalog.FileExit => target.Exit,
        EditorCommandCatalog.EditUndo => target.Undo,
        EditorCommandCatalog.EditRedo => target.Redo,
        EditorCommandCatalog.EditRotateLeft => target.RotateLeft,
        EditorCommandCatalog.EditRotateRight => target.RotateRight,
        EditorCommandCatalog.EditFlip => target.Flip,
        EditorCommandCatalog.EditCropOpen => target.BeginCrop,
        EditorCommandCatalog.EditCropApply => target.ApplyCrop,
        EditorCommandCatalog.EditCropCancel => target.CancelCrop,
        EditorCommandCatalog.ViewZoomIn => target.ZoomIn,
        EditorCommandCatalog.ViewZoomOut => target.ZoomOut,
        EditorCommandCatalog.ViewZoomFit => target.FitToWindow,
        EditorCommandCatalog.RetouchReset => target.ResetAdjustments,
        EditorCommandCatalog.RetouchCompare => target.ToggleCompare,
        EditorCommandCatalog.WindowMinimize => target.MinimizeWindow,
        EditorCommandCatalog.WindowZoom => target.ToggleWindowZoom,
        _ => null,
    };
}
