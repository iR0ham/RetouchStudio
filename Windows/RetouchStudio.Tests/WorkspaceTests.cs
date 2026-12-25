using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using RetouchStudio.App.Workspace;
using RetouchStudio.Core.Workspace;

namespace RetouchStudio.Tests;

/// <summary>
/// Headless checks for the workspace slice: the command tree, the keyboard map, the
/// recent-files store, the toast surface and the navigation rail.
///
/// These are the parts of the menu bar and the rail that can be proved without a
/// window. The rule they all test is the acceptance rule for the slice - nothing the
/// shell offers may be a control that does nothing - and a rule about a whole tree is
/// worth writing as a rule about the tree rather than as thirty clicks. Two things a
/// catalog check cannot see are covered here anyway: <see cref="MenuSurface"/> reads the
/// menu items the renderer actually produced, and what remains - that the window really
/// installs the bar and a click reaches a photo - is the part the <c>workspace</c> mode of
/// <c>Windows/RetouchStudio.UiTests</c> answers against a real window.
/// </summary>
internal static class WorkspaceTests
{
    public static void Run(string root)
    {
        CommandTree();
        KeyboardMap();
        Recents(root);
        Toasts();
        Rail();
        MenuSurface();
    }

    /// <summary>
    /// The shape of the menu: sections, parentage, and the rule that an item is
    /// either bound to a handler or honestly disabled with a traceable reason.
    /// </summary>
    private static void CommandTree()
    {
        Check("the menu bar has the six macOS sections in order",
              string.Join(",", EditorCommandCatalog.Sections) ==
              "File,Edit,View,Retouch,Window,Help");

        Check("each section header is the English title",
              string.Join("|", EditorCommandCatalog.Sections.Select(EditorCommandCatalog.Title)) ==
              "File|Edit|View|Retouch|Window|Help");

        var ids = EditorCommandCatalog.All.Select(command => command.Id).ToArray();
        Check("no two menu items share an id",
              ids.Length == ids.Distinct(StringComparer.Ordinal).Count());

        Check("every item is listed by its section, or by the submenu it lives in",
              EditorCommandCatalog.All.All(command => command.ParentId is null
                  ? EditorCommandCatalog.InSection(command.Section).Contains(command)
                  : EditorCommandCatalog.Children(command.ParentId!).Contains(command)));

        Check("a child item only lives under a submenu that exists in the same section",
              EditorCommandCatalog.All.Where(command => command.ParentId is not null)
                  .All(command => EditorCommandCatalog.Find(command.ParentId!) is { } parent &&
                                  parent.Kind == CommandKind.Submenu &&
                                  parent.Section == command.Section));

        Check("a top level submenu is the only item that may have children",
              EditorCommandCatalog.All.Where(command => command.ParentId is null)
                  .All(command => EditorCommandCatalog.Children(command.Id).Count == 0 ||
                                  command.Kind == CommandKind.Submenu));

        Check("only separators are titled away",
              EditorCommandCatalog.All.Where(command => !command.IsSeparator)
                  .All(command => command.Title.Length > 0) &&
              EditorCommandCatalog.All.Where(command => command.IsSeparator)
                  .All(command => command.Title.Length == 0 && command.Gesture is null &&
                                  command.Required == EditorFlags.None));

        Check("a submenu is never invokable, and only a submenu holds items",
              EditorCommandCatalog.Callable().All(command =>
                  !command.IsSeparator && command.Kind != CommandKind.Submenu) &&
              EditorCommandCatalog.All.Count - EditorCommandCatalog.Callable().Count ==
              EditorCommandCatalog.All.Count(command =>
                  command.IsSeparator || command.Kind == CommandKind.Submenu));

        // The reason text is what a person reads in the tooltip, so it is part of the
        // tree: a disabled item without a traceable reason is the dead button the
        // acceptance rule forbids. The matrix row is the developer's half of the same
        // fact and travels in its own field - the second visual window found
        // "(parity row M42)" printed where a reason should have been.
        Check("every disabled item gives a plain reason and carries the parity row that tracks it",
              EditorCommandCatalog.Callable()
                  .Where(command => !command.IsAvailableOnWindows)
                  .All(command => command.UnavailableReason is { Length: > 0 } reason
                                  && !Program.UsesInternalJargon(reason)
                                  && command.ParityRow is { Length: > 0 } row
                                  && System.Text.RegularExpressions.Regex.IsMatch(row, @"^[MS]\d{1,2}")));

        Check("the disabled items are exactly the features this version does not have",
              string.Join(",", EditorCommandCatalog.Callable()
                  .Where(command => !command.IsAvailableOnWindows)
                  .Select(command => command.Id)) ==
              "app.settings,retouch.smart.analyze,retouch.face.overlay,help.about," +
              "help.tutorial,help.contents");

        Check("a disabled item carries no gesture the host would swallow",
              EditorCommandCatalog.All.All(command =>
                  command.IsAvailableOnWindows || command.Gesture is null &&
                  command.AlternateGesture is null));

        // A disabled item can never show a check mark, so only the toggles the host
        // can actually run are required to name a flag.
        Check("a toggle names the flag its check mark reads, and a push item names none",
              EditorCommandCatalog.Available()
                  .Where(command => command.Kind == CommandKind.Toggle)
                  .All(command => command.ToggleFlag is { } flag && flag != EditorFlags.None) &&
              EditorCommandCatalog.All.Where(command => command.Kind != CommandKind.Toggle)
                  .All(command => command.ToggleFlag is null));

        var ready = EditorFlags.HasDocument | EditorFlags.IsIdle;
        Check("an item is enabled exactly when the flags it needs are set",
              EditorCommandCatalog.Find(EditorCommandCatalog.FileOpenImage)!
                  .IsEnabled(EditorFlags.None) == false &&
              EditorCommandCatalog.Find(EditorCommandCatalog.FileOpenImage)!
                  .IsEnabled(EditorFlags.HasDocument) == false &&
              EditorCommandCatalog.Find(EditorCommandCatalog.FileOpenImage)!
                  .IsEnabled(ready) == true &&
              EditorCommandCatalog.Find(EditorCommandCatalog.FileExit)!.IsEnabled(ready) == true);

        Check("a check mark follows only its own flag",
              EditorCommandCatalog.Find(EditorCommandCatalog.RetouchCompare)!
                  .IsChecked(ready) == false &&
              EditorCommandCatalog.Find(EditorCommandCatalog.RetouchCompare)!
                  .IsChecked(ready | EditorFlags.IsComparing) == true &&
              // A push item can never be checked, whatever the state says.
              EditorCommandCatalog.Find(EditorCommandCatalog.FileExport)!
                  .IsChecked(ready | EditorFlags.IsComparing) == false);

        Check("the recents submenu is built from the catalog's own two items",
              EditorCommandCatalog.EmptyRecentsTitle == "No Recent Files" &&
              EditorCommandCatalog.Find(EditorCommandCatalog.FileRecentClear)!.ParentId ==
              EditorCommandCatalog.FileOpenRecent &&
              EditorCommandCatalog.Find(EditorCommandCatalog.FileRecentClear)!
                  .IsEnabled(EditorFlags.HasRecents) == true &&
              EditorCommandCatalog.Find(EditorCommandCatalog.FileRecentClear)!
                  .IsEnabled(EditorFlags.None) == false);

        // Localization.swift:992 verbatim. A row that was clicked and found missing is
        // removed from the list, so the sentence is the only trace of it; if the wording
        // drifts, the two hosts tell the story of the same event differently.
        Check("a recent file that vanished is named in the macOS sentence",
              EditorCommandCatalog.RecentMissingMessage("one.jpg") ==
              "one.jpg is no longer at that location.");
    }

