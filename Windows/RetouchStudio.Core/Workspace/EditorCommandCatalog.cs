namespace RetouchStudio.Core.Workspace;

/// <summary>
/// The command tree the Windows menu bar renders, and the single place the
/// keyboard map is written down.
///
/// <c>App.swift:208-314</c> is the authority for the titles and the ⌘ map; the
/// section names are the Windows spelling of the same groups (File, Edit, View,
/// Retouch, Window, Help). Every title here is the English string from
/// <c>Localization.swift</c> that the Swift tree prints, so the two hosts name
/// the same command the same way.
///
/// An item is <em>unavailable</em> when the Windows host has no feature behind
/// it. Such an item is rendered disabled with a reason, and its gesture is never
/// registered, so a key cannot be swallowed by a command that cannot run. The
/// host binds every available id to a handler;
/// <c>RetouchStudio.Tests</c> asserts that the two sets are equal, which is what
/// makes a dead menu item a test failure instead of a user discovery.
/// </summary>
public static class EditorCommandCatalog
{
    // Ids are stable strings so a retitled item never breaks a binding, a test
    // or the recents menu that is built at run time.
    public const string FileOpenImage = "file.open.image";
    public const string FileOpenProject = "file.open.project";
    public const string FileOpenRecent = "file.open.recent";
    public const string FileRecentClear = "file.recent.clear";
    public const string FileCloseWindow = "file.close.window";
    public const string FileSaveProject = "file.save.project";
    public const string FileSaveProjectAs = "file.save.project.as";
    public const string FileExport = "file.export";
    public const string FileBatchExport = "file.export.batch";
    public const string FileCancelBatch = "file.cancel.batch";
    public const string FileCancelExport = "file.cancel.export";
    public const string AppSettings = "app.settings";
    public const string FileExit = "file.exit";
    public const string EditUndo = "edit.undo";
    public const string EditRedo = "edit.redo";
    public const string EditRotateLeft = "edit.rotate.left";
    public const string EditRotateRight = "edit.rotate.right";
    public const string EditFlip = "edit.flip";
    public const string EditCropOpen = "edit.crop.open";
    public const string EditCropApply = "edit.crop.apply";
    public const string EditCropCancel = "edit.crop.cancel";
    public const string ViewZoomIn = "view.zoom.in";
    public const string ViewZoomOut = "view.zoom.out";
    public const string ViewZoomFit = "view.zoom.fit";
    public const string RetouchSmartAnalyze = "retouch.smart.analyze";
    public const string RetouchReset = "retouch.reset";
    public const string RetouchCompare = "retouch.compare";
    public const string RetouchFaceOverlay = "retouch.face.overlay";
    /// <summary>
    /// The model manager. macOS opens it from a bar button and gives it no menu row; this build
    /// moves the bar's bottom strip into the canvas, so the row is what keeps the action
    /// discoverable once the button is gone. See the reason in the table below.
    /// </summary>
    public const string RetouchModels = "retouch.models";
    public const string WindowMinimize = "window.minimize";
    public const string WindowZoom = "window.zoom";
    public const string HelpAbout = "help.about";
    public const string HelpTutorial = "help.tutorial";
    public const string HelpContents = "help.contents";

    /// <summary>
    /// The reasons an item is disabled. Each is the plain sentence a person reads as the menu
    /// tooltip, and each carries its parity row separately in the table below: the second window's
    /// report found "(parity row M42)" printed in a tooltip, which tells the reader nothing they can
    /// act on. See <c>ToolRailEntry.ParityRow</c> for the same split on the tool bar.
    /// </summary>
    public const string ReasonSmartAnalyze =
        "Smart Analyze needs the face and skin models, which are not installed in this version.";
    public const string ReasonFaceOverlay =
        "The face overlay needs the landmark model, which is not installed in this version.";
    public const string ReasonSettings = "Settings are not in this version yet.";
    public const string ReasonInfoWindows = "This window is not in this version yet.";

    /// <summary>
    /// What the Open Recent submenu says when there is nothing in it - the macOS
    /// <c>openRecentEmpty</c> string, shown disabled because a row that looks
    /// clickable and opens nothing reads as a broken menu.
    /// </summary>
    public const string EmptyRecentsTitle = "No Recent Files";

    /// <summary>
    /// What the shell says when a recent row's file is gone - the macOS
    /// <c>Localization.recentMissing</c> sentence (<c>Localization.swift:992</c>),
    /// which the macOS status pill shows while removing the entry. A function rather
    /// than a constant because the name is in it, and here rather than in the window
    /// so the wording and the check that pins it read the same source.
    /// </summary>
    public static string RecentMissingMessage(string name) =>
        $"{name} is no longer at that location.";

