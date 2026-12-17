using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;
using RetouchStudio.App.Workspace;

namespace RetouchStudio.App.Design;

/// <summary>
/// The header of one inspector accordion section.
///
/// It exists for two reasons, and both came out of the first real-pixel window
/// (<c>evidence-windows/te-ui-window-run-0340.md</c> §5.1), where all nine section headers answered
/// <c>Unsupported Pattern.</c> and the panel could not be opened by a screen reader or by any
/// automation at all.
///
/// 1. A plain <see cref="ToggleButton"/> hands UIA a Toggle pattern and nothing else. The reference
///    (SwiftUI's <c>DisclosureGroup</c>, <c>InspectorView.swift:1185-1195</c>) announces these headers
///    as expandable, so the pattern clients actually look for is ExpandCollapse. This header answers
///    ExpandCollapse, Toggle and Invoke, and all three of them mean the same single thing: press.
///
/// 2. A <see cref="ToggleButton"/> writes its own <see cref="ToggleButton.IsChecked"/> when it is
///    pressed, before its command runs. The mounted markup binds that property two-way to the
///    section's own <c>IsExpanded</c>, and the command is <c>ShellState.Expand</c>, which computes the
///    new state from the current one - so the press moved the state, the command read the moved state
///    and inverted it back, and a click on a collapsed section closed the panel that was open and
///    opened nothing. <see cref="OnToggle"/> is deliberately empty here: the press raises the command,
///    the section's state is the only fact, and the header reads that fact back.
/// </summary>
public sealed class AccordionHeader : ToggleButton
{
    /// <summary>
    /// Does nothing on purpose. The section's expansion is owned by <c>ShellState</c> and reached
    /// through the header's command, so the press must not also write a local value - that is the
    /// double inversion described on the class.
    /// </summary>
    protected override void OnToggle()
    {
    }

    /// <summary>Raises the same path a pointer press takes: Click, then the expand command.</summary>
    internal void PressForAutomation() => OnClick();

    protected override AutomationPeer OnCreateAutomationPeer() => new AccordionHeaderPeer(this);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        // The state can move without a press (the tool rail opens a section, SelectById focuses one),
        // so the notification is raised from the property change rather than from the pattern methods.
        if (e.Property == IsCheckedProperty
            && UIElementAutomationPeer.FromElement(this) is AccordionHeaderPeer peer)
        {
            peer.RaiseExpandCollapse(
                Equals(e.OldValue, true) ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed,
                Equals(e.NewValue, true) ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed);
        }
    }
}

/// <summary>
/// The automation view of an <see cref="AccordionHeader"/>: an expandable section header that
/// announces which sections exist and can be opened by anything that speaks UIA.
/// </summary>
internal sealed class AccordionHeaderPeer : ToggleButtonAutomationPeer,
    IExpandCollapseProvider, IInvokeProvider, IToggleProvider
{
    internal AccordionHeaderPeer(AccordionHeader owner) : base(owner)
    {
    }

    public override object? GetPattern(PatternInterface patternInterface) => patternInterface switch
    {
        PatternInterface.ExpandCollapse => this,
        PatternInterface.Invoke => this,
        PatternInterface.Toggle => this,
        _ => base.GetPattern(patternInterface),
    };

    /// <summary>
    /// A header with no bound name still has to say what section it is, or the walk that lists the
    /// panels reads an empty string. The identity lives in the section the header carries.
    /// </summary>
    protected override string GetNameCore()
    {
        var declared = base.GetNameCore();
        if (!string.IsNullOrWhiteSpace(declared))
        {
            return declared;
        }

        return ((AccordionHeader)Owner).Content is InspectorSectionVm section ? section.Title : declared;
    }

    private bool IsExpanded => ((ToggleButton)Owner).IsChecked == true;

    private ExpandCollapseState State =>
        IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

    ExpandCollapseState IExpandCollapseProvider.ExpandCollapseState => State;

    ToggleState IToggleProvider.ToggleState => IsExpanded ? ToggleState.On : ToggleState.Off;

    void IExpandCollapseProvider.Expand()
    {
        if (!IsExpanded)
        {
            Press();
        }
    }

    void IExpandCollapseProvider.Collapse()
    {
        if (IsExpanded)
        {
            Press();
        }
    }

    void IInvokeProvider.Invoke() => Press();

    void IToggleProvider.Toggle() => Press();

    /// <summary>
    /// Goes through the header's press, so the command runs and the accordion keeps its one-open
    /// rule rather than having a pattern call write the state behind the state's back. The property
    /// change on the header raises the ExpandCollapse notification, so nothing is raised here.
    /// </summary>
    private void Press()
    {
        var header = (AccordionHeader)Owner;
        if (!header.IsEnabled)
        {
            throw new ElementNotEnabledException();
        }

        header.PressForAutomation();
    }

    internal void RaiseExpandCollapse(ExpandCollapseState from, ExpandCollapseState to) =>
        RaisePropertyChangedEvent(
            ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, from, to);
}