    /// <summary>
    /// The keyboard map, and the commands it reaches. This is where "no dead buttons"
    /// is proved: every item the menu offers must arrive at the handler named for it,
    /// and no key may be claimed twice or stolen from the host.
    /// </summary>
    private static void KeyboardMap()
    {
        var available = EditorCommandCatalog.Available();
        var target = new RecordingTarget();
        var flags = EditorFlags.None;
        var map = new WorkspaceCommandMap(target, () => flags);

        Check("the host binds every command the menu offers",
              map.Commands.Count == available.Count &&
              available.All(command => map.Find(command.Id) is not null));

        Check("an item the menu does not offer has no command",
              map.Find(EditorCommandCatalog.FileOpenRecent) is null &&
              map.Find("file.made.up") is null &&
              // A disabled item is rendered from the catalog but never bound, or a
              // key would answer a feature that does not exist.
              map.Find(EditorCommandCatalog.AppSettings) is null);

        // The renderer attaches a command exactly where RequiresHandler says one is
        // needed, and the map is built from that same predicate. Together they are why
        // a row cannot appear clickable with nothing behind it - and why a container
        // cannot be asked for an action it does not have: the host threw on startup,
        // before any window existed, when the builder demanded a command for the
        // Open Recent submenu.
        Check("the rows the renderer binds are exactly the rows the map carries",
              EditorCommandCatalog.All.Where(command => command.RequiresHandler)
                  .Select(command => command.Id).OrderBy(id => id, StringComparer.Ordinal)
                  .SequenceEqual(map.Commands.Keys.OrderBy(id => id, StringComparer.Ordinal)) &&
              EditorCommandCatalog.All.Where(command => !command.RequiresHandler)
                  .All(command => map.Find(command.Id) is null));

        // Each arm of the resolver is checked by what arrives at the target, so a
        // copy-paste that pointed two ids at one method shows up as a name mismatch.
        //
        // The running bits are switched on together with the idle bit on purpose. The cancel rows
        // require IsBatchRunning / IsExportRunning, so a state that leaves them out never reaches their
        // handler and the route stays unproved; a requirement is only ever "these bits are set", never
        // "this bit is clear", so adding them enables the two rows and changes nothing else. This is
        // coverage of the map, not a claim that the editor is idle and exporting at once.
        flags = EditorFlags.HasDocument | EditorFlags.IsIdle | EditorFlags.CanUndo |
                EditorFlags.CanRedo | EditorFlags.IsCropping | EditorFlags.IsDirty |
                EditorFlags.CanZoomIn | EditorFlags.CanZoomOut | EditorFlags.HasRecents |
                EditorFlags.IsBatchRunning | EditorFlags.IsExportRunning;
        target.Calls.Clear();
        foreach (var command in available)
        {
            map.Find(command.Id)!.Execute(null);
        }
        Check("every menu item runs its own handler, once",
              target.Calls.Count == available.Count &&
              available.All(command => target.Calls.Count(call => call == command.Id) == 1));

        Check("a command the catalog does not list is never reachable",
              target.Calls.Distinct(StringComparer.Ordinal).Count() == target.Calls.Count &&
              target.Calls.All(call => EditorCommandCatalog.Find(call) is not null));

        // The same map, on an empty editor: only the items that need nothing may run.
        target.Calls.Clear();
        var idleMap = new WorkspaceCommandMap(target, () => EditorFlags.None);
        foreach (var command in idleMap.Commands.Values)
        {
            command.Execute(null);
        }
        Check("an unmet editor state keeps a command from running",
              target.Calls.OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(
                  available.Where(command => command.Required == EditorFlags.None)
                      .Select(command => command.Id)
                      .OrderBy(id => id, StringComparer.Ordinal)));

        Check("the enabled answer is the catalog rule and nothing else",
              available.All(command =>
                  new WorkspaceCommand(command, () => EditorFlags.None, () => { })
                      .CanExecute(null) == (command.Required == EditorFlags.None) &&
                  new WorkspaceCommand(command, () => command.Required, () => { })
                      .CanExecute(null) == command.IsAvailableOnWindows));

        var bindings = map.InputBindings();
        var declared = EditorCommandCatalog.Gestures;
        Check("every declared gesture gets exactly one binding",
              bindings.Count == declared.Count && declared.Keys.All(gesture =>
                  bindings.Count(binding => binding.Gesture is KeyGesture key &&
                                           key.Key == (Key)Enum.Parse(typeof(Key),
                                                                      gesture.WindowsKeyName) &&
                                           key.Modifiers == Modifiers(gesture)) == 1));

        Check("a binding answers the command the catalog names for that key",
              declared.All(entry => bindings.Any(binding =>
                  ReferenceEquals(binding.Command, map.Find(entry.Value)))));

        Check("the text a menu draws is the Ctrl spelling of the same key",
              declared.Keys.All(gesture =>
                  gesture.Display == gesture.ModifierText + gesture.KeyGlyph &&
                  gesture.WindowsKeyName.Length > 0 &&
                  Enum.IsDefined(typeof(Key), gesture.WindowsKeyName)));

        Check("no command claims a key the host keeps for itself",
              declared.Keys.All(gesture =>
                  EditorCommandCatalog.ReservedGestures.Contains(gesture) == false));

        Check("the peek key is reserved and answers no command",
              EditorCommandCatalog.ReservedGestures.Count == 1 &&
              EditorCommandCatalog.ReservedGestures.Contains(
                  new CommandGesture(CommandKey.Space, CommandModifiers.None)) &&
              declared.ContainsKey(new CommandGesture(CommandKey.Space)) == false);

        Check("the two spellings of one physical intent are both registered",
              declared.ContainsKey(new CommandGesture(CommandKey.Plus, CommandModifiers.Ctrl)) &&
              declared.ContainsKey(new CommandGesture(CommandKey.Add, CommandModifiers.Ctrl)) &&
              declared.ContainsKey(new CommandGesture(CommandKey.Minus, CommandModifiers.Ctrl)) &&
              declared.ContainsKey(new CommandGesture(CommandKey.Subtract, CommandModifiers.Ctrl)) &&
              declared.ContainsKey(new CommandGesture(CommandKey.D0, CommandModifiers.Ctrl)) &&
              declared.ContainsKey(new CommandGesture(CommandKey.NumPad0, CommandModifiers.Ctrl)) &&
              declared[new CommandGesture(CommandKey.NumPad0, CommandModifiers.Ctrl)] ==
              EditorCommandCatalog.ViewZoomFit &&
              EditorCommandCatalog.Find(EditorCommandCatalog.ViewZoomFit)!.AlternateGesture ==
              new CommandGesture(CommandKey.NumPad0, CommandModifiers.Ctrl));

        Check("redo answers the Windows alias as well as the macOS shift",
              EditorCommandCatalog.Find(EditorCommandCatalog.EditRedo)!.Gesture ==
              new CommandGesture(CommandKey.Z, CommandModifiers.CtrlShift) &&
              EditorCommandCatalog.Find(EditorCommandCatalog.EditRedo)!.AlternateGesture ==
              new CommandGesture(CommandKey.Y, CommandModifiers.Ctrl) &&
              declared[new CommandGesture(CommandKey.Y, CommandModifiers.Ctrl)] ==
              EditorCommandCatalog.EditRedo);

        Check("cancel crop answers Escape, the key the host already holds while cropping",
              declared[new CommandGesture(CommandKey.Escape, CommandModifiers.None)] ==
              EditorCommandCatalog.EditCropCancel &&
              EditorCommandCatalog.Find(EditorCommandCatalog.EditCropCancel)!.Required ==
              EditorFlags.IsCropping);

        // The ⌘ strings are the parity claim of the whole slice, so they are compared
        // with the tokens the catalog carries instead of being read by eye.
        Check("the ⌘ text matches the gesture each command declares",
              EditorCommandCatalog.AppleGestureText.All(entry =>
                  EditorCommandCatalog.Find(entry.Key) is { } command &&
                  (command.Gesture is null
                      ? !command.IsAvailableOnWindows
                      : entry.Value.Contains(command.Gesture.Value
                            .AppleDisplay.ToUpperInvariant()))));

        // Escape is the host's own cancel key and has no macOS menu row, so the
        // table is required to cover the modifier gestures and nothing more.
        Check("every bound ⌘ shortcut has its macOS spelling on record",
              EditorCommandCatalog.All.Where(command => command.IsAvailableOnWindows &&
                  command.Gesture is { } gesture &&
                  gesture.Modifiers != CommandModifiers.None)
                  .All(command => EditorCommandCatalog.AppleGestureText
                      .ContainsKey(command.Id)) &&
              EditorCommandCatalog.AppleGestureText.Keys.All(id =>
                  EditorCommandCatalog.Find(id) is not null) &&
              EditorCommandCatalog.AppleGestureText.Count == 15);

        Check("a gesture with Ctrl spells itself as ⌘ and a bare key stays bare",
              declared.Keys.All(gesture =>
                  gesture.Modifiers.HasFlag(CommandModifiers.Ctrl)
                      ? gesture.AppleDisplay.Contains('⌘')
                      : gesture.Modifiers == CommandModifiers.None &&
                        gesture.AppleDisplay == "esc"));

        Check("the map refresh reaches every bound command exactly once",
              Raises(map, map.Commands.Count));

        // Gesture text is rendered from the same record the binding is built from, so
        // a menu cannot promise a key the window does not answer.
        Check("an item shows the gesture that is actually installed",
              available.Where(command => command.Gesture is not null).All(command =>
                  command.GestureText == command.Gesture!.Value.Display &&
                  declared.TryGetValue(command.Gesture.Value, out var id) && id == command.Id));
    }

