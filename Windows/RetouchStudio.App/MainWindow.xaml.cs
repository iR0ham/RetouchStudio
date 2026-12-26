using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Line = System.Windows.Shapes.Line;
using Microsoft.Win32;
using RetouchStudio.App.Design;
using RetouchStudio.App.Workspace;
using RetouchStudio.Core.Design;
using RetouchStudio.Core.Project;
using RetouchStudio.Core.View;
using RetouchStudio.Core.Workspace;

namespace RetouchStudio.App;

/// <summary>
/// The window. Every button maps to one view-model call; the view model owns the
/// session and the pixels, so this class only shows dialogs and reports errors.
///
/// The class also implements <see cref="IEditorCommandTarget"/>: the menu bar and
/// the keyboard map are generated from <see cref="EditorCommandCatalog"/>, and this
/// window is the only place a catalog id meets the code that answers it.
/// </summary>
public partial class MainWindow : Window, IEditorCommandTarget
{
    private const string ProjectExtension = "retouch";

    private readonly EditorViewModel _vm = new();

    // The menu bar, its commands, the rail and the non-modal report surface. All
    // four are built from the catalogs in RetouchStudio.Core.Workspace, so the
    // window holds state rather than lists of keys and titles.
    private readonly RecentFilesStore _recents = new();
    private readonly ToastSurface _toasts = new();
    private readonly ShellNavigation _nav;
    private readonly WorkspaceCommandMap _commands;
    private readonly MenuBarBuilder _menu;

    /// <summary>
    /// The reference shell's own state: the twelve tool pills, the thirteen inspector sections
    /// and the empty-state copy, all read from the catalogues in RetouchStudio.Core.Design.
    ///
    /// It is a separate object from the editor view-model on purpose. The view-model owns the
    /// session and the pixels; this owns which panel is open and what each row is allowed to do.
    /// Four regions of the window are given this as their DataContext, so a binding inside a
    /// region names a member of what that region renders, and the headless checks read the same
    /// object graph the screenshot shows.
    /// </summary>
    private readonly ShellState _shell = null!;

    // Set when a close was deferred so the in-flight export or batch could be
    // cancelled and unwind. The second closing pass closes without asking
    // again: the owner already answered, and a discard must not be flushed.
    private bool _closingAfterWork;

    // The crop overlay remembers the frame being dragged until Apply. The
    // preview underneath is rendered without a crop while the overlay is open.
    private CropValue _pendingCrop = new(0, 0, 1, 1);
    private bool _cropMode;

    // Canvas zoom and pan. The arithmetic lives in CanvasView so the headless
    // checks can pin it; this window only feeds it sizes and pointer points.
    private readonly CanvasView _view = new();

    // Window #7 (P1): a collapsed subtree has to leave the visual tree, not just the paint, or
    // the platform still enumerates its peers. Each gated region lives in a peer-less
    // ContentControl whose content RefreshSlotPhases moves in and out.
    private UIElement? _heldEmptyState;
    private UIElement? _heldNavDock;
    private UIElement? _heldStatusPill;
    private UIElement? _heldDot;
    private Point? _panPoint;

    // Before/after split: the untouched photo on the left of the divider, the
    // edit on the right, as the macOS canvas draws it.
    private bool _compareEnabled;
    private double _comparePosition = CompareSplit.DefaultFraction;

