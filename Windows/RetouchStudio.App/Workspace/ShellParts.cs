using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using RetouchStudio.Core.Design;

namespace RetouchStudio.App.Workspace;

/// <summary>
/// One line of the canvas empty state: the glyph the reference draws and the sentence
/// beside it. A record with properties rather than a tuple because XAML can only bind to
/// named members, and the bullet list must be bound rather than retyped.
/// </summary>
public sealed record BulletItem(string Icon, string Text);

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

    /// <summary>
    /// The id the automation tree reads, so a harness can name a pill the same way it
    /// names a menu row instead of matching on a glyph.
    /// </summary>
    public string AutomationId => "tool." + Entry.Id;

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
        // A wired row reads through to the engine, so the engine has to be able to speak back.
        // Undo, redo, a project load and the menu's reset all move an AdjustmentItem without the
        // row asking - without this the slider would keep showing the number a pointer left
        // behind while the renderer had already moved on.
        if (item is not null)
        {
            item.PropertyChanged += (_, _) =>
            {
                Raise(nameof(Value));
                Raise(nameof(ValueText));
                Raise(nameof(HasValue));
            };
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged = null;

    public InspectorRow Row { get; }
    public string Id => Row.Id;

    /// <summary>The automation id the row carries, so a slider is addressable by name.</summary>
    public string AutomationId => "row." + Row.Id;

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

    /// <summary>
    /// Reset for one row of this section, reached by the row template through the ItemsControl
    /// that carries the section. Only a wired row is touched: clearing a display row would claim
    /// the host had work to throw away when it never held any.
    /// </summary>
    public ICommand ResetCommand { get; } =
        new AccordionCommand<InspectorRowVm>(row =>
        {
            if (row.IsWired)
            {
                row.Reset();
            }
        });

    public string Id => Section.Id;
    public string AutomationId => Section.AutomationId;
    public string Title => Section.Title;
    public string Hint => Section.Hint;
    public string? Tool => Section.Tool;
    public string? Note => Section.Note;

    /// <summary>
    /// Whether the catalogue switches this panel off as a whole. It is not the same question as
    /// "can a person move anything here": the colour panel is not switched off and only nine of
    /// its rows have an engine behind them, and the makeup panel is not switched off either - its
    /// rows are. Read <see cref="IsEditable"/> for the panel-level answer.
    /// </summary>
    public bool IsWired => Section.IsWiredOnWindows;

    /// <summary>True when a pointer can change something in this panel on this host.</summary>
    public bool IsEditable => Section.HasHostBody || Rows.Any(row => row.IsWired);

    /// <summary>The host's own crop and export bodies, which the reference does not have.</summary>
    public bool HasHostBody => Section.HasHostBody;

    /// <summary>
    /// Why the panel does less here than the reference shows. The catalogue keeps the scope
    /// sentence in Note, which is the line the accordion prints under the rows, and reserves
    /// UnavailableReason for a panel switched off as a whole; one accessor answers the question, so
    /// a caller does not have to know which channel a given section used.
    /// </summary>
    public string? Reason => Section.UnavailableReason ?? Section.Note;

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
