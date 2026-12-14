using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using RetouchStudio.Core.Design;

namespace RetouchStudio.App.Workspace;

/// <summary>
/// The state behind the reference shell: which tool is selected, which section is open, and
/// what each row of each section is allowed to do.
///
/// The content comes from the catalogs in <c>RetouchStudio.Core.Design</c>, which are
/// transcriptions of the macOS sources. The window binds to this, and the headless checks
/// read this, so what the screenshot shows and what the assertions claim are the same object
/// graph rather than two descriptions of it.
///
/// Wiring rule: a row is editable only when the host has a live property behind it and a
/// photo is open. The nine tone sliders and the crop and export controls have one; the rest
/// of the reference's rows are shown read-only with the parity row that explains them.
/// </summary>
public sealed class ShellState : INotifyPropertyChanged
{
    private readonly EditorViewModel _vm;
    private readonly Dictionary<string, InspectorSectionVm> _byId;
    private ToolPillVm? _selectedTool;

    public ShellState(EditorViewModel vm)
    {
        _vm = vm;

        Tools = ToolRailCatalog.Entries
            .Select(entry => new ToolPillVm(entry))
            .ToArray();
        SelectedTool = Tools.FirstOrDefault(tool => tool.Id == "color");

        _byId = new Dictionary<string, InspectorSectionVm>(StringComparer.Ordinal);
        foreach (var section in InspectorCatalog.Sections)
        {
            var rows = section.Rows
                .Select(row => new InspectorRowVm(row, FindAdjustment(row)))
                .ToArray();
            var sectionVm = new InspectorSectionVm(section, rows)
            {
                // The reference opens the section of the tool that is selected, and the
                // screenshot shows Skin expanded with no photo open.
                IsExpanded = section.Id is "skin" or "presets",
            };
            _byId[section.Id] = sectionVm;
        }

        SelectCommand = new AccordionCommand<ToolPillVm>(Select);
        ExpandCommand = new AccordionCommand<InspectorSectionVm>(Expand);
        ResetCommand = new AccordionCommand<InspectorRowVm>(row => row.Reset());

        ApplyEditable(_vm.HasDocument);

        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(EditorViewModel.HasDocument))
            {
                ApplyEditable(_vm.HasDocument);
            }
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The twelve pills of the bar, in bar order.</summary>
    public IReadOnlyList<ToolPillVm> Tools { get; }

    /// <summary>Every section, in accordion order: eleven from the reference, then the host's.</summary>
    public IReadOnlyList<InspectorSectionVm> Sections =>
        InspectorCatalog.Sections
            .Select(section => _byId[section.Id])
            .ToArray();

    /// <summary>The section whose rows are read from a catalog; host bodies are excluded.</summary>
    public IReadOnlyList<InspectorSectionVm> CatalogueSections =>
        Sections.Where(section => !section.HasHostBody).ToArray();

    public InspectorSectionVm Section(string id) => _byId[id];

    public ToolPillVm? SelectedTool
    {
        get => _selectedTool;
        private set
        {
            if (ReferenceEquals(_selectedTool, value))
            {
                return;
            }

            if (_selectedTool is { } previous)
            {
                previous.IsSelected = false;
            }

            _selectedTool = value;
            if (_selectedTool is { } current)
            {
                current.IsSelected = true;
                FocusForTool(current.Id);
            }

            Raise(nameof(SelectedTool));
            Raise(nameof(SelectedToolHelp));
        }
    }

    /// <summary>The tooltip sentence beside the rail, matching the reference's pill help.</summary>
    public string SelectedToolHelp => _selectedTool?.Help ?? string.Empty;

    public ICommand SelectCommand { get; }
    public ICommand ExpandCommand { get; }
    public ICommand ResetCommand { get; }

    /// <summary>
    /// Choose a tool. A pill always selects - the bar is how a person finds out what the
    /// section holds - and the section it opens says whether the rows are live.
    /// </summary>
    public void Select(ToolPillVm? pill)
    {
        if (pill is not null)
        {
            SelectedTool = pill;
        }
    }

    /// <summary>
    /// Opens the section a tool drives, closing the row-driven sections. The reference keeps
    /// exactly one accordion section open, so an open section is the selection made visible.
    /// </summary>
    public void FocusForTool(string toolId)
    {
        foreach (var section in _byId.Values)
        {
            section.IsExpanded = section.Id == "presets"
                || string.Equals(section.Tool, toolId, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Accordion behaviour: opening one section closes the editable ones. Presets stays as it
    /// was, because on the reference it is a grid above the fold rather than a tool panel.
    /// </summary>
    public void Expand(InspectorSectionVm section)
    {
        if (section is null)
        {
            return;
        }

        var opening = !section.IsExpanded;
        foreach (var other in _byId.Values)
        {
            if (!ReferenceEquals(other, section) && !other.HasHostBody && other.Id != "presets")
            {
                other.IsExpanded = false;
            }
        }

        section.IsExpanded = opening;
    }

    /// <summary>
    /// Push the document state into every row. A photo open is what makes a wired row live;
    /// nothing else changes, so an unwired row stays read-only with its reason.
    /// </summary>
    private void ApplyEditable(bool editable)
    {
        foreach (var section in _byId.Values)
        {
            foreach (var row in section.Rows)
            {
                row.SetEditable(editable);
            }
        }
    }

    private AdjustmentItem? FindAdjustment(InspectorRow row) =>
        row.WiredKey is null
            ? null
            : _vm.Adjustments.FirstOrDefault(item =>
                string.Equals(item.Key, row.WiredKey, StringComparison.Ordinal));

    /// <summary>
    /// Re-read the engine values after undo, redo or a project load, so the row text is the
    /// renderer's number rather than the last one a pointer left behind.
    /// </summary>
    public void RefreshEngineValues()
    {
        foreach (var section in _byId.Values)
        {
            foreach (var row in section.Rows)
            {
                row.RefreshFromEngine();
            }
        }
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