    /// <summary>
    /// The recent-files list: order, cap, de-duplication, pruning, clearing, and
    /// reading a file left behind by a crash or an older build.
    /// </summary>
    private static void Recents(string root)
    {
        var directory = Path.Combine(root, "recents");
        var always = new Func<string, bool>(_ => true);
        var store = new RecentFilesStore(directory, always);
        Check("a new store starts empty and names the host's file",
              store.HasEntries == false &&
              Path.GetFileName(store.FilePath) == RecentFilesStore.FileName &&
              RecentFilesStore.FileName == "recent-files.json");

        store.Record(@"C:\photos\one.jpg", false);
        store.Record(@"C:\photos\two.retouch", true);
        Check("the newest open is the first entry",
              store.Entries.Count == 2 &&
              store.Entries[0].Path == @"C:\photos\two.retouch" &&
              store.Entries[0].IsProject &&
              store.Entries[1].Path == @"C:\photos\one.jpg" &&
              !store.Entries[1].IsProject);

        Check("an entry is named the way macOS names it, extension included",
              store.Entries[0].Name == "two.retouch" && store.Entries[1].Name == "one.jpg" &&
              RecentEntry.DisplayNameFor(@"C:\photos\sub\three.png") == "three.png" &&
              RecentEntry.DisplayNameFor(@"C:\photos\tail\\") == "");

        store.Record(@"C:\photos\one.jpg", false);
        Check("repeating an open moves it up instead of doubling it",
              store.Entries.Count == 2 && store.Entries[0].Path == @"C:\photos\one.jpg");

        Check("the same path in another case is the same entry",
              store.Remove(@"c:\photos\ONE.jpg") && store.Entries.Count == 1 &&
              store.Remove(@"C:\photos\gone.jpg") == false);

        for (var index = 3; index <= 12; index++)
        {
            store.Record($@"C:\photos\n{index}.jpg", false);
        }
        Check("the list stops at the macOS limit of eight",
              store.Entries.Count == RecentFilesStore.Limit &&
              store.Entries[0].Path == @"C:\photos\n12.jpg" &&
              store.Entries[7].Path == @"C:\photos\n5.jpg");

        Check("a written list is read back in the same order",
              new RecentFilesStore(directory, always).Entries
                  .Select(entry => entry.Path)
                  .SequenceEqual(store.Entries.Select(entry => entry.Path)));

        Check("the list is one JSON file and no temporary survives the write",
              File.Exists(store.FilePath) &&
              Directory.EnumerateFiles(directory).Count() == 1 &&
              File.ReadAllText(store.FilePath).Contains("\"entries\"", StringComparison.Ordinal));

        var gone = @"C:\photos\n12.jpg";
        Check("reading drops a path that no longer exists",
              new RecentFilesStore(directory, path => path != gone).Entries.Count ==
              RecentFilesStore.Limit - 1 &&
              new RecentFilesStore(directory, path => path != gone).Entries
                  .All(entry => entry.Path != gone));

        // A store whose "exists" answer is a set the test controls, which is the only
        // way to watch a path die between two opens.
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\photos\kept.jpg", @"C:\photos\gone.jpg", @"C:\photos\third.jpg",
        };
        var pruning = new RecentFilesStore(Path.Combine(directory, "pruning"), live.Contains);
        pruning.Record(@"C:\photos\kept.jpg", false);
        pruning.Record(@"C:\photos\gone.jpg", false);
        pruning.Record(@"C:\photos\third.jpg", false);
        live.Remove(@"C:\photos\gone.jpg");
        pruning.Record(@"C:\photos\kept.jpg", true);
        Check("a path that died since it was listed is dropped on the next open",
              pruning.Entries.Count == 2 &&
              pruning.Entries[0].Path == @"C:\photos\kept.jpg" &&
              pruning.Entries[0].IsProject &&
              pruning.Entries.All(entry => entry.Path != @"C:\photos\gone.jpg"));

