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

        _byId = new Dictionary<string, InspectorSectionVm>(StringComparer.Ordinal);
        foreach (var section in InspectorCatalog.Sections)
        {
            var rows = section.Rows
                .Select(row => new InspectorRowVm(row, FindAdjustment(row)))
                .ToArray();
            var sectionVm = new InspectorSectionVm(section, rows)
            {
                // The reference opens exactly one panel at rest: `open: Set<Panel> = [.skin]`
                // (InspectorView.swift:13), and window #6 measured the reference's own presets
                // chevron as shut (te-ui-window-run-1241.md, D2). The presets grid above Skin was
                // this port's reading of the capture, not the capture's state.
                IsExpanded = section.Id == "skin",
            };
            _byId[section.Id] = sectionVm;
        }

        // The selection is made once the sections exist. Selecting a pill focuses the panel it
        // drives, so doing it above the loop reached a table that was not built yet and threw in
        // the constructor - which is what the headless shell checks found, since nothing else in
        // this build constructs the state without a window. The reference opens on Skin with the
        // presets panel shut (InspectorView.swift:13), so that is the state the shell starts in;
        // setting it here rather than only marking the section keeps the bar's highlight and the
        // open panel one fact instead of two that can disagree.
        SelectedTool = Tools.FirstOrDefault(tool => tool.Id == "skin");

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

            if (args.PropertyName is nameof(EditorViewModel.HasDocument)
                or nameof(EditorViewModel.Title)
                or nameof(EditorViewModel.IsDirty))
            {
                // The name and the unsaved mark come from the session, which this object does
                // not own, so the labels are re-read rather than copied. The status card's
                // second line follows HasDocument for the same reason: it describes what the
                // card does next, and that changes when a photo arrives (window #6, D10).
                Raise(nameof(DocumentLabel));
                Raise(nameof(StatusTitle));
                Raise(nameof(DropHint));
                Raise(nameof(ShowsUnsavedDot));
                Raise(nameof(UnsavedDotLabel));
                Raise(nameof(ShowsEdited));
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

    /// <summary>
    /// The sections the window binds, as (catalog id, accessor name) pairs in mount order.
    ///
    /// A binding path cannot call a method, so every section the markup opens needs a
    /// property. This table is that list written once: the checks walk it, so a catalogue
    /// section with no accessor is reported as unmounted instead of quietly missing from the
    /// accordion, and an accessor whose id has left the catalogue fails the same way.
    /// </summary>
    public static IReadOnlyList<(string Id, string Accessor)> MountMap { get; } =
        new (string, string)[]
        {
            ("presets", nameof(Presets)),
            ("skin", nameof(Skin)),
            ("shape", nameof(Shape)),
            ("eyes", nameof(Eyes)),
            ("makeup", nameof(Makeup)),
            ("color", nameof(Color)),
            ("looks", nameof(Looks)),
            ("body", nameof(Body)),
            ("background", nameof(Background)),
            ("art", nameof(Stickers)),
            ("analysis", nameof(Analysis)),
            ("crop", nameof(Crop)),
            ("export", nameof(Export)),
        };

    public InspectorSectionVm Presets => Section("presets");
    public InspectorSectionVm Skin => Section("skin");
    public InspectorSectionVm Shape => Section("shape");
    public InspectorSectionVm Eyes => Section("eyes");
    public InspectorSectionVm Makeup => Section("makeup");
    public InspectorSectionVm Color => Section("color");
    public InspectorSectionVm Looks => Section("looks");
    public InspectorSectionVm Body => Section("body");
    public InspectorSectionVm Background => Section("background");
    public InspectorSectionVm Stickers => Section("art");
    public InspectorSectionVm Analysis => Section("analysis");
    public InspectorSectionVm Crop => Section("crop");
    public InspectorSectionVm Export => Section("export");

    /// <summary>The five sentences under the empty-state button, with the mark each carries.</summary>
    public IReadOnlyList<BulletItem> Bullets { get; } =
        ShellCopy.FeatureBullets.Select(bullet => new BulletItem(bullet.Icon, bullet.Text))
            .ToArray();

    /// <summary>The bar's centre label: the open photo's name, or the reference's own nothing.</summary>
    public string DocumentLabel => _vm.HasDocument ? _vm.ImageName : ShellCopy.NoImageOpen;

    /// <summary>The status card's headline, which is the reference's empty state until a photo opens.</summary>
    public string StatusTitle => _vm.HasDocument ? _vm.ImageName : ShellCopy.NoImageSelected;

    /// <summary>
    /// The status card's second line. It says what dropping or clicking does next, so it follows
    /// the document: the reference's invitation while the plane is empty, the replacement prompt
    /// once a photo is open. Window #6 measured the invitation still reading "Drop a photo here"
    /// over an open F01 (te-ui-window-run-1241.md, D10).
    /// </summary>
    public string DropHint => _vm.HasDocument ? ShellCopy.DropHintOpen : ShellCopy.DropHint;

    /// <summary>
    /// The dot beside the name, which is the unsaved state rather than an ornament.
    ///
    /// The reference keeps the circle in the layout and fades it
    /// (<c>TopBar.swift:110-113</c>, <c>.opacity(model.hasUnsavedChanges ? 1 : 0)</c>), so it is
    /// never painted while nothing is unsaved. This host goes one step further and takes the node
    /// out of the automation tree as well - a peer-less gate keyed to this property - because an
    /// inspector told to find the unsaved mark should not be answered with an offscreen node
    /// claiming a state that is not on screen (window #6, D8).
    /// </summary>
    public bool ShowsUnsavedDot => _vm.HasDocument && _vm.IsDirty;

    /// <summary>
    /// What the dot says about itself. The reference's <c>.help(...)</c> is empty while there is
    /// nothing unsaved (<c>TopBar.swift:115</c>), so the name follows the state instead of claiming
    /// the photo is edited while it is not.
    /// </summary>
    public string UnsavedDotLabel => ShowsUnsavedDot ? ShellCopy.Edited : "";

    /// <summary>The word the reference puts beside an edited document.</summary>
    public bool ShowsEdited => ShowsUnsavedDot;

    /// <summary>Why the generative surfaces are switched off, in their own words.</summary>
    public string GenerativeReason => GenerativeCards.AiUnavailableReason;

    /// <summary>Why the Analyze button is switched off.</summary>
    public string AnalyzeReason => ShellCopy.SmartDisabled;

    /// <summary>The two strength tracks above the Analyze button, in reference order.</summary>
    public IReadOnlyList<GenerativeCards.StrengthRow> StrengthRows =>
        GenerativeCards.StrengthRows;

    /// <summary>The Quick Edit presets, in reference order.</summary>
    public IReadOnlyList<GenerativeCards.Chip> QuickEditChips => GenerativeCards.QuickEditChips;

    /// <summary>
    /// The sentence under the Quick Edit chips. The capture shows one chip's instruction, which
    /// is the first one's, so the line is the reference's own text rather than a new summary of
    /// what this host cannot do - the reason sits on the controls and at the foot of the card.
    /// </summary>
    public string QuickEditNote => GenerativeCards.QuickEditChips.FirstOrDefault()?.Instruction
        ?? string.Empty;

    /// <summary>The mask affordances the reference offers beside Quick Edit.</summary>
    public IReadOnlyList<string> MaskTools => GenerativeCards.MaskTools;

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
    /// Select by tool id, which is what a shortcut key does. An id this build does not have
    /// selects nothing rather than falling through to the first pill, so a stale key binding
    /// is silent instead of moving the panel under someone's cursor.
    /// </summary>
    public void SelectById(string? id)
    {
        if (id is not null)
        {
            SelectedTool = Tools.FirstOrDefault(tool =>
                string.Equals(tool.Id, id, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// The section the last selection opened, so the window can scroll it into view the way the
    /// reference does. Null until a selection has named one.
    /// </summary>
    public string? FocusedSectionId { get; private set; }

    /// <summary>
    /// Opens the section a tool drives and closes the others, including the presets panel: the
    /// reference opens the selected tool's panel (<c>InspectorView.swift:40-44</c>) and window #6
    /// measured its presets chevron as shut (<c>te-ui-window-run-1241.md</c>, D2), so a selection
    /// must not re-open what the reference keeps closed. An open section is the selection made
    /// visible.
    /// </summary>
    public void FocusForTool(string toolId)
    {
        InspectorSectionVm? focused = null;
        foreach (var section in _byId.Values)
        {
            var matches = string.Equals(section.Tool, toolId, StringComparison.Ordinal);
            section.IsExpanded = matches;
            if (matches)
            {
                focused = section;
            }
        }

        // The reference scrolls the panel it just opened to the top of the inspector
        // (<c>InspectorView.swift:42-43</c>, <c>proxy.scrollTo(panel, anchor: .top)</c>). The
        // accordion's content is taller than its viewport at the reference's own 1320x860 -
        // window #6 measured inspector.root at 1150 px under a 741 px viewport - so a selection
        // made from the bar can otherwise open a panel below the fold. The window listens for
        // this property and makes the same move; the state object itself never touches a visual.
        FocusedSectionId = focused?.Id;
        Raise(nameof(FocusedSectionId));
    }

    /// <summary>
    /// Accordion behaviour: opening one section closes the other tool panels. The host's own
    /// bodies (crop, export) are independent of the accordion's one-open rule, and presets is no
    /// longer exempt: window #6 measured the reference's presets panel as shut
    /// (<c>te-ui-window-run-1241.md</c>, D2), so the exemption that kept it open through every
    /// selection was this port's invention, not the reference's.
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
            if (!ReferenceEquals(other, section) && !other.HasHostBody)
            {
                other.IsExpanded = false;
            }
        }

        section.IsExpanded = opening;
    }

    /// <summary>
    /// Open the section a rail entry names, given the automation id the S1 navigation contract
    /// uses. The rail scrolls the inspector, and since the accordion shows one section at a time
    /// a scroll to a collapsed panel would land on a heading - so the section is opened first.
    /// An id that is not in the catalogue does nothing, which is what the contract expects from
    /// a stale mode rather than a guess.
    /// </summary>
    public void OpenSection(string? automationId)
    {
        if (automationId is null)
        {
            return;
        }

        foreach (var section in _byId.Values)
        {
            if (string.Equals(section.AutomationId, automationId, StringComparison.Ordinal)
                && !section.IsExpanded)
            {
                Expand(section);
                return;
            }
        }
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

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
