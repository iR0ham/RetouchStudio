using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using RetouchStudio.Core.Workspace;

namespace RetouchStudio.App.Workspace;

/// <summary>
/// The workspace navigation model: the rail's entries, which one is active, and what
/// clicking one does.
///
/// macOS selects a tool mode (<c>TopBar.swift:51-88</c> draws the pill group, and
/// <c>ToolMode</c> has twelve cases). This host has four Windows-backed entries and
/// eight whose feature is a later slice, so the rail is a <em>navigator</em>: a
/// navigation entry brings its inspector section into view and marks itself active,
/// and a toggle entry acts on the canvas instead. It never hides a working control -
/// hiding the tone sliders to "show" the crop mode would take a feature away to draw
/// a chrome, which is the wrong trade for this slice.
///
/// The entries come from <see cref="ShellModeCatalog"/>, so the rail can only grow by
/// naming a section that exists and the mode that backs it.
/// </summary>
public sealed class ShellNavigation : INotifyPropertyChanged
{
    private readonly Func<EditorFlags> _state;
    private readonly Action<ShellMode> _onSelect;
    private string? _activeId;

    public ShellNavigation(Func<EditorFlags> state, Action<ShellMode> onSelect)
    {
        _state = state;
        _onSelect = onSelect;
        SelectCommand = new RelayCommand(Select);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Only the entries this host can back; deferred modes never appear.</summary>
    public IReadOnlyList<ShellMode> Modes => ShellModeCatalog.VisibleModes();

    public ICommand SelectCommand { get; }

    /// <summary>The active navigation entry, or null while a toggle is what is on.</summary>
    public string? ActiveId
    {
        get => _activeId;
        private set
        {
            if (_activeId == value)
            {
                return;
            }
            _activeId = value;
            Raise();
        }
    }

    /// <summary>
    /// The editor state, exposed so a binding can follow it. The rail's enabled and
    /// checked states are the catalog's rules applied to these flags, which is what
    /// keeps the rail and the menu agreeing about what is reachable right now.
    /// </summary>
    public EditorFlags Flags => _state();

    /// <summary>The window calls this whenever the editor state moves.</summary>
    public void Refresh()
    {
        Raise(nameof(Flags));
        Raise(nameof(ActiveId));
    }

    /// <summary>Selects an entry, if the catalog says the editor is in a state for it.</summary>
    public void Select(object? mode)
    {
        if (mode is not ShellMode entry || !ShellModeCatalog.IsEnabled(entry, _state()))
        {
            return;
        }
        _onSelect(entry);
        if (!entry.IsToggle)
        {
            ActiveId = entry.Id;
        }
    }

    /// <summary>
    /// Marks the entry the inspector is showing. The window calls it when a section
    /// becomes visible some other way, so the rail cannot drift from the panel.
    /// </summary>
    public void SetActive(string? id) => ActiveId = id;

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Reads the two rail states from one binding so the rules stay in
/// <see cref="ShellModeCatalog"/> instead of in XAML triggers.
/// </summary>
public sealed class ModeStateConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter,
                          CultureInfo culture)
    {
        // The checked binding carries three values (entry, flags, active id) and the
        // enabled binding two, so the pattern has to accept a tail or every pill would
        // read as neither enabled nor active.
        if (values is not [ShellMode mode, EditorFlags flags, ..])
        {
            return false;
        }
        if (parameter is not "checked")
        {
            return ShellModeCatalog.IsEnabled(mode, flags);
        }
        // An entry that the editor cannot serve is never "where you are", or the rail
        // would highlight a button that is greyed out at the same time.
        if (!ShellModeCatalog.IsEnabled(mode, flags))
        {
            return false;
        }
        var active = values.Length > 2 ? values[2] as string : null;
        return mode.IsToggle ? flags.HasFlag(EditorFlags.IsComparing) : active == mode.Id;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter,
                                CultureInfo culture) =>
        throw new NotSupportedException("the rail is read from the editor state");
}

/// <summary>
/// A command over a delegate. The catalog commands
/// (<see cref="WorkspaceCommand"/>) carry their own rule; a rail entry's rule is the
/// catalog's, so this only forwards and lets the binding ask.
/// </summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _action;

    public RelayCommand(Action<object?> action) => _action = action;

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => _action(parameter);

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