        Check("the pruned list is what the next launch reads",
              new RecentFilesStore(Path.Combine(directory, "pruning"), _ => true).Entries
                  .Select(entry => entry.Path)
                  .SequenceEqual(pruning.Entries.Select(entry => entry.Path)));

        Check("a list with nothing dead reports no change", pruning.Prune() == false);

        var byHand = new RecentFilesStore(Path.Combine(directory, "by-hand"), always);
        byHand.Write(new[] { new RecentEntry(@"C:\photos\x.retouch", true, "x") });
        Check("a written list is one file, read back whole, with no temporary left",
              RecentFilesStore.Read(byHand.FilePath, always).Single() is
              { Path: @"C:\photos\x.retouch", IsProject: true, Name: "x" } &&
              Directory.EnumerateFiles(Path.Combine(directory, "by-hand")).Count() == 1);

        // The list is convenience, never content: a location that cannot be written
        // must cost the next launch its history and nothing else.
        var blocker = Path.Combine(root, "blocker.txt");
        File.WriteAllText(blocker, "not a directory");
        var failing = new RecentFilesStore(Path.Combine(blocker, "recents"), always);
        Check("a store that cannot write keeps working in memory",
              Run(() => failing.Record(@"C:\photos\after.jpg", false)) &&
              failing.Entries.Count == 1 && File.Exists(failing.FilePath) == false);

        store.Clear();
        Check("clearing empties the list and the file says so",
              store.HasEntries == false &&
              File.ReadAllText(store.FilePath).Contains("[]", StringComparison.Ordinal) &&
              new RecentFilesStore(directory, always).HasEntries == false);

        // The store must never be the reason the app does not start.
        File.WriteAllText(store.FilePath, "{ this is not json");
        Check("a corrupt list reads as no history",
              RecentFilesStore.Read(store.FilePath, always).Count == 0 &&
              new RecentFilesStore(directory, always).HasEntries == false);

        File.WriteAllText(store.FilePath, "");
        Check("an empty file reads as no history",
              RecentFilesStore.Read(store.FilePath, always).Count == 0);

        File.WriteAllText(store.FilePath, "[1,2,3]");
        Check("a file of the wrong shape reads as no history",
              RecentFilesStore.Read(store.FilePath, always).Count == 0);

        File.WriteAllText(store.FilePath,
            """{"version":1,"entries":[{"path":"C:\\photos\\kept.jpg","project":true,"name":"kept"},""" +
            """{"project":false,"name":"no path"},{"path":"C:\\photos\\unnamed.retouch"},""" +
            """{"path":"C:\\photos\\gone.jpg"}]}""");
        var tolerant = RecentFilesStore.Read(store.FilePath,
                                            path => !path.EndsWith("gone.jpg", StringComparison.Ordinal));
        Check("a malformed entry is skipped and a missing name is derived",
              tolerant.Count == 2 &&
              tolerant[0] is { Path: @"C:\photos\kept.jpg", IsProject: true, Name: "kept" } &&
              tolerant[1] is { Path: @"C:\photos\unnamed.retouch", IsProject: false,
                               Name: "unnamed.retouch" });

        var crowded = string.Join(",", Enumerable.Range(1, 20).Select(index =>
            $$"""{"path":"C:\\photos\\m{{index}}.jpg"}"""));
        File.WriteAllText(store.FilePath, $$"""{"version":1,"entries":[{{crowded}}]}""");
        Check("a list longer than the limit is cut to it on the way in",
              RecentFilesStore.Read(store.FilePath, always).Count == RecentFilesStore.Limit);

