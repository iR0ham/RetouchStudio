using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using RetouchStudio.Core.Workspace;

namespace RetouchStudio.App.Workspace;

/// <summary>
/// Turns <see cref="EditorCommandCatalog"/> into the WPF menu the window shows.
///
/// Nothing here decides what is enabled: an item carries the catalog's
/// <see cref="WorkspaceCommand"/>, so its enabled state is the catalog rule applied
/// to the live editor flags, and a command the catalog marks unavailable is created
/// disabled with its parity reason as the tooltip. That is how "no dead buttons" is
/// enforced in one place rather than at thirty call sites.
///
/// The templates come from <c>App.xaml</c> and are assigned per item rather than
/// left to WPF's <c>MenuItem.Role</c> triggers. Explicit templates mean the menu
/// looks the same on every Windows build - the system submenu template is light,
/// and a white menu over this shell reads as an unfinished window.
/// </summary>
public sealed class MenuBarBuilder
{
    private readonly ControlTemplate _leafTemplate;
    private readonly ControlTemplate _submenuTemplate;
    private readonly Style _separatorStyle;
    private readonly WorkspaceCommandMap _map;
    private readonly MenuItem _recentItem;
    private readonly List<(MenuItem Item, EditorCommand Definition)> _toggles = new();

    private MenuBarBuilder(Menu menu, WorkspaceCommandMap map, IEditorCommandTarget target,
                           ControlTemplate headerTemplate, ControlTemplate leafTemplate,
                           ControlTemplate submenuTemplate, Style separatorStyle)
    {
        _leafTemplate = leafTemplate;
        _submenuTemplate = submenuTemplate;
        _separatorStyle = separatorStyle;
        _map = map;
        Target = target;

        MenuItem? recentItem = null;
        foreach (var section in EditorCommandCatalog.Sections)
        {
            var top = new MenuItem
            {
                Header = EditorCommandCatalog.Title(section),
                Template = headerTemplate,
            };
            top.SetValue(AutomationProperties.AutomationIdProperty,
                         "menu." + section.ToString().ToLowerInvariant());
            foreach (var definition in EditorCommandCatalog.InSection(section))
            {
                if (definition.IsSeparator)
                {
                    top.Items.Add(new Separator { Style = separatorStyle });
                    continue;
                }
                var child = Build(definition);
                if (definition.Id == EditorCommandCatalog.FileOpenRecent)
                {
                    recentItem = child;
                }
                top.Items.Add(child);
            }
            menu.Items.Add(top);
        }

        _recentItem = recentItem
            ?? throw new InvalidOperationException("the catalog has no Open Recent submenu");
        // The list is read when the submenu opens rather than kept in sync, because a
        // file can be deleted between two reads and watching every folder for a
        // convenience list costs more than it saves. Reading is not a mutation: the
        // store prunes on load and on change, the way the macOS RecentStore does, so
        // building a menu never edits state during a view update.
        _recentItem.SubmenuOpened += (_, _) => RebuildRecents();
        RebuildRecents();
    }

    public IEditorCommandTarget Target { get; }

    /// <summary>
    /// Builds the whole bar. The builder is returned so the window can move the
    /// check marks when its state changes; enabled state needs no help because it
    /// travels through the commands.
    /// </summary>
    public static MenuBarBuilder Populate(Menu menu, WorkspaceCommandMap map,
                                          IEditorCommandTarget target)
    {
        var resources = Application.Current.Resources;
        return new MenuBarBuilder(menu, map, target,
            (ControlTemplate)resources["MenuBarHeaderTemplate"],
            (ControlTemplate)resources["MenuSubmenuItemTemplate"],
            (ControlTemplate)resources["MenuSubmenuHeaderTemplate"],
            (Style)resources["MenuSeparator"]);
    }

    /// <summary>
    /// Re-reads the editor state. Enabled state follows through the commands, so
    /// this only has to move the check marks, which no binding owns.
    /// </summary>
    public void Refresh(EditorFlags state)
    {
        foreach (var (item, definition) in _toggles)
        {
            item.IsChecked = definition.IsChecked(state);
        }
    }

    /// <summary>Redraws the Open Recent rows from the store.</summary>
    public void RebuildRecents()
    {
        var entries = Target.RecentEntries();
        _recentItem.Items.Clear();
        if (entries.Count == 0)
        {
            // The macOS text, and the same reason it is disabled: there is nothing
            // to open, and a row that looks clickable but is not reads as broken.
            // The row carries a stable automation id like every other menu row, so an
            // inspector can find the empty state by id and by text instead of by index.
            var nothing = new MenuItem
            {
                Header = EditorCommandCatalog.EmptyRecentsTitle,
                IsEnabled = false,
                Template = _leafTemplate,
            };
            nothing.SetValue(AutomationProperties.AutomationIdProperty, "menu.recent.empty");
            _recentItem.Items.Add(nothing);
        }
        else
        {
            for (var index = 0; index < entries.Count; index++)
            {
                var captured = entries[index];
                var item = new MenuItem
                {
                    // A file name is not menu markup. WPF treats a string header as
                    // access-key markup and drops the first underscore from the name it
                    // hands automation, so a photo called F01_portrait.png announced itself
                    // as "F01portrait.png". A text element is content rather than markup, so
                    // the row says the name the folder says.
                    Header = new TextBlock
                    {
                        Text = captured.Name,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    Template = _leafTemplate,
                    ToolTip = captured.Path,
                };
                // A recent row is data, not a catalog command: its action is to
                // open that one path, so it is bound here rather than in the map. The id is
                // the row's position in the list, which is stable across a rebuild that
                // re-reads the same store, and distinct from every catalog command id.
                item.SetValue(AutomationProperties.AutomationIdProperty,
                    "menu.recent." + index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                // A recent row is data rather than a catalog command, so it is bound here
                // rather than in the map.
                item.Click += (_, _) => Target.OpenRecent(captured);
                _recentItem.Items.Add(item);
            }
            _recentItem.Items.Add(new Separator { Style = _separatorStyle });
        }
        if (EditorCommandCatalog.Find(EditorCommandCatalog.FileRecentClear) is { } clear)
        {
            _recentItem.Items.Add(Build(clear));
        }
    }

    private MenuItem Build(EditorCommand definition)
    {
        var item = new MenuItem
        {
            Header = definition.Title,
            Template = definition.Kind == CommandKind.Submenu
                ? _submenuTemplate
                : _leafTemplate,
        };
        item.SetValue(AutomationProperties.AutomationIdProperty, "menu." + definition.Id);
        if (definition.Kind == CommandKind.Toggle)
        {
            item.IsCheckable = true;
            _toggles.Add((item, definition));
        }
        if (!definition.IsAvailableOnWindows)
        {
            // Disabled with the reason it is disabled, and no gesture text, since
            // the key is deliberately not registered for a command that cannot run.
            item.IsEnabled = false;
            item.ToolTip = definition.UnavailableReason;
            return item;
        }
        if (definition.Gesture is { } gesture)
        {
            item.InputGestureText = gesture.Display;
        }
        // A submenu is a container, not an action: it has children to show and nothing
        // to run, so asking the map for its command would fail on the only item whose
        // rows are the recent files. RequiresHandler is the catalog's wording of that,
        // shared with the map and with the test that checks the two agree.
        if (definition.RequiresHandler)
        {
            item.Command = _map.Find(definition.Id)
                ?? throw new InvalidOperationException(
                    $"{definition.Id} is available but has no command in the map");
        }
        return item;
    }
}