    public MainWindow()
    {
        InitializeComponent();
        // The markup declares the reference's own opening box, 1320x860. On macOS that box is the
        // content - the scene is .windowStyle(.hiddenTitleBar) with .fullSizeContentView, so the
        // capture and the content are the same rectangle (App.swift:153-156,205-207). A standard
        // Windows window spends part of its Width and Height on the caption and the border, so the
        // declared number is grown by exactly that frame here and the shell gets the same 1320x860 of
        // content the reference has. The measurement it replaces was in the first pixel window's tree:
        // a window declared 1280 wide gave its content 1264, 31 px down from the top of the frame.
        var opening = ShellLayout.WindowSize();
        Width = opening.Width;
        Height = opening.Height;
        DataContext = _vm;
        _commands = new WorkspaceCommandMap(this, ComputeFlags);
        _menu = MenuBarBuilder.Populate(MainMenu, _commands, this);
        _nav = new ShellNavigation(ComputeFlags, Navigate);
        ModeRail.DataContext = _nav;
        ToastHost.DataContext = _toasts;

        // The reference shell. Each region is handed the object it renders rather than reaching
        // through the window, which is the same arrangement the rail and the toast host already
        // used, and leaves the S1 bindings - preview, histogram, crop, export, status - bound to
        // the view-model exactly where they were.
        _shell = new ShellState(_vm);
        ToolRailHost.DataContext = _shell;
        BarStatusHost.DataContext = _shell;
        LeftColumn.DataContext = _shell;
        AccordionHost.DataContext = _shell;
        EmptyStateHost.DataContext = _shell;
        // The state raises FocusedSectionId whenever a selection opens a panel; the window is the
        // only place that turns that fact into the scroll the reference performs
        // (InspectorView.swift:42-43). The state object itself never touches a visual (D1).
        _shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ShellState.FocusedSectionId))
            {
                ScrollSectionIntoView(_shell.FocusedSectionId);
            }
        };
        // The pill keys are matched in Window_PreviewKeyDown rather than bound here, because a
        // bare digit is not a gesture WPF will construct. See ToolKeyMap.
        _nav.SetActive(_nav.Modes.FirstOrDefault(mode => mode.TargetSection is not null)?.Id);
        // The catalog is the only keyboard map: every gesture it declares becomes a
        // binding here, so the text the menu shows and the key that fires are the
        // same fact written once.
        foreach (var binding in _commands.InputBindings())
        {
            InputBindings.Add(binding);
        }
        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(EditorViewModel.HasDocument))
            {
                // A new photo starts fitted: a zoom chosen for the previous one
                // would frame a region the new photo may not even have.
                _panPoint = null;
                _view.Reset();
                ApplyView();
            }
            if (args.PropertyName is nameof(EditorViewModel.Preview)
                                     or nameof(EditorViewModel.OriginalPreview)
                                     or nameof(EditorViewModel.IsPeekingOriginal))
            {
                if (_cropMode && args.PropertyName == nameof(EditorViewModel.Preview))
                {
                    UpdateCropOverlay();
                }
                UpdateCompareOverlay();
            }
            RefreshWorkspace();
            RefreshSlotPhases();
        };
        StateChanged += (_, _) => RefreshWorkspace();
        PreviewHost.SizeChanged += PreviewHost_SizeChanged;
        ApplyView();
        RefreshWorkspace();
        RefreshSlotPhases();
    }

    /// <summary>
    /// The editor state as the catalog reads it. One method, because the menu, the
    /// keyboard and the rail must agree about what is reachable, and three places
    /// recomputing it is how they drift.
    /// </summary>
    private EditorFlags ComputeFlags()
    {
        var flags = EditorFlags.None;
        if (_vm.HasDocument)
        {
            flags |= EditorFlags.HasDocument;
        }
        if (!_vm.IsExportRunning && !_vm.IsBatchRunning)
        {
            flags |= EditorFlags.IsIdle;
        }
        // The two cancel rows. IsIdle is already false while a run is in flight, and a requirement in
        // this table means "the bit is set", so the running states are named directly - which is also
        // what makes a row appear exactly when pressing it would stop something.
        if (_vm.IsBatchRunning)
        {
            flags |= EditorFlags.IsBatchRunning;
        }
        if (_vm.IsExportRunning)
        {
            flags |= EditorFlags.IsExportRunning;
        }
        if (_vm.CanUndo)
        {
            flags |= EditorFlags.CanUndo;
        }
        if (_vm.CanRedo)
        {
            flags |= EditorFlags.CanRedo;
        }
        if (_vm.IsDirty)
        {
            flags |= EditorFlags.IsDirty;
        }
        if (_compareEnabled)
        {
            flags |= EditorFlags.IsComparing;
        }
        if (_cropMode)
        {
            flags |= EditorFlags.IsCropping;
        }
        if (_recents.HasEntries)
        {
            flags |= EditorFlags.HasRecents;
        }
        if (_vm.HasDocument && _view.Zoom < CanvasView.MaxZoom - 0.001)
        {
            flags |= EditorFlags.CanZoomIn;
        }
        if (_vm.HasDocument && _view.IsZoomed)
        {
            flags |= EditorFlags.CanZoomOut;
        }
        if (WindowState == WindowState.Maximized)
        {
            flags |= EditorFlags.IsMaximized;
        }
        return flags;
    }

    /// <summary>
    /// Pushes the current state into the menu, the rail and the busy chip. Cheap
    /// enough to call on every view-model change, which is what keeps a disabled
    /// item from staying enabled after the document closes.
    /// </summary>
    /// <summary>
    /// Moves each gated region in and out of the visual tree. Window #7 (P1) measured that a
    /// collapsed element - even one under a peer-less gate - stays in the visual tree, so WPF
    /// still builds an automation peer for it and the platform enumerates an unrendered node:
    /// at rest shell.status, shell.navDock, shell.rail and bar.unsavedDot were all still in the
    /// tree, and canvas.emptyState stayed laid out behind an open photo. A ContentControl raises
    /// no peer of its own, and with its Content nulled the subtree leaves the visual tree, so no
    /// peer can be built for it in any phase. The conditions are the reference's own: the empty
    /// state while there is no photo (CompareCanvas.swift:690-780), the dock and the pill while a
    /// document or a job is live (:96-97, :113-114), the dot while the photo is dirty
    /// (TopBar.swift:110-115).
    /// </summary>
    private void RefreshSlotPhases()
    {
        var chrome = _vm.HasDocument || _vm.IsExportRunning || _vm.IsBatchRunning;
        SetSlot(EmptyStateSlot, ref _heldEmptyState, !_vm.HasDocument);
        SetSlot(NavDockSlot, ref _heldNavDock, chrome);
        SetSlot(StatusPillSlot, ref _heldStatusPill, chrome);
        SetSlot(DotSlot, ref _heldDot, _vm.HasDocument && _vm.IsDirty);
    }

    private static void SetSlot(ContentControl slot, ref UIElement? held, bool show)
    {
        if (show)
        {
            if (slot.Content is null)
            {
                slot.Content = held;
            }
        }
        else if (slot.Content is not null)
        {
            held = slot.Content as UIElement;
            slot.Content = null;
        }
    }

    private void RefreshWorkspace()
    {
        var flags = ComputeFlags();
        _commands.Refresh();
        _menu.Refresh(flags);
        _nav.Refresh();
        BusyChip.Visibility = _vm.IsBatchRunning || _vm.IsExportRunning
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>
    /// What a rail entry does. A navigation entry scrolls the inspector to the group
    /// it names and takes the highlight; a toggle entry acts on the canvas, which is
    /// why it has no section. Nothing here hides a working control: this host shows
    /// every Windows feature in one column, so the rail is navigation, not a switch
    /// that would take features off screen to draw a mode.
    /// </summary>
    private void Navigate(ShellMode mode)
    {
        if (mode.IsToggle)
        {
            // The same entry point the Retouch menu item uses, so the pill, the menu
            // check mark and the canvas split move from one toggle rather than from
            // two copies of the same two lines.
            ToggleCompare();
            return;
        }
        var target = mode.Id switch
        {
            "tone" => ToneSection,
            "crop" => CropSection,
            "export" => ExportSection,
            _ => null,
        };
        if (target is null)
        {
            return;
        }
        target.BringIntoView();
        // The rail scrolls, and the accordion shows one section at a time, so a scroll to a
        // collapsed heading lands on nothing. Opening the section the entry names is what makes
        // the rail and the panel agree - and the tone entry names the reference's Color & Light.
        // Opening raises FocusedSectionId, which is the window's cue to scroll the panel into
        // view (ScrollSectionIntoView); the entry's own sentence is not printed on the bar,
        // because the reference's bar centre carries the label and the dot only
        // (TopBar.swift:113-117) and the sentence lives in the pill's help (U3, D4).
        _shell.OpenSection(mode.TargetSection);
    }

    /// <summary>
    /// Scrolls the section a selection opened to the top of the inspector, the way the reference
    /// does (<c>InspectorView.swift:42-43</c>, <c>proxy.scrollTo(panel, anchor: .top)</c>). The
    /// accordion's content is taller than its viewport at the reference's own size - window #6
    /// measured inspector.root at 1150 px under a 741 px viewport (D1) - so a selection made from
    /// the bar, a shortcut or the mode rail can otherwise open a panel below the fold, and the
    /// overlay scrollbar is the only way down. The move waits for the layout pass the expansion
    /// queued: scrolling from the stale layout would land on whatever was open before.
    /// </summary>
    private void ScrollSectionIntoView(string? sectionId)
    {
        if (sectionId is null || !IsLoaded)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!IsLoaded)
            {
                return;
            }

            foreach (var child in AccordionHost.Children.OfType<HeaderedContentControl>())
            {
                if (child.Header is not InspectorSectionVm section
                    || !string.Equals(section.Id, sectionId, StringComparison.Ordinal))
                {
                    continue;
                }

                // The header is the part that carries the section's identity; the body is what
                // grows. Scrolling to the header is what puts the opened panel at the top.
                var target = child.Template?.FindName("Head", child) as FrameworkElement ?? child;
                target.BringIntoView();
                return;
            }
        });
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        TryApplyDarkTitleBar();

        // A hosted CI session does not always expose a main-window handle, so
        // the smoke run asks the loaded window to write its own marker.
        var marker = Environment.GetEnvironmentVariable("RETOUCHSTUDIO_SMOKE");
        if (!string.IsNullOrEmpty(marker))
        {
            File.WriteAllText(marker, Title);
        }

        ShowRecoveryPrompt();
    }

    /// <summary>
    /// Offers the copies a crash left behind, one at a time. Restore opens the
    /// document, discard drops that copy only, and cancel keeps every remaining
    /// copy for the next launch.
    /// </summary>
    private async void ShowRecoveryPrompt()
    {
        IReadOnlyList<RecoveryStore.Candidate> candidates;
        try
        {
            candidates = _vm.PrepareRecovery();
        }
        catch (Exception error)
        {
            Report("The recovery folder could not be read", error);
            return;
        }
        foreach (var candidate in candidates)
        {
            var when = candidate.Snapshot.SavedAt.ToLocalTime()
                                                .ToString("g", CultureInfo.CurrentCulture);
            var answer = MessageBox.Show(
                this,
                $"Retouch Studio closed with unsaved changes from {when}.\n\n" +
                "Yes - restore them here\nNo - discard this copy\nCancel - decide later",
                "Recover unsaved changes", MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel)
            {
                return;
            }
            if (answer != MessageBoxResult.Yes)
            {
                _vm.DiscardRecovery(candidate);
                continue;
            }
            try
            {
                if (!await _vm.RestoreRecoveryAsync(candidate))
                {
                    Report("The unsaved changes could not be recovered",
                           new IOException("the recovery copy could not be rewritten"));
                }
            }
            catch (Exception error)
            {
                Report("The unsaved changes could not be opened", error);
            }
            return;
        }
    }

    /// <summary>
    /// Called by the app when Windows ends the session. The debounced autosave
    /// is committed synchronously; a running export is cancelled so a temp is
    /// not left staged, though the session may end before it unwinds. The AI
    /// runtime disposal is started best-effort (MINOR-8): session end has no
    /// OnClosed to hang a bounded wait on, and stalling the OS shutdown for a
    /// cleanup the job object's kill-on-close already guarantees at termination
    /// would be the wrong trade.
    /// </summary>
    public void FlushForSessionEnd()
    {
        _vm.CancelExport();
        _vm.CancelBatch();
        _vm.FlushCommit();
        _ = DisposeAiBestEffortAsync();
    }

    private async Task DisposeAiBestEffortAsync()
    {
        try
        {
            await _vm.DisposeAiAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The session is ending either way; nothing left to report.
        }
    }

    /// <summary>
    /// The window has closed: dispose the AI runtime the view model owns
    /// (MINOR-8). The closing path cancelled and awaited any export or batch
    /// before this, so disposal only has to shut the worker down and remove the
    /// owned scratch root. The wait is bounded only because both await frames
    /// hand off: <see cref="EditorViewModel.DisposeAiAsync"/> awaits the
    /// service with ConfigureAwait(false), as does every await inside
    /// <see cref="AiRuntimeService.DisposeAsync"/>, so completion is observed on
    /// a pool thread rather than being posted to the WPF dispatcher that this
    /// blocking Wait itself holds — without the caller-frame ConfigureAwait the
    /// continuation could never run and the wait would burn its full 10 s once
    /// a worker had started (CR F1). A failed or timed-out cleanup must never
    /// keep the process alive: the worker is a contained child whose Job Object
    /// kills it at exit regardless.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        try
        {
            _vm.DisposeAiAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
        }
        catch (Exception)
        {
            // Closing succeeds or fails on its own terms; cleanup is the backstop.
        }
        base.OnClosed(e);
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        // The second pass comes from CancelWorkAndCloseAsync, after the owner
        // agreed to close and the work was cancelled and awaited: the temp is
        // removed and the destination is either whole or absent. It closes
        // without asking again, and without flushing edits that were discarded.
        if (_closingAfterWork)
        {
            return;
        }
        if (_vm.IsExportRunning || _vm.IsBatchRunning)
        {
            // The unsaved-work question is asked before the export is touched,
            // so a No leaves both the window and the running export as they
            // were; a Yes cancels the work and lets it unwind before closing.
            if (!_vm.CanClose())
            {
                e.Cancel = true;
                return;
            }
            e.Cancel = true;
            _closingAfterWork = true;
            _ = CancelWorkAndCloseAsync();
            return;
        }
        _vm.FlushCommit();
        if (!_vm.CanClose())
        {
            e.Cancel = true;
        }
    }

    private async Task CancelWorkAndCloseAsync()
    {
        _vm.CancelExport();
        _vm.CancelBatch();
        // The flags are set before the first await and cleared after the
        // runner has removed its temp, so waiting on them is what proves the
        // unwind finished. An encode that cannot be interrupted may outlast
        // the wait; the second pass then closes anyway.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while ((_vm.IsExportRunning || _vm.IsBatchRunning) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }
        await Dispatcher.InvokeAsync(Close);
    }

    /// <summary>
    /// The keys the window keeps for itself. Every Ctrl combination the menu
    /// offers arrives as an <see cref="InputBinding"/> generated from the catalog, so
    /// this handler no longer carries a second copy of that map - two copies is how a
    /// shortcut and a menu label end up disagreeing.
    ///
    /// Two kinds of press cannot be an <see cref="InputBinding"/>, so they are matched here.
    /// The bar's pill keys are bare digits, and WPF throws when a <c>KeyGesture</c> is built for
    /// one; Space is a hold, not a step: it shows the original while pressed and releases on
    /// key-up, which no menu item can represent. Space is marked handled even before the original
    /// has rendered, so the key cannot fall through and click a focused button. The catalog lists
    /// it as reserved, and a test fails if a command ever claims it.
    /// </summary>
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // The pill keys first, and through ToolKeyMap rather than inline: the rule needs the
        // modifier state and the focus state together, and the headless checks assert that rule
        // directly instead of pressing keys at a window that cannot be shown.
        if (ToolKeyMap.TryResolve(e.Key, Keyboard.Modifiers, TextEntryHasFocus(), out var toolId))
        {
            _shell.SelectById(toolId);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Space && _vm.HasDocument)
        {
            _vm.IsPeekingOriginal = true;
            e.Handled = true;
        }
    }

    /// <summary>
    /// Whether the keyboard belongs to a field rather than to the shell. Typing a length into the
    /// export strip must not select the fifth pill, so a bare-key shortcut is refused while focus is
    /// on anything that takes text. Focus is read as the element itself, without walking up for a
    /// container, because the control that edits text is the control that receives focus.
    /// </summary>
    private static bool TextEntryHasFocus() =>
        Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox;

    /// <summary>
    /// Releasing the compare key returns to the edit. Doing it on key-up (not
    /// a toggle) keeps the "before" visible only while the key is held, as
    /// macOS peeks with the space bar.
    /// </summary>
    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _vm.IsPeekingOriginal)
        {
            _vm.IsPeekingOriginal = false;
            e.Handled = true;
        }
    }

    /// <summary>A peek held while the window loses focus must not stick.</summary>
    private void Window_Deactivated(object sender, EventArgs e) =>
        _vm.IsPeekingOriginal = false;

    /// <summary>
    /// The unzoomed fitted photo, in PreviewHost coordinates. It is computed
    /// from layout and the bitmap's own aspect, not from the rendered visual,
    /// so the zoom transform applied to the image cannot feed back into the
    /// maths that positions it.
    /// </summary>
    private bool TryFittedRect(out DisplayRect fit)
    {
        fit = default;
        var bitmap = _vm.Preview;
        if (bitmap is null)
        {
            return false;
        }
        var margin = PhotoPlane.Margin;
        var width = PhotoPlane.ActualWidth;
        var height = PhotoPlane.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return false;
        }
        var content = CropGeometry.Fit(bitmap.PixelWidth, bitmap.PixelHeight, width, height);
        fit = content with { X = margin.Left + content.X, Y = margin.Top + content.Y };
        return fit.Width > 0 && fit.Height > 0;
    }

    /// <summary>Pushes the CanvasView state onto the image and the dock.</summary>
    private void ApplyView()
    {
        PreviewScale.ScaleX = _view.Zoom;
        PreviewScale.ScaleY = _view.Zoom;
        PreviewPan.X = _view.PanX;
        PreviewPan.Y = _view.PanY;
        ZoomText.Text = _view.ZoomText;
        ZoomFitButton.IsEnabled = _view.IsZoomed;
        ZoomOutButton.IsEnabled = _view.IsZoomed;
        ZoomInButton.IsEnabled = _view.Zoom < CanvasView.MaxZoom - 0.001;
        PreviewHost.Cursor = !_view.IsZoomed ? Cursors.Arrow
                           : _panPoint is not null ? Cursors.SizeAll
                           : Cursors.Hand;
        UpdateCompareOverlay();
    }

    private void ResetZoomView()
    {
        _panPoint = null;
        _view.Reset();
        ApplyView();
    }

    private void StepZoom(bool inward)
    {
        if (!_vm.HasDocument || _cropMode || !TryFittedRect(out var fit))
        {
            return;
        }
        if (inward)
        {
            _view.ZoomIn(fit.Width, fit.Height, PreviewHost.ActualWidth, PreviewHost.ActualHeight);
        }
        else
        {
            _view.ZoomOut(fit.Width, fit.Height, PreviewHost.ActualWidth, PreviewHost.ActualHeight);
        }
        ApplyView();
    }

    /// <summary>
    /// Ctrl+wheel zooms about the pointer, as macOS does with ⌘-scroll; a plain
    /// wheel pans a zoomed photo, as macOS scroll does. A fitted photo has
    /// nothing to pan, so the plain wheel is left alone.
    /// </summary>
    private void PreviewHost_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_vm.HasDocument || _cropMode || !TryFittedRect(out var fit))
        {
            return;
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            var point = e.GetPosition(PreviewHost);
            _view.SetZoom(_view.Zoom * Math.Exp(e.Delta * 0.0015), point.X, point.Y,
                          fit.Width, fit.Height, PreviewHost.ActualWidth,
                          PreviewHost.ActualHeight);
            ApplyView();
            e.Handled = true;
        }
        else if (_view.IsZoomed)
        {
            // One notch is 120 units; dividing keeps a click to a comfortable
            // strip instead of half the photo.
            _view.PanBy(0, e.Delta / 2.0, fit.Width, fit.Height,
                        PreviewHost.ActualWidth, PreviewHost.ActualHeight);
            ApplyView();
            e.Handled = true;
        }
    }

    private void PreviewHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_vm.HasDocument || _cropMode)
        {
            return;
        }
        if (e.ClickCount == 2)
        {
            if (!TryFittedRect(out var fitted))
            {
                return;
            }
            _panPoint = null;
            if (PreviewHost.IsMouseCaptured)
            {
                PreviewHost.ReleaseMouseCapture();
            }
            _view.Toggle(fitted.Width, fitted.Height, PreviewHost.ActualWidth,
                         PreviewHost.ActualHeight);
            ApplyView();
            e.Handled = true;
            return;
        }
        if (!_view.IsZoomed)
        {
            return;
        }
        _panPoint = e.GetPosition(PreviewHost);
        PreviewHost.CaptureMouse();
        ApplyView();
        e.Handled = true;
    }

    private void PreviewHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (_panPoint is not { } last || e.LeftButton != MouseButtonState.Pressed
            || !TryFittedRect(out var fit))
        {
            return;
        }
        var now = e.GetPosition(PreviewHost);
        _view.PanBy(now.X - last.X, now.Y - last.Y, fit.Width, fit.Height,
                    PreviewHost.ActualWidth, PreviewHost.ActualHeight);
        _panPoint = now;
        ApplyView();
    }

    private void PreviewHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_panPoint is null)
        {
            return;
        }
        _panPoint = null;
        PreviewHost.ReleaseMouseCapture();
        ApplyView();
    }

    private void PreviewHost_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_panPoint is null)
        {
            return;
        }
        _panPoint = null;
        ApplyView();
    }

    /// <summary>
    /// Draws the before/after split: the untouched photo covers the left share
    /// of the displayed frame, clipped in the plane's own coordinates so that
    /// zoom and pan move both halves together. When there is nothing to
    /// compare — no original yet, the Space peek, the crop overlay — the split
    /// is hidden rather than left showing a divider over one picture.
    /// </summary>
    private void UpdateCompareOverlay()
    {
        if (!_compareEnabled || _cropMode || !_vm.HasDocument
            || _vm.OriginalPreview is null || _vm.IsPeekingOriginal
            || !TryFittedRect(out var fit))
        {
            CompareOverlay.Visibility = Visibility.Collapsed;
            PreviewOriginal.Visibility = Visibility.Collapsed;
            PreviewOriginal.Clip = null;
            return;
        }

        var planeWidth = PhotoPlane.ActualWidth;
        var planeHeight = PhotoPlane.ActualHeight;
        var shownWidth = fit.Width * _view.Zoom;
        var shownHeight = fit.Height * _view.Zoom;
        var left = fit.X + fit.Width / 2 - shownWidth / 2 + _view.PanX;
        var top = fit.Y + fit.Height / 2 - shownHeight / 2 + _view.PanY;
        var splitX = left + shownWidth * _comparePosition;

        // The plane's local x maps to the host as
        // margin + planeW/2 + (x - planeW/2) * zoom + pan, so inverting that
        // puts the clip on the same screen column as the divider.
        var localSplit = planeWidth / 2
                         + (splitX - PhotoPlane.Margin.Left - planeWidth / 2 - _view.PanX)
                         / _view.Zoom;
        PreviewOriginal.Visibility = Visibility.Visible;
        PreviewOriginal.Clip = new RectangleGeometry(
            new Rect(0, 0, Math.Max(0, localSplit), planeHeight));

        CompareOverlay.Visibility = Visibility.Visible;
        SetLine(CompareLine, splitX, top, splitX, top + shownHeight);
        Canvas.SetLeft(CompareThumb, splitX - CompareThumb.Width / 2);
        Canvas.SetTop(CompareThumb, top + shownHeight / 2 - CompareThumb.Height / 2);

        PlaceBadge(CompareBeforeBadge, left + 8, top + 8);
        CompareAfterBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        PlaceBadge(CompareAfterBadge,
                   left + shownWidth - CompareAfterBadge.DesiredSize.Width - 8, top + 8);
    }

    private static void PlaceBadge(FrameworkElement badge, double x, double y)
    {
        badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(badge, Math.Max(0, x));
        Canvas.SetTop(badge, Math.Max(0, y));
    }

    private void CompareThumb_Drag(object sender, DragDeltaEventArgs e)
    {
        if (!TryFittedRect(out var fit))
        {
            return;
        }
        _comparePosition = CompareSplit.Move(_comparePosition, e.HorizontalChange,
                                             fit.Width * _view.Zoom);
        UpdateCompareOverlay();
    }

    private void CompareToggle_Click(object sender, RoutedEventArgs e) => ApplyCompareToggle();

    /// <summary>
    /// Moves the split to wherever the toggle or the menu says it should be. The
    /// button and the Retouch menu item both come through here, so the check mark in
    /// the menu and the state on the canvas are one fact.
    /// </summary>
    private void ApplyCompareToggle()
    {
        _compareEnabled = CompareToggle.IsChecked == true;
        UpdateCompareOverlay();
        RefreshWorkspace();
    }

    /// <summary>
    /// A file dragged onto the canvas opens the way the dialogs do: a project
    /// (.retouch) as a project, anything else as a photo. Only the first file
    /// of a multi-file drag is opened; the batch dialog is for many at once.
    /// </summary>
    private void PreviewHost_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void PreviewHost_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files
            || !_vm.CanClose())
        {
            return;
        }
        EndCrop();
        await OpenPathAsync(files[0]);
    }

    /// <summary>
    /// Opens one path the way the dialogs do - a project (.retouch) as a project,
    /// anything else as a photo - and puts it on the recent list when it worked. The
    /// drop target and the Open Recent submenu both need exactly this, and recording
    /// only on success is what keeps a corrupt file from coming back every launch.
    /// </summary>
    private async Task OpenPathAsync(string path)
    {
        var isProject = string.Equals(Path.GetExtension(path), "." + ProjectExtension,
                                      StringComparison.OrdinalIgnoreCase);
        try
        {
            if (isProject)
            {
                await _vm.OpenProjectAsync(path);
            }
            else
            {
                await _vm.OpenImageAsync(path);
            }
            RecordRecent(path, isProject);
        }
        catch (Exception error)
        {
            Report(isProject ? "The project could not be opened"
                             : "The photo could not be opened", error);
        }
    }

    /// <summary>
    /// Retouch &#8594; AI Models…. The reference opens the manager from a button in the strip below its
    /// columns (<c>TopBar.swift</c>); this build moved that strip's navigation into the canvas and dropped
    /// the rest of its buttons, so the row is what keeps the manager findable. It runs with no document,
    /// because installing a model is not an edit to a photo.
    /// </summary>
    public void ShowModelManager()
    {
        new ModelManagerWindow { Owner = this }.ShowDialog();
        // The manager is the only consent path that installs or removes model
        // bytes, so its close is exactly when AI availability may have changed:
        // re-evaluate provisioning so the export panel's checkbox and status
        // line reflect the new store state without an app restart.
        _ = _vm.RebindAiRuntimeAsync();
    }

    // The menu commands. Each one is the action the catalog names by this id, and
    // the top bar buttons call the same methods so the two surfaces cannot drift.

    /// <summary>File - Open Image… (macOS ⌘O). The same dialog the top bar opens.</summary>
    public void OpenImage()
    {
        if (!_vm.CanClose())
        {
            return;
        }
        EndCrop();
        var dialog = new OpenFileDialog
        {
            Title = "Open Photo",
            // The one table of openable formats (ShellCopy.OpenFormats), so the picker accepts
            // exactly the list the empty state promises. HEIC is in it because this build decodes
            // HEIC; it is absent from the export formats because the host cannot write it.
            Filter = ShellCopy.OpenFileFilter,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        _ = OpenPathAsync(dialog.FileName);
    }

    private void OpenPhoto_Click(object sender, RoutedEventArgs e) => OpenImage();

    /// <summary>File - Open Project… (macOS ⇧⌘O).</summary>
    public void OpenProject()
    {
        if (!_vm.CanClose())
        {
            return;
        }
        EndCrop();
        var dialog = new OpenFileDialog
        {
            Title = "Open Project",
            Filter = $"Retouch Studio project|*.{ProjectExtension}|All files|*.*",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        _ = OpenPathAsync(dialog.FileName);
    }

    public IReadOnlyList<RecentEntry> RecentEntries() => _recents.Entries;

    /// <summary>
    /// Opens a path the person picked out of the recent list. The existence check
    /// happens here, at the moment the row is chosen, exactly as
    /// <c>EditorModel.openRecent</c> does it (<c>EditorModel.swift:2808-2814</c>): the
    /// store prunes on load and on change, so a file deleted while the app was open is
    /// still on the list until it is clicked, and the answer is to drop that entry and
    /// say so on the status line rather than to offer it again next launch.
    /// </summary>
    public void OpenRecent(RecentEntry entry)
    {
        if (!_vm.CanClose())
        {
            return;
        }
        if (!File.Exists(entry.Path))
        {
            _recents.Remove(entry.Path);
            _menu.RebuildRecents();
            RefreshWorkspace();
            _vm.ReportStatus(EditorCommandCatalog.RecentMissingMessage(entry.Name));
            return;
        }
        EndCrop();
        _ = OpenPathAsync(entry.Path);
    }

    public void ClearRecents()
    {
        _recents.Clear();
        _menu.RebuildRecents();
        RefreshWorkspace();
    }

    /// <summary>
    /// Adds a path the owner just opened or saved, newest first, pruned to what
    /// still exists and capped to what fits the menu.
    /// </summary>
    private void RecordRecent(string path, bool isProject)
    {
        _recents.Record(path, isProject);
        _menu.RebuildRecents();
        RefreshWorkspace();
    }

    public void CloseWindow() => Close();

    public void Exit() => Application.Current.Shutdown();

    /// <summary>File - Save Project (macOS ⌘S). Asks where only if the document has no file yet.</summary>
    public void SaveProject()
    {
        if (!_vm.HasDocument)
        {
            return;
        }
        var path = _vm.ProjectPath ?? AskProjectPath();
        if (path is not null)
        {
            SaveTo(path);
        }
    }

    /// <summary>
    /// File - Save Project As… (macOS ⇧⌘S). Always asks, and never changes the
    /// document's own path unless the write worked, so a refused destination leaves
    /// the window pointing at the file it was pointing at.
    /// </summary>
    public void SaveProjectAs()
    {
        if (!_vm.HasDocument)
        {
            return;
        }
        var path = AskProjectPath();
        if (path is not null)
        {
            SaveTo(path);
        }
    }

    private void SaveTo(string path)
    {
        try
        {
            _vm.Save(path);
            RecordRecent(path, isProject: true);
        }
        catch (Exception error)
        {
            Report("The project could not be saved", error);
        }
    }

    private string? AskProjectPath()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save Project",
            Filter = $"Retouch Studio project|*.{ProjectExtension}",
            DefaultExt = ProjectExtension,
            FileName = _vm.ImageName,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    public async void Export()
    {
        if (!_vm.HasDocument || _vm.IsExportRunning || _vm.IsBatchRunning ||
            !ConfirmUnsupportedEdits("the exported photo"))
        {
            return;
        }
        var format = _vm.ExportFormat;
        var extension = format switch
        {
            "png" => "png",
            "tiff" => "tif",
            _ => "jpg",
        };
        var dialog = new SaveFileDialog
        {
            Title = "Export Photo",
            Filter = format switch
            {
                "png" => "PNG|*.png",
                "tiff" => "TIFF|*.tif;*.tiff",
                _ => "JPEG|*.jpg;*.jpeg",
            },
            DefaultExt = extension,
            FileName = _vm.ImageName + "-export",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        var work = _vm.ExportAsync(dialog.FileName);
        try
        {
            await work;
        }
        catch (OperationCanceledException)
        {
            // A deliberate cancel is not a failure; the status line already
            // says the export was cancelled.
        }
        catch (Exception error)
        {
            if (!_closingAfterWork)
            {
                Report("The photo could not be exported", error);
            }
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e) => Export();

    public async void BatchExport()
    {
        if (!_vm.HasDocument || _vm.IsExportRunning ||
            !ConfirmUnsupportedEdits("the batch export"))
        {
            return;
        }
        var photos = new OpenFileDialog
        {
            Title = "Batch Export",
            // The one table of openable formats (ShellCopy.OpenFormats), so the picker accepts
            // exactly the list the empty state promises. HEIC is in it because this build decodes
            // HEIC; it is absent from the export formats because the host cannot write it.
            Filter = ShellCopy.OpenFileFilter,
            Multiselect = true,
            CheckFileExists = true,
        };
        if (photos.ShowDialog(this) != true || photos.FileNames.Length == 0)
        {
            return;
        }
        var folder = new OpenFolderDialog
        {
            Title = "Export the selection to",
        };
        if (folder.ShowDialog(this) != true)
        {
            return;
        }
        var work = _vm.BatchExportAsync(photos.FileNames, folder.FolderName);
        try
        {
            var results = await work;
            var failed = results.Where(item => item.Error is not null).ToList();
            // A close cancelled the batch on purpose; reporting it here would be a
            // message about a window that is already going away.
            if (failed.Count > 0 && !_closingAfterWork)
            {
                // The names and the reasons are the whole point of the report, and a
                // list this long must not vanish on a timer: this card stays until
                // it is dismissed, the way the sticky error does.
                var lines = failed.Take(ToastQueue.MaxStack).Select(
                    item => $"{Path.GetFileName(item.Source)}: {item.Error}");
                var more = failed.Count > ToastQueue.MaxStack
                    ? $"\nand {failed.Count - ToastQueue.MaxStack} more"
                    : "";
                _toasts.Report($"Exported {results.Count - failed.Count} of {results.Count}.\n" +
                               string.Join("\n", lines) + more, ToastKind.Error, "Batch Export");
            }
        }
        catch (Exception error)
        {
            if (!_closingAfterWork)
            {
                Report("The photos could not be exported", error);
            }
        }
    }

    /// <summary>
    /// Stop the running folder batch. The band's Cancel button is gone (it sat there whether or not
    /// anything ran, which is the third item the second window measured), so this is the action's only
    /// remaining home: File &#8594; Cancel Batch Export, enabled by <c>EditorFlags.IsBatchRunning</c>.
    /// The view model keeps the same <c>CancelBatch()</c> the button called, so the stopping behaviour
    /// is unchanged and only the address moved.
    /// </summary>
    public void CancelBatchExport() => _vm.CancelBatch();

    /// <summary>Stop the running single-photo export. See <see cref="CancelBatchExport"/>.</summary>
    public void CancelExport() => _vm.CancelExport();

    public void Undo() => _vm.Undo();

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();

    public void Redo() => _vm.Redo();

    private void Redo_Click(object sender, RoutedEventArgs e) => Redo();

    public void RotateLeft() => _vm.Rotate(-1);

    private void RotateLeft_Click(object sender, RoutedEventArgs e) => RotateLeft();

    public void RotateRight() => _vm.Rotate(1);

    private void RotateRight_Click(object sender, RoutedEventArgs e) => RotateRight();

    public void Flip() => _vm.Flip();

    private void Flip_Click(object sender, RoutedEventArgs e) => Flip();

    public void ResetAdjustments() => _vm.ResetAdjustments();

    private void Reset_Click(object sender, RoutedEventArgs e) => ResetAdjustments();

    public void ZoomIn() => StepZoom(inward: true);

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ZoomIn();

    public void ZoomOut() => StepZoom(inward: false);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ZoomOut();

    public void FitToWindow() => ResetZoomView();

    private void ZoomFit_Click(object sender, RoutedEventArgs e) => FitToWindow();

    public void ToggleCompare()
    {
        CompareToggle.IsChecked = !(CompareToggle.IsChecked ?? false);
        ApplyCompareToggle();
    }

    public void MinimizeWindow() => WindowState = WindowState.Minimized;

    public void ToggleWindowZoom() =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    public void BeginCrop()
    {
        if (!_vm.HasDocument || _cropMode)
        {
            return;
        }
        _cropMode = true;
        // The overlay works in fitted coordinates, so a zoomed canvas returns
        // to fit before it opens; the crop is chosen on the whole photo.
        ResetZoomView();
        ZoomDock.Visibility = Visibility.Collapsed;
        _pendingCrop = _vm.CurrentCrop ?? new CropValue(0, 0, 1, 1);
        _vm.IsCropping = true;
        CropOverlay.Visibility = Visibility.Visible;
        CropBar.Visibility = Visibility.Visible;
        UpdateCropOverlay();
        UpdateCompareOverlay();
        RefreshWorkspace();
    }

    private void CropCustom_Click(object sender, RoutedEventArgs e) => BeginCrop();

    public void ApplyCrop()
    {
        if (!_cropMode)
        {
            return;
        }
        var crop = _pendingCrop;
        EndCrop();
        _vm.ApplyCustomCrop(crop);
    }

    private void CropApply_Click(object sender, RoutedEventArgs e) => ApplyCrop();

    public void CancelCrop() => EndCrop();

    private void CropCancel_Click(object sender, RoutedEventArgs e) => CancelCrop();

    private void Crop_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string preset })
        {
            EndCrop();
            _vm.ApplyCrop(preset);
        }
    }

    private void EndCrop()
    {
        if (!_cropMode)
        {
            return;
        }
        _cropMode = false;
        ZoomDock.ClearValue(VisibilityProperty);
        CropOverlay.Visibility = Visibility.Collapsed;
        CropBar.Visibility = Visibility.Collapsed;
        _vm.IsCropping = false;
        UpdateCompareOverlay();
        RefreshWorkspace();
    }

    private void PreviewHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_cropMode)
        {
            UpdateCropOverlay();
        }
        UpdateCompareOverlay();
    }

    private void CropHandle_Drag(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb { Tag: string corner }
            || !Enum.TryParse<CropCorner>(corner, out var parsed))
        {
            return;
        }
        var fit = CurrentImageRect();
        if (fit.Width <= 0 || fit.Height <= 0)
        {
            return;
        }
        _pendingCrop = CropGeometry.Resize(_pendingCrop, parsed,
                                           e.HorizontalChange / fit.Width,
                                           e.VerticalChange / fit.Height);
        UpdateCropOverlay();
    }

    /// <summary>
    /// Dragging inside the frame slides the crop: the size is kept and the
    /// rectangle stays on the photo, as in the macOS overlay.
    /// </summary>
    private void CropBody_Drag(object sender, DragDeltaEventArgs e)
    {
        var fit = CurrentImageRect();
        if (fit.Width <= 0 || fit.Height <= 0)
        {
            return;
        }
        _pendingCrop = CropGeometry.Move(_pendingCrop, e.HorizontalChange / fit.Width,
                                         e.VerticalChange / fit.Height);
        UpdateCropOverlay();
    }

    /// <summary>Where the fitted photo sits inside the overlay's canvas.</summary>
    private DisplayRect CurrentImageRect() =>
        TryFittedRect(out var fit) ? fit : default;

    private void UpdateCropOverlay()
    {
        var fit = CurrentImageRect();
        if (fit.Width <= 0 || fit.Height <= 0)
        {
            return;
        }
        var x = fit.X + _pendingCrop.X * fit.Width;
        var y = fit.Y + _pendingCrop.Y * fit.Height;
        var width = _pendingCrop.Width * fit.Width;
        var height = _pendingCrop.Height * fit.Height;

        CropFrame.Width = width;
        CropFrame.Height = height;
        Canvas.SetLeft(CropFrame, x);
        Canvas.SetTop(CropFrame, y);

        var canvasWidth = PreviewHost.ActualWidth;
        var canvasHeight = PreviewHost.ActualHeight;
        Place(CropShadeTop, 0, 0, canvasWidth, y);
        Place(CropShadeBottom, 0, y + height, canvasWidth,
              Math.Max(0, canvasHeight - y - height));
        Place(CropShadeLeft, 0, y, x, height);
        Place(CropShadeRight, x + width, y, Math.Max(0, canvasWidth - x - width), height);

        Place(CropBody, x, y, width, height);

        SetLine(CropThirdV1, x + width / 3, y, x + width / 3, y + height);
        SetLine(CropThirdV2, x + width * 2 / 3, y, x + width * 2 / 3, y + height);
        SetLine(CropThirdH1, x, y + height / 3, x + width, y + height / 3);
        SetLine(CropThirdH2, x, y + height * 2 / 3, x + width, y + height * 2 / 3);

        CropBadgeText.Text = _vm.CropPixelText(_pendingCrop);
        CropBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var badgeWidth = CropBadge.DesiredSize.Width;
        var badgeHeight = CropBadge.DesiredSize.Height;
        var badgeY = y + height + 8;
        if (badgeY + badgeHeight > canvasHeight)
        {
            badgeY = Math.Max(0, y - badgeHeight - 8);
        }
        Canvas.SetLeft(CropBadge, Math.Clamp(x + (width - badgeWidth) / 2, 0,
                                             Math.Max(0, canvasWidth - badgeWidth)));
        Canvas.SetTop(CropBadge, badgeY);

        Centre(CropTopLeft, x, y);
        Centre(CropTopRight, x + width, y);
        Centre(CropBottomLeft, x, y + height);
        Centre(CropBottomRight, x + width, y + height);
    }

    private static void Place(FrameworkElement element, double x, double y,
                              double width, double height)
    {
        element.Width = Math.Max(0, width);
        element.Height = Math.Max(0, height);
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
    }

    private static void SetLine(Line line, double x1, double y1, double x2, double y2)
    {
        line.X1 = x1;
        line.Y1 = y1;
        line.X2 = x2;
        line.Y2 = y2;
    }

    private static void Centre(FrameworkElement element, double x, double y)
    {
        Canvas.SetLeft(element, x - element.Width / 2);
        Canvas.SetTop(element, y - element.Height / 2);
    }

    /// <summary>
    /// The non-fatal failure notice. It used to be a modal dialog, which stopped the
    /// app until somebody clicked OK; macOS raises a toast over the stage instead
    /// (<c>CompareCanvas.swift:145-215</c>), so the picture stays usable while the
    /// reason is on screen. An error is sticky: it remains until it is dismissed, so
    /// nobody loses the reason by looking away.
    /// </summary>
    private void Report(string headline, Exception error) =>
        _toasts.Report(error.Message, ToastKind.Error, headline);

    /// <summary>
    /// A project can carry macOS-only edits this host keeps in the file but
    /// cannot draw. Writing a photo that silently lacks them would look like a
    /// successful export of work that is not in the pixels.
    /// </summary>
    private bool ConfirmUnsupportedEdits(string action)
    {
        var edits = _vm.UnsupportedEdits;
        if (edits.Count == 0)
        {
            return true;
        }
        var answer = MessageBox.Show(this,
            $"This project carries edits this version cannot show: {string.Join(", ", edits)}.\n\n" +
            $"They stay in the project file, but {action} will not include them. Continue?",
            "Retouch Studio", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        return answer == MessageBoxResult.Yes;
    }

    /// <summary>
    /// The dark title bar is a Windows 10 20H1+ call. It is cosmetic, so a
    /// missing export or an older build falls back to the system colour.
    /// </summary>
    private void TryApplyDarkTitleBar()
    {
        const int UseImmersiveDarkMode = 20;
        const int UseImmersiveDarkModeBefore20H1 = 19;
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var enabled = 1;
            if (DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref enabled,
                                      sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(handle, UseImmersiveDarkModeBefore20H1,
                                      ref enabled, sizeof(int));
            }
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute,
                                                    ref int value, int size);
}