        File.Delete(store.FilePath);
        Check("a missing file is no history rather than a failure",
              RecentFilesStore.Read(store.FilePath, always).Count == 0 &&
              new RecentFilesStore(directory, always).HasEntries == false);

        var overrideValue = Environment.GetEnvironmentVariable("RETOUCHSTUDIO_RECENTS");
        try
        {
            Environment.SetEnvironmentVariable("RETOUCHSTUDIO_RECENTS", directory);
            Check("the harness override moves the whole store off the profile",
                  RecentFilesStore.DefaultDirectory() == directory &&
                  new RecentFilesStore().FilePath ==
                  Path.Combine(directory, RecentFilesStore.FileName));

            Environment.SetEnvironmentVariable("RETOUCHSTUDIO_RECENTS", null);
            Check("with no override the list lives under the user's local state",
                  RecentFilesStore.DefaultDirectory().EndsWith(
                      Path.Combine("Retouch Studio", "Recents"), StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable("RETOUCHSTUDIO_RECENTS", overrideValue);
        }
    }

    /// <summary>The non-modal notice surface: expiry, stickiness, de-duplication, cap.</summary>
    private static void Toasts()
    {
        var start = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(1));
        var queue = new ToastQueue();

        var info = queue.Report("the folder is ready", ToastKind.Information, "Export", start);
        Check("a card shows its headline and its detail as one line",
              info.DisplayLine == "Export: the folder is ready" && info.IsSticky == false);

        queue.Report("still working", ToastKind.Information, null, start);
        Check("the newest card is last",
              queue.Items.Count == 2 && queue.Items[1].Text == "still working" &&
              queue.IsEmpty == false && queue.HasError == false);

        Check("a card stays for its whole window and then leaves",
              queue.Expire(start + ToastQueue.AutoDismiss - TimeSpan.FromMilliseconds(1)).Count == 0 &&
              queue.Items.Count == 2 &&
              queue.Expire(start + ToastQueue.AutoDismiss).Count == 2 && queue.IsEmpty);

        Check("the auto-dismiss window is the macOS six seconds",
              ToastQueue.AutoDismiss == TimeSpan.FromSeconds(6) && ToastQueue.MaxStack == 4);

        var error = queue.Report("the file is locked", ToastKind.Error,
                                 "The photo could not be opened", start);
        Check("an error is one sentence a check can match",
              error.DisplayLine ==
              "The photo could not be opened: the file is locked" && error.IsSticky);

        // The corrupt photo on this host arrives with an empty message, and a card that
        // reads "The photo could not be opened: " looks like a truncated string rather
        // than a finished sentence. The detail is dropped when there is nothing to say.
        Check("a failure with no detail is the headline alone",
              ToastMessage.Join("The photo could not be opened", "") ==
              "The photo could not be opened" &&
              ToastMessage.Join(null, "the folder is ready") == "the folder is ready");
        var bare = new ToastQueue();
        bare.Report("", ToastKind.Error, "The photo could not be opened", start);
        var detailless = bare.Report("", ToastKind.Error, "The photo could not be opened",
                                     start + TimeSpan.FromMinutes(1));
        Check("the card and the repeat match use the same line",
              bare.Items.Count == 1 && detailless.DisplayLine == "The photo could not be opened");

        queue.Expire(start + TimeSpan.FromMinutes(30));
        Check("an error stays until it is dismissed",
              queue.Items.Count == 1 && queue.HasError && queue.Items[0].Id == error.Id);

        var repeat = queue.Report("the file is locked", ToastKind.Error,
                                 "The photo could not be opened",
                                 start + TimeSpan.FromMinutes(2));
        Check("a repeat of the same failure renews the card instead of stacking it",
              queue.Items.Count == 1 && repeat.Id == error.Id &&
              queue.Items[0].RaisedAt == start + TimeSpan.FromMinutes(2));

        queue.Report("the disk is full", ToastKind.Error, "Save", start);
        Check("a different error joins the stack", queue.Items.Count == 2 && queue.HasError);

        for (var index = 0; index < 8; index++)
        {
            queue.Report($"note {index}", ToastKind.Information, null, start);
        }
        Check("the stack is capped so a failing loop cannot bury the window",
              queue.Items.Count == ToastQueue.MaxStack &&
              queue.Items[^1].Text == "note 7" &&
              queue.Items.All(item => !item.IsSticky));

        Check("dismissing by id removes exactly one card",
              queue.Dismiss(queue.Items[0].Id) &&
              queue.Items.Count == ToastQueue.MaxStack - 1 &&
              queue.Dismiss(Guid.Empty) == false);

        queue.Clear();
        Check("clearing empties the queue", queue.IsEmpty && queue.HasError == false);

        var now = start;
        var surface = new ToastSurface(() => now);
        var card = surface.Report("nothing to compare yet", ToastKind.Warning, "Compare");
        Check("the surface mirrors what the queue holds",
              surface.Items.Count == 1 && surface.Items[0].Id == card.Id &&
              surface.Queue.Count == 1 && surface.IsEmpty == false);

        surface.Report("nothing to compare yet", ToastKind.Warning, "Compare");
        Check("a steady state repaints nothing",
              surface.Items.Count == 1 && ReferenceEquals(surface.Items[0], card));

        now = start + ToastQueue.AutoDismiss;
        surface.Expire();
        Check("the surface expires a card that is done", surface.Items.Count == 0 && surface.IsEmpty);

        var sticky = surface.Report("the export failed", ToastKind.Error,
                                    "The photo could not be exported");
        now += TimeSpan.FromMinutes(5);
        surface.Expire();
        Check("an error survives the surface timer",
              surface.HasError && surface.Items.Single().Id == sticky.Id);

        Check("the dismiss command takes the card itself",
              surface.DismissCommand.CanExecute(sticky) == true &&
              Run(() => surface.DismissCommand.Execute(sticky)) && surface.IsEmpty);

        surface.Report("a note", ToastKind.Information);
        Check("a command handed something that is not a card changes nothing",
              Run(() => surface.DismissCommand.Execute("not a card")) &&
              surface.Items.Count == 1 && surface.Items[0].Text == "a note");

        surface.Clear();
        Check("the host can drop every card when a window closes", surface.IsEmpty);
    }