    /// <summary>English titles of <c>Localization.swift</c>, keyed by the menu header.</summary>
    public static string Title(CommandSection section) => section switch
    {
        CommandSection.File => "File",
        CommandSection.Edit => "Edit",
        CommandSection.View => "View",
        CommandSection.Retouch => "Retouch",
        CommandSection.Window => "Window",
        CommandSection.Help => "Help",
        _ => section.ToString(),
    };

    private static readonly EditorCommand[] Commands =
    {
        // CommandGroup(replacing: .newItem) - open, recent, close.
        New(FileOpenImage, CommandSection.File, "Open Image…",
            gesture: Ctrl(CommandKey.O), required: EditorFlags.IsIdle),
        New(FileOpenProject, CommandSection.File, "Open Project…",
            gesture: CtrlShift(CommandKey.O), required: EditorFlags.IsIdle),
        New(FileOpenRecent, CommandSection.File, "Open Recent", kind: CommandKind.Submenu),
        New(FileRecentClear, CommandSection.File, "Clear Menu",
            parent: FileOpenRecent, required: EditorFlags.HasRecents),
        Sep(CommandSection.File, "file.sep.close"),
        // CommandGroup(after: .newItem) - the single Window scene adds its own.
        New(FileCloseWindow, CommandSection.File, "Close Window", gesture: Ctrl(CommandKey.W)),
        Sep(CommandSection.File, "file.sep.save"),
        // CommandGroup(replacing: .saveItem).
        New(FileSaveProject, CommandSection.File, "Save Project",
            gesture: Ctrl(CommandKey.S), required: EditorFlags.HasDocument | EditorFlags.IsIdle),
        New(FileSaveProjectAs, CommandSection.File, "Save Project As…",
            gesture: CtrlShift(CommandKey.S), required: EditorFlags.HasDocument | EditorFlags.IsIdle),
        Sep(CommandSection.File, "file.sep.export"),
        New(FileExport, CommandSection.File, "Export…",
            gesture: Ctrl(CommandKey.E), required: EditorFlags.HasDocument | EditorFlags.IsIdle),
        New(FileBatchExport, CommandSection.File, "Batch Export…",
            gesture: CtrlShift(CommandKey.E), required: EditorFlags.HasDocument | EditorFlags.IsIdle),
        // Beyond the macOS menu. The reference offers the two cancels as toolbar buttons; this build
        // had them in a full-width strip under the columns, which the second window measured as
        // taking the vertical space the left column's three cards needed, and as a pair of buttons
        // that sat there whether or not anything was running. The strip is gone, so the actions live
        // here - each one enabled only while the work it stops is running, which is what a menu row
        // can say and a permanent button cannot. Neither carries a gesture: the reference has none
        // for them, and the keys this host has left are the tool rail's digits and its own holds.
        New(FileCancelBatch, CommandSection.File, "Cancel Batch Export",
            required: EditorFlags.IsBatchRunning),
        New(FileCancelExport, CommandSection.File, "Cancel Export",
            required: EditorFlags.IsExportRunning),
        Sep(CommandSection.File, "file.sep.app"),
        New(AppSettings, CommandSection.File, "Settings…",
            unavailable: ReasonSettings, parity: "M42"),
        // A Windows-idiomatic end of the File menu; macOS quits with ⌘Q in the
        // application menu, which Windows has no equivalent of.
        New(FileExit, CommandSection.File, "Exit"),

        // CommandGroup(replacing: .undoRedo).
        New(EditUndo, CommandSection.Edit, "Undo",
            gesture: Ctrl(CommandKey.Z), required: EditorFlags.CanUndo),
        New(EditRedo, CommandSection.Edit, "Redo",
            gesture: CtrlShift(CommandKey.Z), alternate: Ctrl(CommandKey.Y),
            required: EditorFlags.CanRedo),
        Sep(CommandSection.Edit, "edit.sep.geometry"),
        // The macOS orientation and crop controls live in the crop mode, not in
        // a menu. Windows reaches them from the inspector today, so the menu
        // mirrors the same three commands rather than inventing new ones.
        New(EditRotateLeft, CommandSection.Edit, "Rotate Left",
            required: EditorFlags.HasDocument | EditorFlags.IsIdle),
        New(EditRotateRight, CommandSection.Edit, "Rotate Right",
            required: EditorFlags.HasDocument | EditorFlags.IsIdle),
        New(EditFlip, CommandSection.Edit, "Flip Horizontal",
            required: EditorFlags.HasDocument | EditorFlags.IsIdle),
        Sep(CommandSection.Edit, "edit.sep.crop"),
        New(EditCropOpen, CommandSection.Edit, "Crop Interactively…",
            required: EditorFlags.HasDocument | EditorFlags.IsIdle),
        New(EditCropApply, CommandSection.Edit, "Apply Crop",
            required: EditorFlags.IsCropping),
        New(EditCropCancel, CommandSection.Edit, "Cancel Crop",
            gesture: Bare(CommandKey.Escape), required: EditorFlags.IsCropping),

        // CommandGroup(after: .toolbar). ⌘+ and ⌘- are the same physical keys as
        // Ctrl+= and Ctrl+-, hence the two spellings for one intent.
        New(ViewZoomIn, CommandSection.View, "Zoom In",
            gesture: Ctrl(CommandKey.Plus), alternate: Ctrl(CommandKey.Add),
            required: EditorFlags.HasDocument | EditorFlags.CanZoomIn),
        New(ViewZoomOut, CommandSection.View, "Zoom Out",
            gesture: Ctrl(CommandKey.Minus), alternate: Ctrl(CommandKey.Subtract),
            required: EditorFlags.HasDocument | EditorFlags.CanZoomOut),
        New(ViewZoomFit, CommandSection.View, "Fit to Window",
            gesture: Ctrl(CommandKey.D0), alternate: Ctrl(CommandKey.NumPad0),
            required: EditorFlags.HasDocument | EditorFlags.CanZoomOut),

        // CommandMenu(model.s.retouchMenu). A disabled item carries no gesture on
        // either host's menu face: a shortcut printed beside a row that cannot run
        // promises a key that will do nothing when it is pressed.
        New(RetouchSmartAnalyze, CommandSection.Retouch, "Smart Analyze",
            required: EditorFlags.HasDocument, unavailable: ReasonSmartAnalyze, parity: "M30"),
        Sep(CommandSection.Retouch, "retouch.sep.reset"),
        New(RetouchReset, CommandSection.Retouch, "Reset All Adjustments",
            gesture: Ctrl(CommandKey.R),
            required: EditorFlags.HasDocument | EditorFlags.IsIdle | EditorFlags.IsDirty),
        Sep(CommandSection.Retouch, "retouch.sep.overlays"),
        New(RetouchCompare, CommandSection.Retouch, "Show Compare",
            kind: CommandKind.Toggle, toggle: EditorFlags.IsComparing,
            required: EditorFlags.HasDocument),
        New(RetouchFaceOverlay, CommandSection.Retouch, "Show Face Overlay",
            kind: CommandKind.Toggle, required: EditorFlags.HasDocument,
            unavailable: ReasonFaceOverlay, parity: "M53"),
        // Beyond the macOS menu: the reference opens the model manager from a button in the strip
        // below its columns. This build moves that strip's navigation into the canvas and drops the
        // rest of its buttons, so the manager keeps a named place to be found - and it is callable
        // with no document, because installing a model is not an edit to a photo.
        New(RetouchModels, CommandSection.Retouch, "AI Models…"),

        // Windows window management. The macOS Window group is system-supplied.
        New(WindowMinimize, CommandSection.Window, "Minimize"),
        New(WindowZoom, CommandSection.Window, "Zoom", kind: CommandKind.Toggle,
            toggle: EditorFlags.IsMaximized),

        // CommandGroup(replacing: .appInfo) and (.help), minus the Language
        // submenu: a language switch needs the settings window (M42).
        New(HelpAbout, CommandSection.Help, "About Retouch Studio",
            unavailable: ReasonInfoWindows, parity: "M45"),
        Sep(CommandSection.Help, "help.sep.tutorial"),
        New(HelpTutorial, CommandSection.Help, "Tutorial",
            unavailable: ReasonInfoWindows, parity: "M45"),
        New(HelpContents, CommandSection.Help, "Retouch Studio Help",
            unavailable: ReasonInfoWindows, parity: "M45"),
    };

