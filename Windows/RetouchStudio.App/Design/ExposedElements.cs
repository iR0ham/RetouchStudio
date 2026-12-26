using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RetouchStudio.App.Design;

/// <summary>
/// The container elements the shell addresses by automation id, and the reason they are
/// subclasses rather than plain <see cref="Border" />, <see cref="Grid" />,
/// <see cref="StackPanel" /> and <see cref="ItemsControl" />.
///
/// WPF hands an element an automation peer only where a control asks for one. <c>Border</c>,
/// <c>Grid</c>, <c>StackPanel</c> and the shapes do not: their <c>OnCreateAutomationPeer</c> returns
/// null, so UIA walks straight past them and promotes their children to the grandparent. Everything
/// set on such an element - the id, the name, the help text - is therefore invisible to an
/// inspector, and the tree that comes back is the markup's *leaves*, not the regions the markup
/// declares.
///
/// The second window measured exactly that
/// (<c>evidence-windows/te-ui-window-run-0517.md</c>, and the tree it left in
/// <c>evidence-windows/ui-visual/C01-empty-window.uia.tsv</c>): <c>shell.bar</c>, <c>card.smart</c>,
/// <c>card.ai</c>, <c>card.status</c>, <c>column.canvas</c>, <c>canvas.emptyState</c>,
/// <c>canvas.viewTools</c> and <c>bar.unsavedDot</c> were all written into the markup with ids and
/// all absent from the tree, while their inner text blocks and buttons appeared at the top level of
/// the window instead of under the region they belong to. A driver told to open the AI card could not
/// find it, which is a harness bug caused by a product bug.
///
/// These three classes give those regions a node of their own. They add nothing else: same layout,
/// same styles (a style whose target type is <c>Border</c> applies to a subclass of it), same visual
/// result. <see cref="ExposedAs" /> is the control type the region announces as, because a floating
/// toolbar, a card that groups content and a status dot are not the same kind of thing to a screen
/// reader even though all three are containers.
/// </summary>
public sealed class ExposedBorder : Border
{
    /// <summary>What this container announces itself as. A card groups; a bar is a toolbar.</summary>
    public AutomationControlType ExposedAs { get; set; } = AutomationControlType.Group;

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new ExposedPeer(this, ExposedAs);
}

/// <inheritdoc cref="ExposedBorder" />
public sealed class ExposedGrid : Grid
{
    public AutomationControlType ExposedAs { get; set; } = AutomationControlType.Group;

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new ExposedPeer(this, ExposedAs);
}

/// <inheritdoc cref="ExposedBorder" />
public sealed class ExposedStack : StackPanel
{
    public AutomationControlType ExposedAs { get; set; } = AutomationControlType.Group;

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new ExposedPeer(this, ExposedAs);
}

/// <summary>
/// The list the shell addresses by id: the workspace rail and the toast stack.
///
/// <see cref="ItemsControl" /> is in the same group as the panels - it never asks for a peer, so the
/// <c>shell.rail</c> and <c>shell.toasts</c> ids written on it reach a UIA walk only as their item
/// containers, and a driver that wants the collection has nothing to hold. Subclassing is the whole
/// change; the panel, template and item behaviour are inherited untouched.
/// </summary>
public sealed class ExposedItems : ItemsControl
{
    public AutomationControlType ExposedAs { get; set; } = AutomationControlType.Group;

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new ExposedPeer(this, ExposedAs);
}

/// <summary>
/// The unsaved-changes dot, which is a state and not an ornament.
///
/// It is exposed as an image because that is what the reference's circle is:
/// <c>TopBar.swift:110-115</c> draws <c>Circle().fill(Theme.warning).frame(width: 5, height: 5)</c>
/// with a <c>.help(...)</c> on it. The dot itself carries no pattern - pressing it does nothing on
/// either host - so the whole of its automation contract is "here is a marker, and this is what it
/// means", which is what the name and the help text bound in the markup say.
///
/// It is not an <see cref="Ellipse" />, because <c>Ellipse</c> is sealed and a sealed class cannot
/// override <c>OnCreateAutomationPeer</c>. Drawing the circle here costs one <c>DrawEllipse</c> call
/// and keeps the node addressable, which is the property the acceptance checks read.
/// </summary>
public sealed class ExposedDot : FrameworkElement
{
    /// <summary>The circle's paint. Affects render, because that is all it does.</summary>
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(ExposedDot),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>
    /// Zero, on purpose. The dot's size comes from the markup's explicit <c>Width</c> and
    /// <c>Height</c>, which <c>FrameworkElement.MeasureCore</c> applies over the requested size, so
    /// the circle fills exactly the frame the reference gives it and asks for nothing.
    /// </summary>
    protected override Size MeasureOverride(Size availableSize) => new(0, 0);

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (Fill is not { } fill || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        drawingContext.DrawEllipse(
            fill, null, new Point(ActualWidth / 2, ActualHeight / 2),
            ActualWidth / 2, ActualHeight / 2);
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new ExposedPeer(this, AutomationControlType.Image);
}

/// <summary>
/// The peer these containers answer with. It reports the id, name and help text the markup sets -
/// <see cref="FrameworkElementAutomationPeer" /> reads all three attached properties itself - and
/// adds the control type, which the base class would otherwise report as <c>Custom</c> for every
/// region no matter what it is.
/// </summary>
internal sealed class ExposedPeer : FrameworkElementAutomationPeer
{
    private readonly AutomationControlType _controlType;

    public ExposedPeer(FrameworkElement owner, AutomationControlType controlType)
        : base(owner) => _controlType = controlType;

    protected override AutomationControlType GetAutomationControlTypeCore() => _controlType;

    protected override string GetClassNameCore() => Owner.GetType().Name;

    /// <summary>
    /// True on purpose. The default for a peer with no pattern is to be a control element, but a
    /// container that UIA dropped out of the control view would reproduce the very problem these
    /// classes exist to fix, and the headless tree check could not tell the two cases apart.
    /// </summary>
    protected override bool IsControlElementCore() => true;
}