    /// <summary>
    /// The rail: only entries this host backs, enabled and checked from the same flags
    /// the menu uses, so the two surfaces cannot disagree about what is reachable.
    /// </summary>
    private static void Rail()
    {
        var visible = ShellModeCatalog.VisibleModes();
        Check("the rail shows only modes this host backs",
              visible.Count == 4 &&
              string.Join(",", visible.Select(mode => mode.Id)) == "tone,crop,compare,export" &&
              visible.All(mode => mode.IsVisibleOnWindows));

        Check("a rail entry either names an inspector section or switches the canvas",
              visible.All(mode => mode.IsToggle ^ mode.TargetSection is not null));

        Check("the navigation entries name three distinct sections that exist",
              visible.Where(mode => mode.TargetSection is not null)
                  .Select(mode => mode.TargetSection)
                  .Distinct(StringComparer.Ordinal).Count() == 3 &&
              visible.Where(mode => mode.TargetSection is not null).All(mode =>
                  mode.TargetSection is ShellModeCatalog.SectionTone
                      or ShellModeCatalog.SectionCrop
                      or ShellModeCatalog.SectionExport) &&
              ShellModeCatalog.SectionTone == "inspector.tone" &&
              ShellModeCatalog.SectionCrop == "inspector.crop" &&
              ShellModeCatalog.SectionExport == "inspector.export");

        Check("the deferred modes stay off the rail, each with a plain reason and a row",
              ShellModeCatalog.DeferredModes().Count == 10 &&
              ShellModeCatalog.DeferredModes().All(mode =>
                  mode.UnavailableReason is { Length: > 0 } reason &&
                  !Program.UsesInternalJargon(reason) &&
                  mode.ParityRow is { Length: > 0 }) &&
              ShellModeCatalog.Modes.Count ==
              visible.Count + ShellModeCatalog.DeferredModes().Count);

        Check("a rail entry describes more than its own label",
              visible.All(mode => mode.Title.Length > 0 &&
                                  mode.Description.Length > mode.Title.Length) &&
              ShellModeCatalog.Modes.All(mode => mode.AppleMode is null ||
                                                mode.AppleMode.Length > 0));

        Check("the rail can be read back by id",
              ShellModeCatalog.Find("compare")!.IsToggle &&
              ShellModeCatalog.Find("tone")!.TargetSection == ShellModeCatalog.SectionTone &&
              ShellModeCatalog.Find("skin") is { IsVisibleOnWindows: false } &&
              ShellModeCatalog.Find("nonexistent") is null);

        var flags = EditorFlags.HasDocument;
        Check("a rail entry is enabled by the flags it names",
              ShellModeCatalog.IsEnabled(ShellModeCatalog.Find("tone")!, EditorFlags.None) == false &&
              ShellModeCatalog.IsEnabled(ShellModeCatalog.Find("tone")!, flags) &&
              ShellModeCatalog.IsEnabled(ShellModeCatalog.Find("skin")!,
                                        flags | EditorFlags.IsIdle) == false);

        var converter = new ModeStateConverter();
        var tone = ShellModeCatalog.Find("tone")!;
        var compare = ShellModeCatalog.Find("compare")!;
        Check("the enabled binding is the catalog rule, not a XAML guess",
              (bool)converter.Convert([tone, EditorFlags.None], typeof(bool), "enabled",
                                      CultureInfo.InvariantCulture) == false &&
              (bool)converter.Convert([tone, flags], typeof(bool), "enabled",
                                      CultureInfo.InvariantCulture) &&
              (bool)converter.Convert([compare, flags | EditorFlags.IsComparing], typeof(bool),
                                      "enabled", CultureInfo.InvariantCulture));

        Check("compare reads the canvas and a destination reads the active entry",
              (bool)converter.Convert([compare, flags], typeof(bool), "checked",
                                      CultureInfo.InvariantCulture) == false &&
              (bool)converter.Convert([compare, flags | EditorFlags.IsComparing, "crop"],
                                      typeof(bool), "checked",
                                      CultureInfo.InvariantCulture) &&
              (bool)converter.Convert([tone, flags, "tone"], typeof(bool), "checked",
                                      CultureInfo.InvariantCulture) &&
              (bool)converter.Convert([tone, flags, "crop"], typeof(bool), "checked",
                                      CultureInfo.InvariantCulture) == false);

        Check("an entry that cannot be used is never shown as the current one",
              (bool)converter.Convert([tone, EditorFlags.None, "tone"], typeof(bool), "checked",
                                      CultureInfo.InvariantCulture) == false);

        Check("a binding the rail cannot read is off rather than an exception",
              (bool)converter.Convert(["not a mode"], typeof(bool), "enabled",
                                      CultureInfo.InvariantCulture) == false &&
              (bool)converter.Convert([tone, flags], typeof(bool), "checked",
                                      CultureInfo.InvariantCulture) == false &&
              Throwing(() => converter.ConvertBack(true, [typeof(object)], "x",
                                                  CultureInfo.InvariantCulture)));

        var selected = new List<ShellMode>();
        var announced = new List<string?>();
        var nav = new ShellNavigation(() => flags, selected.Add);
        nav.PropertyChanged += (_, args) => announced.Add(args.PropertyName);

        Check("clicking an entry navigates once and marks itself active",
              Run(() => nav.Select(tone)) && selected.Single() == tone &&
              nav.ActiveId == "tone" && announced.Contains("ActiveId"));

        Check("a mode the host does not have is never navigated",
              Run(() => nav.Select(ShellModeCatalog.Find("skin")!)) &&
              selected.Count == 1 && nav.ActiveId == "tone");

        Check("a destination without a document does not answer",
              Run(() =>
              {
                  flags = EditorFlags.None;
                  nav.Select(compare);
              }) && selected.Count == 1);

        flags = EditorFlags.HasDocument;
        Check("a toggle acts on the canvas without stealing the active entry",
              Run(() => nav.Select(compare)) && selected.Count == 2 &&
              selected[^1] == compare && nav.ActiveId == "tone");

        Check("the rail exposes the catalog's visible entries and its live flags",
              nav.Modes.SequenceEqual(visible) && nav.Flags == flags);

        flags = EditorFlags.HasDocument | EditorFlags.IsIdle;
        nav.Refresh();
        Check("a refresh re-announces the state the rail binds",
              announced.Contains("Flags") && announced[^1] == "ActiveId" &&
              nav.Flags == flags);

        Check("the window can mark what the inspector is already showing",
              Run(() => nav.SetActive("crop")) && nav.ActiveId == "crop" &&
              Run(() => nav.SetActive(null)) && nav.ActiveId is null);

        Check("the rail's own command selects an entry",
              nav.SelectCommand.CanExecute(null) &&
              Run(() => nav.SelectCommand.Execute(tone)) && selected.Count == 3 &&
              nav.ActiveId == "tone");

        Check("something that is not an entry is ignored",
              Run(() => nav.Select("tone")) && selected.Count == 3);
    }