    public static IReadOnlyList<EditorCommand> All => Commands;

    public static IReadOnlyList<CommandSection> Sections { get; } =
        (CommandSection[])Enum.GetValues(typeof(CommandSection));

    /// <summary>
    /// Keys the host keeps for itself and never routes through a command.
    /// <c>Space</c> is the peek-at-original hold (<c>MainWindow.xaml.cs</c>
    /// PreviewKeyDown/Up), which has no macOS menu entry because it is a hold,
    /// not a step. Listing it here is what makes "the shortcut map does not
    /// collide with the host's own keys" a checkable statement instead of a
    /// glance at two files.
    /// </summary>
    public static IReadOnlySet<CommandGesture> ReservedGestures { get; } =
        new HashSet<CommandGesture> { Bare(CommandKey.Space) };

    /// <summary>
    /// Every gesture that the host must register, mapped to the command that
    /// answers it. Built once, and built with <c>Add</c> so two commands naming
    /// the same key fails here rather than silently losing one of them.
    /// </summary>
    public static IReadOnlyDictionary<CommandGesture, string> Gestures { get; } = BuildGestures();

    /// <summary>The macOS gesture text for each command, for the parity check.</summary>
    public static IReadOnlyDictionary<string, string[]> AppleGestureText { get; } =
        new Dictionary<string, string[]>
        {
            // The ⌘ map as <c>App.swift:208-314</c> declares it. An alias of the
            // same physical key carries no second ⌘, so each entry is one string.
            [FileOpenImage] = ["⌘O"],
            [FileOpenProject] = ["⇧⌘O"],
            [FileCloseWindow] = ["⌘W"],
            [FileSaveProject] = ["⌘S"],
            [FileSaveProjectAs] = ["⇧⌘S"],
            [FileExport] = ["⌘E"],
            [FileBatchExport] = ["⇧⌘E"],
            [AppSettings] = ["⌘,"],
            [EditUndo] = ["⌘Z"],
            [EditRedo] = ["⇧⌘Z"],
            [ViewZoomIn] = ["⌘+"],
            [ViewZoomOut] = ["⌘-"],
            [ViewZoomFit] = ["⌘0"],
            [RetouchSmartAnalyze] = ["⇧⌘A"],
            [RetouchReset] = ["⌘R"],
        };

