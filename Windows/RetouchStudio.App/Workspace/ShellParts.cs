using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using RetouchStudio.Core.Design;

namespace RetouchStudio.App.Workspace;

/// <summary>
/// The state of one tool pill in the bar.
///
/// Selection is navigation, so a pill for a tool this host cannot run is still clickable:
/// it brings up the panel that explains what is missing. What is switched off is the panel's
/// controls, which is the difference between a map of the product and a broken promise.
/// </summary>
public sealed class ToolPillVm : INotifyPropertyChanged
{
    private bool _isSelected;

    public ToolPillVm(ToolRailEntry entry) => Entry = entry;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ToolRailEntry Entry { get; }

    public string Id => Entry.Id;
    public string Title => Entry.Title;
    public string Subtitle => Entry.Subtitle;
    public string Icon => Entry.Icon;
    public string Shortcut => Entry.Shortcut;
    public string Help => Entry.Help;
    public bool IsWired => Entry.IsWiredOnWindows;
    public string? Reason => Entry.UnavailableReason;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            Raise();
        }
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One inspector row, as the accordion shows it.
///
/// A wired row writes straight through to the live <see cref="AdjustmentItem"/>, so the
/// value the row displays is the value the renderer uses. A row with no engine behind it
/// reports itself read-only and carries the reason it is read-only; it is never left
/// pretending to be adjustable.
/// </summary>
public sealed class InspectorRowVm : INotifyPropertyChanged
{
    private readonly AdjustmentItem? _item;
    private double _display;
    private bool _editable;

    public InspectorRowVm(InspectorRow row, AdjustmentItem? item)
    {
        Row = row;
        _item = item;
        _display = row.Neutral;
    }

    public event PropertyChangedEventHandler? PropertyChanged = null;

    public InspectorRow Row { get; }
    public string Id => Row.Id;
    public string Title => Row.Title;
    public double Minimum => Row.Minimum;
    public double Maximum => Row.Maximum;
    public double Neutral => Row.Neutral;
    public bool IsBipolar => Row.IsBipolar;
    public InspectorRowKind Kind => Row.Kind;
    public bool IsSlider => Kind == InspectorRowKind.Slider;
    public bool IsNote => Kind == InspectorRowKind.Note;
    public bool IsReadout => Kind == InspectorRowKind.Readout;
    public bool IsColorWell => Kind == InspectorRowKind.ColorWell;
    public bool IsWired => Row.IsWired;
    public string? Reason => Row.UnavailableReason;

    /// <summary>True when a document is open; a row cannot be edited without one.</summary>
    public bool IsEditable => _editable;

    /// <summary>What the row accepts from a pointer: an engine behind it and a photo open.</summary>
    public bool IsEnabled => IsWired && _editable;

    /// <summary>The tint dot in front of a label appears once the row actually holds work.</summary>
    public bool HasValue => Math.Abs(Value) > 0.5;

    public double Value
    {
        get => _item is { } item ? item.Value : _display;
        set
        {
            if (_item is { } live)
            {
                if (live.Value != value)
                {
                    live.Value = value;
                }
            }
            else
            {
                _display = Math.Round(value, 1);
            }

            Raise(nameof(Value));
            Raise(nameof(ValueText));
            Raise(nameof(HasValue));
        }
    }

    /// <summary>
    /// The read-out. A wired row shows exactly what the engine shows, including the sign;
    /// a display row shows the neutral value the reference would hold.
    /// </summary>
    public string ValueText => _item?.ValueText ?? FormatValue(Value);

    /// <summary>
    /// Signed, whole-degree text for a bipolar row and unsigned for a one-sided one, which
    /// is how <c>ParameterValueFormat</c> renders these ranges on macOS.
    /// </summary>
    public static string FormatValue(double value) =>
        value < 0
            ? value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)
            : (value > 0 ? "+" : "")
              + value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Reset to the row's neutral value. Only a wired row can be reset, because resetting a
    /// display row would claim the host had cleared work it never held.
    /// </summary>
    public void Reset() => Value = Neutral;

    internal void SetEditable(bool editable)
    {
        if (_editable == editable)
        {
            return;
        }

        _editable = editable;
        Raise(nameof(IsEditable));
        Raise(nameof(IsEnabled));
    }

    internal void RefreshFromEngine()
    {
        Raise(nameof(Value));
        Raise(nameof(ValueText));
        Raise(nameof(HasValue));
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One accordion section. Expansion is state, not styling: the reference keeps one section
/// open per tool, and the bar's selection is what chooses it.
/// </summary>
public sealed class InspectorSectionVm : INotifyPropertyChanged
{
    private bool _isExpanded;

    public InspectorSectionVm(InspectorSection section, IReadOnlyList<InspectorRowVm> rows)
    {
        Section = section;
        Rows = rows;
    }

    public event PropertyChangedEventHandler? PropertyChanged = null;

    public InspectorSection Section { get; }
    public IReadOnlyList<InspectorRowVm> Rows { get; }

    public string Id => Section.Id;
    public string AutomationId => Section.AutomationId;
    public string Title => Section.Title;
    public string Hint => Section.Hint;
    public string? Tool => Section.Tool;
    public string? Note => Section.Note;
    public bool IsWired => Section.IsWiredOnWindows;
    public bool HasHostBody => Section.HasHostBody;
    public string? Reason => Section.UnavailableReason;

    /// <summary>Row count without a preset grid, for the checks that count sliders.</summary>
    public int SliderCount => Rows.Count(row => row.IsSlider);

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            Raise();
        }
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// A command that calls a parameterless action, for the reset affordance on a row.
/// </summary>
internal sealed class AccordionCommand(Action action) : ICommand
{
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => action();
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }
}

/// <summary>
/// A command that calls a one-argument action, so a pill can pass itself as its own target.
/// </summary>
internal sealed class AccordionCommand<T>(Action<T> action) : ICommand
{
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => action((T)parameter!);
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }
}
