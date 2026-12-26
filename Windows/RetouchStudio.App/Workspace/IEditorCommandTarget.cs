using RetouchStudio.Core.Workspace;

namespace RetouchStudio.App.Workspace;

/// <summary>
/// The window's half of the menu bar: one method for every command the catalog
/// says this platform can run.
///
/// The interface exists so the binding between a catalog id and real behaviour is
/// a thing a test can inspect. <see cref="WorkspaceCommandMap"/> walks
/// <see cref="EditorCommandCatalog.Available"/> and asks this interface for each
/// id, so a menu item that leads nowhere fails at construction instead of looking
/// fine until someone clicks it. MainWindow implements it; the headless tests
/// implement it with a recorder, which is how the same completeness rule is
/// checked without a window.
///
/// Only ids the catalog marks available appear here. An item whose feature is
/// missing on Windows is rendered disabled with its parity reason and has no
/// method, because wiring one would be the dead button the acceptance rule forbids.
/// </summary>
public interface IEditorCommandTarget
{
    /// <summary>The recent list, newest first, for the Open Recent submenu.</summary>
    IReadOnlyList<RecentEntry> RecentEntries();

    /// <summary>Opens one recent entry the way the dialogs do.</summary>
    void OpenRecent(RecentEntry entry);

    void OpenImage();
    void OpenProject();
    void ClearRecents();
    void CloseWindow();
    void SaveProject();
    void SaveProjectAs();
    void Export();
    void BatchExport();

    /// <summary>
    /// Stop the folder batch. The band's always-visible Cancel button is gone, so the menu row is the
    /// action's only address; it is enabled by <c>EditorFlags.IsBatchRunning</c>, which is the state the
    /// button could not express.
    /// </summary>
    void CancelBatchExport();

    /// <summary>Stop the single-photo export in flight. See <see cref="CancelBatchExport"/>.</summary>
    void CancelExport();

    /// <summary>
    /// The model manager. The reference reaches it from a bar button below its columns; this build keeps
    /// the action reachable from the Retouch menu instead.
    /// </summary>
    void ShowModelManager();

    void Exit();

    void Undo();
    void Redo();
    void RotateLeft();
    void RotateRight();
    void Flip();
    void BeginCrop();
    void ApplyCrop();
    void CancelCrop();

    void ZoomIn();
    void ZoomOut();
    void FitToWindow();

    void ResetAdjustments();
    void ToggleCompare();

    void MinimizeWindow();
    void ToggleWindowZoom();
}