    public static IReadOnlyList<EditorCommand> InSection(CommandSection section) =>
        Commands.Where(command => command.Section == section && command.ParentId is null).ToArray();

    public static IReadOnlyList<EditorCommand> Children(string parentId) =>
        Commands.Where(command => command.ParentId == parentId).ToArray();

    public static EditorCommand? Find(string id) =>
        Commands.FirstOrDefault(command => string.Equals(command.Id, id, StringComparison.Ordinal));

    /// <summary>Items the person can invoke, so separators and submenus are out.</summary>
    public static IReadOnlyList<EditorCommand> Callable() =>
        Commands.Where(command => !command.IsSeparator && command.Kind != CommandKind.Submenu)
                .ToArray();

    /// <summary>Callable items whose feature exists on this platform.</summary>
    public static IReadOnlyList<EditorCommand> Available() =>
        Callable().Where(command => command.IsAvailableOnWindows).ToArray();

    private static Dictionary<CommandGesture, string> BuildGestures()
    {
        var map = new Dictionary<CommandGesture, string>();
        foreach (var command in Commands)
        {
            if (!command.IsAvailableOnWindows || command.IsSeparator ||
                command.Kind == CommandKind.Submenu)
            {
                continue;
            }
            foreach (var gesture in new[] { command.Gesture, command.AlternateGesture })
            {
                if (gesture is { } key)
                {
                    map.Add(key, command.Id);
                }
            }
        }
        return map;
    }

    private static EditorCommand New(string id, CommandSection section, string title,
                                     CommandKind kind = CommandKind.Push, string? parent = null,
                                     EditorFlags required = EditorFlags.None,
                                     CommandGesture? gesture = null,
                                     CommandGesture? alternate = null,
                                     EditorFlags? toggle = null,
                                     string? unavailable = null,
                                     string? parity = null) =>
        new()
        {
            Id = id,
            Section = section,
            Title = title,
            Kind = kind,
            ParentId = parent,
            Required = required,
            Gesture = gesture,
            AlternateGesture = alternate,
            ToggleFlag = toggle,
            UnavailableReason = unavailable,
            ParityRow = parity,
        };

    private static EditorCommand Sep(CommandSection section, string id) =>
        new() { Id = id, Section = section, Title = "", Kind = CommandKind.Separator };

    private static CommandGesture Ctrl(CommandKey key) => new(key, CommandModifiers.Ctrl);

    private static CommandGesture CtrlShift(CommandKey key) => new(key, CommandModifiers.CtrlShift);

    private static CommandGesture Bare(CommandKey key) => new(key, CommandModifiers.None);
}