    /// <summary>
    /// The rows the builder puts in the menu, read from the element tree rather than from
    /// the catalog that describes them.
    ///
    /// A catalog check proves a rule about the data and can still miss what the renderer
    /// does with it, and the recent list is where that gap showed on the host: the store was
    /// empty, the builder had an empty-state row for it, and the popup announced no rows at
    /// all. Reading the items here cannot reproduce a popup that never realizes, but it can
    /// prove the half the window is responsible for - that the builder emits a readable row,
    /// that a file name survives into it, and that the list is re-read when the submenu
    /// opens - so a future regression in the builder is a failing check rather than a
    /// screenshot nobody took.
    /// </summary>
    private static void MenuSurface()
    {
        Exception? failure = null;
        // WPF wants a message-pumping apartment for these controls, and the application object that
        // owns the four menu templates belongs to the thread that made it, so the surface is read on
        // the harness's shared UI thread instead of on a thread of its own. Two threads each
        // building an application is not possible in one process, and it is what kept a window-load
        // check from existing until now.
        try
        {
            UiThread.Run(MenuRows);
        }
        catch (Exception error)
        {
            failure = error;
        }
        if (failure is not null)
        {
            throw failure;
        }
    }

    private static void MenuRows()
    {
        // The real application object, constructed and never started. App.xaml is what owns
        // the four menu templates, and Populate reads them off Application.Current, so this
        // is the cheapest way to make a key the builder asks for and the markup does not
        // define fail as a check instead of as a window that cannot open. UiThread built it
        // and read App.xaml into it before this method runs.
        var target = new RecordingTarget();
        var flags = EditorFlags.None;
        var menu = new Menu();
        var builder = MenuBarBuilder.Populate(
            menu, new WorkspaceCommandMap(target, () => flags), target);
        var recent = Row(menu, EditorCommandCatalog.FileOpenRecent);

        // The empty state is a row, not an absence: an opened submenu that announces nothing
        // is indistinguishable from a menu that failed to fill.
        Check("an empty recent list still shows a row",
              recent.Items.Count == 2 &&
              recent.Items[0] is MenuItem { IsEnabled: false } nothing &&
              TextOf(nothing) == EditorCommandCatalog.EmptyRecentsTitle &&
              // A row that states a condition is not an action, so it must not look like one.
              nothing.Command is null && string.IsNullOrEmpty(nothing.InputGestureText));

        // P5: the empty-state row carries a stable automation id, so an inspector finds it
        // by id and the found row says the expected text - both halves, because an id alone
        // proves nothing about which row it landed on.
        Check("the empty recent row is findable by id and says No Recent Files",
              recent.Items.OfType<MenuItem>()
                  .FirstOrDefault(i => Equals(i.GetValue(AutomationProperties.AutomationIdProperty),
                                              "menu.recent.empty"))
                  is { IsEnabled: false } byId &&
              TextOf(byId) == "No Recent Files" &&
              EditorCommandCatalog.EmptyRecentsTitle == "No Recent Files");

        Check("clearing an empty list is offered but ruled off",
              recent.Items[1] is MenuItem { Command: WorkspaceCommand clear } &&
              !clear.CanExecute(null));

        // Two entries, the way the store hands them over: name is the last path component,
        // underscore and all. WPF reads a string header as access-key markup and drops the
        // first underscore, which is how F01_portrait_srgb_8.png announced itself as
        // "F01portrait_srgb_8.png" to automation on this host.
        target.Entries.Add(new RecentEntry(
            "C:\\photos\\F01_portrait_srgb_8.png", false, "F01_portrait_srgb_8.png"));
        target.Entries.Add(new RecentEntry("C:\\work\\studio.rstudio", true, "studio.rstudio"));
        flags = EditorFlags.HasDocument | EditorFlags.IsIdle | EditorFlags.HasRecents;
        builder.RebuildRecents();

        Check("recent rows, a divider and the clear row are the whole submenu",
              recent.Items.Count == 4 && recent.Items[2] is Separator &&
              recent.Items[3] is MenuItem { Command: WorkspaceCommand nowClear } &&
              nowClear.CanExecute(null));

        // P5: entry rows carry position-based ids distinct from every catalog command id,
        // stable across a rebuild that re-reads the same store.
        Check("recent entry rows carry stable menu.recent.n ids",
              recent.Items[0] is MenuItem firstId &&
              Equals(firstId.GetValue(AutomationProperties.AutomationIdProperty), "menu.recent.0") &&
              recent.Items[1] is MenuItem secondId &&
              Equals(secondId.GetValue(AutomationProperties.AutomationIdProperty), "menu.recent.1"));

        Check("a recent row says the name the folder says",
              recent.Items[0] is MenuItem { IsEnabled: true } first &&
              TextOf(first) == "F01_portrait_srgb_8.png" &&
              // The header is content rather than markup, which is what keeps it that way.
              first.Header is TextBlock);

        Check("a recent row points at the path behind the name",
              ((MenuItem)recent.Items[0]).ToolTip as string == "C:\\photos\\F01_portrait_srgb_8.png" &&
              ((MenuItem)recent.Items[1]).ToolTip as string == "C:\\work\\studio.rstudio");

        // A recent row is data rather than a catalog command, so it is bound with a click
        // handler in the builder. Raising the event is what a real click does downstream.
        target.Calls.Clear();
        ((MenuItem)recent.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check("choosing a row hands that entry to the window",
              target.Calls.SequenceEqual(new[] { EditorCommandCatalog.FileOpenRecent }));

        // The list is read when the submenu opens, never cached, because a file can be
        // deleted between two reads. Flags move with it the way the window computes them.
        target.Entries.Clear();
        flags = EditorFlags.None;
        recent.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
        Check("the rows are re-read when the submenu opens",
              recent.Items.Count == 2 &&
              recent.Items[0] is MenuItem { IsEnabled: false } reopened &&
              TextOf(reopened) == EditorCommandCatalog.EmptyRecentsTitle &&
              // P5: the id survives the rebuild - the reopened empty state is the same id.
              Equals(reopened.GetValue(AutomationProperties.AutomationIdProperty),
                     "menu.recent.empty") &&
              recent.Items[1] is MenuItem { Command: WorkspaceCommand offAgain } &&
              !offAgain.CanExecute(null));

        Check("the bar carries the six catalog sections in order",
              menu.Items.OfType<MenuItem>().Select(top => top.Header as string)
                  .SequenceEqual(new[] { "File", "Edit", "View", "Retouch", "Window", "Help" }));

        // The macOS Settings pane has no Windows equivalent yet, and the slice says so in
        // the menu rather than opening something that is not that pane: disabled, with the
        // reason as its tooltip, and no command behind it for a key to reach.
        Check("a feature the host does not have is a stated reason, not a dead row",
              Row(menu, EditorCommandCatalog.AppSettings) is
                  { IsEnabled: false, Command: null } settings &&
              settings.ToolTip is string reason && reason.Length > 0 &&
              string.IsNullOrEmpty(settings.InputGestureText));
    }

    /// <summary>
    /// Finds a built row by the automation id the builder assigns, which is the same string
    /// the UI harness searches for - so a row the harness looks for has to exist here too.
    /// </summary>
    private static MenuItem Row(Menu menu, string id) =>
        menu.Items.OfType<MenuItem>()
            .SelectMany(top => top.Items.OfType<MenuItem>())
            .FirstOrDefault(item => Equals(
                item.GetValue(AutomationProperties.AutomationIdProperty), "menu." + id))
            ?? throw new InvalidOperationException($"the builder emitted no row for {id}");

    /// <summary>The name a row shows, whichever header shape it was handed.</summary>
    private static string TextOf(MenuItem item) => item.Header switch
    {
        string text => text,
        TextBlock block => block.Text,
        _ => item.Header?.ToString() ?? string.Empty,
    };

    /// <summary>
    /// Reports through the runner's own counters, so a workspace check reads and fails
    /// exactly like every other check in this project.
    /// </summary>
    private static void Check(string name, bool condition) => Program.Check(name, condition);

    private static ModifierKeys Modifiers(CommandGesture gesture) => gesture.Modifiers switch
    {
        CommandModifiers.None => ModifierKeys.None,
        CommandModifiers.Ctrl => ModifierKeys.Control,
        CommandModifiers.Shift => ModifierKeys.Shift,
        _ => ModifierKeys.Control | ModifierKeys.Shift,
    };

    private static bool Raises(WorkspaceCommandMap map, int expected)
    {
        var raised = 0;
        foreach (var command in map.Commands.Values)
        {
            command.CanExecuteChanged += (_, _) => raised++;
        }
        map.Refresh();
        return raised == expected;
    }

    private static bool Run(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool Throwing(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>
    /// The window, as far as the map is concerned: every handler records the catalog id
    /// it is supposed to answer, so a mis-wired arm is visible as a name mismatch.
    /// </summary>
    private sealed class RecordingTarget : IEditorCommandTarget
    {
        public List<string> Calls { get; } = new();

        /// <summary>What the window's recent store hands the menu on the next read.</summary>
        public List<RecentEntry> Entries { get; } = new();

        public IReadOnlyList<RecentEntry> RecentEntries() => Entries;

        public void OpenRecent(RecentEntry entry) => Note(EditorCommandCatalog.FileOpenRecent);

        public void OpenImage() => Note(EditorCommandCatalog.FileOpenImage);
        public void OpenProject() => Note(EditorCommandCatalog.FileOpenProject);
        public void ClearRecents() => Note(EditorCommandCatalog.FileRecentClear);
        public void CloseWindow() => Note(EditorCommandCatalog.FileCloseWindow);
        public void SaveProject() => Note(EditorCommandCatalog.FileSaveProject);
        public void SaveProjectAs() => Note(EditorCommandCatalog.FileSaveProjectAs);
        public void Export() => Note(EditorCommandCatalog.FileExport);
        public void BatchExport() => Note(EditorCommandCatalog.FileBatchExport);
        public void CancelBatchExport() => Note(EditorCommandCatalog.FileCancelBatch);
        public void CancelExport() => Note(EditorCommandCatalog.FileCancelExport);
        public void ShowModelManager() => Note(EditorCommandCatalog.RetouchModels);
        public void Exit() => Note(EditorCommandCatalog.FileExit);
        public void Undo() => Note(EditorCommandCatalog.EditUndo);
        public void Redo() => Note(EditorCommandCatalog.EditRedo);
        public void RotateLeft() => Note(EditorCommandCatalog.EditRotateLeft);
        public void RotateRight() => Note(EditorCommandCatalog.EditRotateRight);
        public void Flip() => Note(EditorCommandCatalog.EditFlip);
        public void BeginCrop() => Note(EditorCommandCatalog.EditCropOpen);
        public void ApplyCrop() => Note(EditorCommandCatalog.EditCropApply);
        public void CancelCrop() => Note(EditorCommandCatalog.EditCropCancel);
        public void ZoomIn() => Note(EditorCommandCatalog.ViewZoomIn);
        public void ZoomOut() => Note(EditorCommandCatalog.ViewZoomOut);
        public void FitToWindow() => Note(EditorCommandCatalog.ViewZoomFit);
        public void ResetAdjustments() => Note(EditorCommandCatalog.RetouchReset);
        public void ToggleCompare() => Note(EditorCommandCatalog.RetouchCompare);
        public void MinimizeWindow() => Note(EditorCommandCatalog.WindowMinimize);
        public void ToggleWindowZoom() => Note(EditorCommandCatalog.WindowZoom);

        private void Note(string id) => Calls.Add(id);
    }
}
