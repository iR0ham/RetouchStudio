using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using RetouchStudio.Core.Imaging;
using RetouchStudio.Core.IO;
using RetouchStudio.Core.Project;
using RetouchStudio.Core.Workspace;
using RetouchStudio.Imaging;

namespace RetouchStudio.UiTests;

/// <summary>
/// Drives the published editor through Windows UI Automation. The headless
/// suite proves the core, the codec and the view-model arithmetic; only an
/// automation client proves that a person's clicks reach them. The path here is
/// the golden one: open a photo through the Open dialog, move the Exposure
/// slider, export through the Save dialog, and read the written file back with
/// the real codec.
///
///   RetouchStudio.UiTests &lt;app.exe&gt; &lt;photo&gt; &lt;output.jpg&gt;
///       [golden|recovery|recoveryno|guard|project|batch|crop|compare|zoom|batchcancel|errors|drop|exportcancel|exportclose|workspace]
///
/// The app runs with an isolated recovery folder and an isolated recent-files
/// store, so a run cannot leave either in the owner's profile. RETOUCHSTUDIO_UI_SHOTS
/// names a folder for the workspace check's screenshots; unset, it writes none.
/// The recovery scenario is the exception: it seeds one copy there on purpose and
/// answers the prompt the host shows for it.
/// </summary>
internal static class Program
{
    private static readonly TimeSpan StartUpPatience = TimeSpan.FromSeconds(120);

    private static int Main(string[] args)
    {
        if (args.Length is < 3 or > 4)
        {
            Console.Error.WriteLine(
                "usage: RetouchStudio.UiTests <app.exe> <photo> <output.jpg> " +
                "[golden|recovery|recoveryno|guard|project|batch|crop|compare|zoom|" +
                "batchcancel|errors|drop|exportcancel|exportclose|workspace]");
            return 2;
        }
        var mode = args.Length == 4 ? args[3] : "golden";
        if (mode is not ("golden" or "recovery" or "recoveryno" or "guard" or "project"
                        or "batch" or "crop" or "compare" or "zoom" or "batchcancel"
                        or "errors" or "drop" or "exportcancel" or "exportclose"
                        or "workspace"))
        {
            Console.Error.WriteLine($"UI CHECK FAILED: unknown mode '{mode}'");
            return 2;
        }
        // Cycle 2 (owner order 2026-12-16): the nine export-touching modes are HELD.
        // They run only with the explicit opt-in token, which this repo sets in
        // exactly one place — Tools/build-windows.ps1, inside its
        // if ($AllowUiHoldModes) region — and which no CI workflow sets. Refusing
        // here, after the mode is resolved but before any path is normalised, any
        // output is deleted or the app is started, means a direct HOLD invocation
        // cannot launch the product or write an export either; the six authorized
        // modes are untouched by this gate. The guard in RetouchStudio.Tests pins
        // the token name and this position on both sides.
        if ((mode is "golden" or "project" or "batch" or "crop" or "batchcancel"
                 or "errors" or "drop" or "exportcancel" or "exportclose")
            && Environment.GetEnvironmentVariable("RETOUCHSTUDIO_UI_ALLOW_HOLD") != "1")
        {
            Console.Error.WriteLine(
                "UI HOLD MODE REFUSED: '" + mode + "' is on the export-touching HOLD " +
                "list. Set RETOUCHSTUDIO_UI_ALLOW_HOLD=1 — which Tools/build-windows.ps1 " +
                "does only when passed -AllowUiHoldModes — to opt in explicitly.");
            return 2;
        }
        var app = Path.GetFullPath(args[0]);
        var photo = Path.GetFullPath(args[1]);
        var output = Path.GetFullPath(args[2]);
        if (!File.Exists(app))
        {
            Console.Error.WriteLine($"UI CHECK FAILED: {app} does not exist");
            return 1;
        }
        if (!File.Exists(photo))
        {
            Console.Error.WriteLine($"UI CHECK FAILED: {photo} does not exist");
            return 1;
        }
        if (File.Exists(output))
        {
            File.Delete(output);
        }
        var recovery = Directory.CreateTempSubdirectory("retouchstudio-ui-recovery-");
        if (mode is "recovery" or "recoveryno")
        {
            SeedRecovery(recovery.FullName, photo);
        }

        var start = new ProcessStartInfo(app)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(app)!,
        };
        // An unexpected error prints and exits instead of hiding behind a
        // modal dialog the automation client would never see through.
        start.Environment["RETOUCHSTUDIO_NO_DIALOG"] = "1";
        start.Environment["RETOUCHSTUDIO_RECOVERY"] = recovery.FullName;
        // The recent-files store lives in the profile, so a run that opens photos
        // would otherwise leave the test fixture in the owner's File menu.
        start.Environment["RETOUCHSTUDIO_RECENTS"] = Path.Combine(recovery.FullName, "recents");

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("the app did not start");
        try
        {
            if (mode == "recovery")
            {
                RunRecovery(process, photo);
            }
            else if (mode == "recoveryno")
            {
                RunRecoveryDecline(process, app, photo, recovery.FullName);
            }
            else if (mode == "guard")
            {
                RunGuard(process, photo, output);
            }
            else if (mode == "project")
            {
                RunProject(process, app, photo, output, recovery.FullName);
            }
            else if (mode == "batch")
            {
                RunBatch(process, photo, output);
            }
            else if (mode == "crop")
            {
                RunCrop(process, photo, output);
            }
            else if (mode == "compare")
            {
                RunCompare(process, photo);
            }
            else if (mode == "zoom")
            {
                RunZoomPan(process, photo);
            }
            else if (mode == "batchcancel")
            {
                RunBatchCancel(process, photo, output);
            }
            else if (mode == "errors")
            {
                RunErrors(process, photo, output);
            }
            else if (mode == "drop")
            {
                RunDrop(process, photo, output);
            }
            else if (mode == "exportcancel")
            {
                RunExportCancel(process, output);
            }
            else if (mode == "exportclose")
            {
                RunExportClose(process, output);
            }
            else if (mode == "workspace")
            {
                RunWorkspace(process, photo, output);
            }
            else
            {
                Run(process, photo, output);
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"UI CHECK FAILED: {error.Message}");
            Dump(process);
            return 1;
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }
            try
            {
                Directory.Delete(recovery.FullName, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>
    /// Leaves one unsaved document in the recovery folder, as a crash would.
    /// The photo's identity is recorded, so the host offers the copy instead of
    /// quarantining it as foreign.
    /// </summary>
    private static void SeedRecovery(string directory, string photo)
    {
        var document = new JsonObject
        {
            ["version"] = 4,
            ["imagePath"] = photo,
            ["exportFormat"] = "jpeg",
            ["exportQuality"] = 0.92,
            ["adjustments"] = new JsonObject { ["exposure"] = 60 },
        };
        var project = Encoding.UTF8.GetBytes(document.ToJsonString());
        var snapshot = RecoverySnapshot.Capture(
            project, Encoding.UTF8.GetBytes("""{"version":4}"""), photo,
            DateTimeOffset.UtcNow);
        if (!new RecoveryStore(directory).WriteWorking(snapshot, out _))
        {
            throw new InvalidOperationException(
                "the seeded recovery copy was not written");
        }
    }

    /// <summary>
    /// The host offers the unsaved copy on launch. Restoring it must open the
    /// photo with the stored slider value; a headless test can reach the store
    /// but not the message box or the restore the person sees.
    /// </summary>
    private static void RunRecovery(Process process, string photo)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException("the main window never appeared");
        var prompt = WaitWindow(process.Id, "Recover unsaved changes", StartUpPatience)
            ?? throw new InvalidOperationException("the recovery prompt never appeared");
        Ok("the seeded unsaved copy raised the recovery prompt");
        var yes = FindButton(prompt, "Yes")
            ?? throw new InvalidOperationException("the recovery prompt has no Yes button");
        Invoke(yes);

        // The window was found before the prompt was answered, so the title
        // wait cannot miss a restore that finishes faster than one poll.
        var photoName = Path.GetFileName(photo);
        var opened = WaitFor(
            () => window.Current.Name.Contains(photoName, StringComparison.Ordinal),
            TimeSpan.FromSeconds(90));
        if (!opened)
        {
            throw new InvalidOperationException(
                $"the recovery did not open the photo; the title is '{window.Current.Name}'");
        }
        Ok($"the recovered document opened: '{window.Current.Name}'");

        var slider = FindInspectorSlider(window, "Exposure")
            ?? throw new InvalidOperationException("the Exposure slider is missing");
        var restored = WaitFor(
            () => slider.TryGetCurrentPattern(RangeValuePattern.Pattern, out var pattern)
                  && pattern is RangeValuePattern range
                  && Math.Abs(range.Current.Value - 60) < 0.5,
            TimeSpan.FromSeconds(10));
        if (!restored)
        {
            throw new InvalidOperationException("the restored Exposure value is not 60");
        }
        Ok("the restored document kept the unsaved Exposure value");

        var close = (WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern);
        close.Close();
        if (!process.WaitForExit(30_000))
        {
            DismissClosePrompt(process.Id);
            if (!process.WaitForExit(15_000))
            {
                throw new InvalidOperationException("the app did not close");
            }
        }
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"the app exited with {process.ExitCode}");
        }
        Ok("the app closed cleanly after a recovery");
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// "No" is the other half of the launch prompt: it must drop that one copy
    /// and keep the next launch quiet, instead of offering the discarded work
    /// again. The store's own suite proves the file goes; only this drives the
    /// button a person sees.
    /// </summary>
    private static void RunRecoveryDecline(Process process, string app, string photo,
                                           string recoveryDirectory)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException("the main window never appeared");
        var prompt = WaitWindow(process.Id, "Recover unsaved changes", StartUpPatience)
            ?? throw new InvalidOperationException("the recovery prompt never appeared");
        Ok("the seeded unsaved copy raised the recovery prompt");
        var promptHandle = (IntPtr)prompt.Current.NativeWindowHandle;
        var no = FindButton(prompt, "No")
            ?? throw new InvalidOperationException("the recovery prompt has no No button");
        Invoke(no);
        if (!WaitFor(() => !IsWindowVisible(promptHandle), TimeSpan.FromSeconds(15)))
        {
            throw new InvalidOperationException("the declined prompt stayed on screen");
        }
        Ok("No closed the prompt");

        // An empty editor keeps the plain title; anything else means the
        // decline restored the copy it was told to drop.
        if (!WaitFor(() => window.Current.Name == "Retouch Studio", TimeSpan.FromSeconds(15)))
        {
            throw new InvalidOperationException(
                $"declining did not leave an empty editor; the title is '{window.Current.Name}'");
        }
        Ok($"declining left the editor empty: '{window.Current.Name}'");

        CloseCleanly(window, process);

        var start = new ProcessStartInfo(app)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(app)!,
        };
        start.Environment["RETOUCHSTUDIO_NO_DIALOG"] = "1";
        start.Environment["RETOUCHSTUDIO_RECOVERY"] = recoveryDirectory;
        using var quiet = Process.Start(start)
            ?? throw new InvalidOperationException("the app did not restart");
        var second = WaitWindow(quiet.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException("the second window never appeared");

        // The prompt is raised while the window loads, so a quiet stretch after
        // the window appears is the evidence that nothing was offered again.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (FindVisibleWindow(quiet.Id, "Recover unsaved changes") != IntPtr.Zero)
            {
                throw new InvalidOperationException(
                    "the discarded copy was offered again on the next launch");
            }
            Thread.Sleep(250);
        }
        Ok("the next launch offered nothing to recover");

        if (!WaitFor(() => second.Current.Name == "Retouch Studio", TimeSpan.FromSeconds(15)))
        {
            throw new InvalidOperationException(
                $"the quiet launch is not an empty editor; the title is '{second.Current.Name}'");
        }
        Ok($"the quiet launch is an empty editor: '{second.Current.Name}'");
        CloseCleanly(second, quiet);
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// Opens a project whose edits this version cannot show and proves Export
    /// names them before writing anything. "No" must leave the photo unwritten
    /// and the document open, which is the whole point of the guard.
    /// </summary>
    private static void RunGuard(Process process, string photo, string output)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException("the main window never appeared");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;

        var project = Path.ChangeExtension(output, ".retouch");
        // The project is written by the same codec the app opens, so the
        // seeded file cannot differ from a project the host itself saved.
        using (var session = ProjectSession.Create(photo))
        {
            session.Document.SetAdjustment("smooth", 30);
            session.Commit();
            session.Save(project);
        }
        Ok("seeded a project carrying skin retouching");

        // "Open Project" is a File menu row since the shell rework (the toolbar
        // button is gone); the row carries the catalog id, is enabled while the
        // editor is idle, and opens the same dialog (MainWindow.xaml.cs). The
        // helper expands the File popup first: the row exists only while it is open.
        InvokeMenuCommand(process.Id, mainHandle, EditorCommandCatalog.FileOpenProject,
                          "Open Project…");
        var dialogHandle = WaitNewWindow(process.Id, mainHandle, TimeSpan.FromSeconds(30))
            ?? throw new InvalidOperationException("the Open Project click opened no window");
        var openDialog = AutomationElement.FromHandle(dialogHandle);
        var openEdit = SetFileName(openDialog, project);
        if (!WaitFor(() => ReadValue(openEdit) == project, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"the file-name box holds '{ReadValue(openEdit)}' instead of '{project}'");
        }
        CommitFileName(openEdit);
        if (!WaitFor(() => !IsWindowVisible(dialogHandle), TimeSpan.FromSeconds(30)))
        {
            PressDefaultButton(openDialog, "Open");
            if (!WaitFor(() => !IsWindowVisible(dialogHandle), TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException(
                    "the Open Project dialog stayed open; " + DescribeWindow(openDialog));
            }
        }
        var photoName = Path.GetFileName(photo);
        if (!WaitFor(() => window.Current.Name.Contains(photoName, StringComparison.Ordinal),
                     TimeSpan.FromSeconds(90)))
        {
            throw new InvalidOperationException(
                $"the project did not open; the title is '{window.Current.Name}'; " +
                $"the windows are {DescribeAppWindows(process.Id)}; the texts are " +
                DescribeTexts(window));
        }
        Ok($"the project opened with its photo: '{window.Current.Name}'");

        var export = FindButton(window, "Export")
            ?? throw new InvalidOperationException("the Export button is missing");
        Invoke(export);
        var promptHandle = WaitNewWindow(process.Id, mainHandle, TimeSpan.FromSeconds(30))
            ?? throw new InvalidOperationException("the Export click opened no window");
        var prompt = AutomationElement.FromHandle(promptHandle);
        var texts = AllTexts(prompt);
        if (!texts.Contains("cannot show", StringComparison.Ordinal)
            || !texts.Contains("skin retouching", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"the Export click did not raise the unsupported-edit prompt; " +
                $"'{prompt.Current.Name}' says '{texts}'");
        }
        Ok("Export named the skin retouching this version cannot show");

        var no = FindButton(prompt, "No")
            ?? throw new InvalidOperationException("the prompt has no No button");
        Invoke(no);
        if (!WaitFor(() => !IsWindowVisible(promptHandle), TimeSpan.FromSeconds(15)))
        {
            throw new InvalidOperationException("the unsupported-edit prompt stayed open after No");
        }
        Thread.Sleep(1500);
        if (File.Exists(output))
        {
            throw new InvalidOperationException("the export wrote a file after No");
        }
        Ok("No dismissed the prompt and wrote nothing");

        var close = (WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern);
        close.Close();
        if (!process.WaitForExit(30_000))
        {
            DismissClosePrompt(process.Id);
            if (!process.WaitForExit(15_000))
            {
                throw new InvalidOperationException("the app did not close");
            }
        }
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"the app exited with {process.ExitCode}");
        }
        Ok("the app closed cleanly after the guard prompt");
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// Every failure path ends in a message box a person can read, and none of
    /// them may cost the document that was open: a corrupt photo, a corrupt
    /// project and a save onto a file another program holds all fail without
    /// replacing what the window shows. A destination another program holds
    /// open must also fail the export without touching that file. The app must
    /// stay open and usable after each one.
    /// </summary>
    private static void RunErrors(Process process, string photo, string output)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException("the main window never appeared");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;
        Ok("the app opened a window UIA can see");

        // A good photo first: every failure below is judged against it.
        OpenPhoto(window, process, photo);
        var openTitle = window.Current.Name;

        var broken = Path.ChangeExtension(output, ".broken" + Path.GetExtension(photo));
        File.WriteAllText(broken, "this is not a photo");
        // Re-open while the good photo is loaded: RefreshSlotPhases removed the
        // canvas pill (canvas.openImage) from the visual tree, so the status card
        // (card.status.open) is the only open control in this state. This site keeps
        // its own corrupt-file picker flow and assertions; only the button discovery
        // changes.
        var open = FindStatusCardOpenButton(window)
            ?? throw new InvalidOperationException(
                "the status-card Open button is missing while a document is loaded " +
                "(AutomationId card.status.open, Name 'Open')");
        Invoke(open);
        var openDialogHandle = WaitFileDialog(process.Id, mainHandle, TimeSpan.FromSeconds(90))
            ?? throw new InvalidOperationException("the Open dialog never appeared");
        var openDialog = AutomationElement.FromHandle(openDialogHandle);
        SetFileName(openDialog, broken);
        PressDefaultButton(openDialog, "Open");

        var openError = DismissMessageBox(process.Id, mainHandle, TimeSpan.FromSeconds(60));
        if (openError is null || !openError.Contains("could not be opened", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"opening a corrupt photo said {openError ?? "nothing"}; the app's windows are " +
                DescribeAppWindows(process.Id));
        }
        Ok($"a corrupt photo is reported: {openError}");
        if (process.HasExited)
        {
            throw new InvalidOperationException("the app exited on a corrupt photo");
        }
        if (!WaitFor(() => window.Current.Name == openTitle, TimeSpan.FromSeconds(15)))
        {
            throw new InvalidOperationException(
                $"a corrupt photo replaced the open document; the title is " +
                $"'{window.Current.Name}' instead of '{openTitle}'");
        }
        var export = FindButton(window, "Export")
            ?? throw new InvalidOperationException("the Export button is missing");
        if (!WaitFor(() => export.Current.IsEnabled, TimeSpan.FromSeconds(15)))
        {
            throw new InvalidOperationException(
                "Export is disabled after a corrupt photo, so the document is gone");
        }
        Ok("a corrupt photo left the previous photo open and Export enabled");

        // A project file the codec cannot read is the same promise: a message,
        // and the photo that was open stays the document.
        var brokenProject = Path.ChangeExtension(output, ".broken.retouch");
        File.WriteAllText(brokenProject, "{ this is not a project");
        // File menu row now (see RunGuard); the editor is idle with the photo loaded,
        // which is what the row's IsIdle requirement asks for.
        InvokeMenuCommand(process.Id, mainHandle, EditorCommandCatalog.FileOpenProject,
                          "Open Project…");
        var projectDialogHandle = WaitFileDialog(process.Id, mainHandle, TimeSpan.FromSeconds(60))
            ?? throw new InvalidOperationException("the Open Project dialog never appeared");
        var projectDialog = AutomationElement.FromHandle(projectDialogHandle);
        SetFileName(projectDialog, brokenProject);
        PressDefaultButton(projectDialog, "Open");

        var projectError = DismissMessageBox(process.Id, mainHandle, TimeSpan.FromSeconds(60));
        if (projectError is null
            || !projectError.Contains("project could not be opened", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"opening a corrupt project said {projectError ?? "nothing"}; " +
                "the app's windows are " + DescribeAppWindows(process.Id));
        }
        Ok($"a corrupt project is reported: {projectError}");
        if (process.HasExited)
        {
            throw new InvalidOperationException("the app exited on a corrupt project");
        }
        if (!WaitFor(() => window.Current.Name == openTitle, TimeSpan.FromSeconds(15)))
        {
            throw new InvalidOperationException(
                $"a corrupt project replaced the open document; the title is " +
                $"'{window.Current.Name}' instead of '{openTitle}'");
        }
        Ok("a corrupt project left the previous photo open");

        // Saving onto a file another program holds with no sharing cannot
        // publish its bytes. The previous project must survive untouched.
        var lockedProject = Path.ChangeExtension(output, ".locked.retouch");
        var projectSentinel = Encoding.UTF8.GetBytes("the project that was here before");
        File.WriteAllBytes(lockedProject, projectSentinel);
        using (new FileStream(lockedProject, FileMode.Open, FileAccess.ReadWrite,
                              FileShare.None))
        {
            // File menu row now; a document is open and the editor is idle, which is
            // what the row's HasDocument|IsIdle requirement asks for.
            InvokeMenuCommand(process.Id, mainHandle, EditorCommandCatalog.FileSaveProject,
                              "Save Project");
            var projectSaveHandle = WaitFileDialog(process.Id, mainHandle, TimeSpan.FromSeconds(60))
                ?? throw new InvalidOperationException("the Save Project click opened no dialog");
            var projectSaveDialog = AutomationElement.FromHandle(projectSaveHandle);
            var projectSaveEdit = SetFileName(projectSaveDialog, lockedProject);
            CommitFileName(projectSaveEdit);
            var projectReplace = WaitForReplacePrompt(process.Id, projectSaveHandle,
                                                      TimeSpan.FromSeconds(10));
            if (projectReplace is null && IsWindowVisible(projectSaveHandle))
            {
                PressDefaultButton(projectSaveDialog, "Save");
                projectReplace = WaitForReplacePrompt(process.Id, projectSaveHandle,
                                                      TimeSpan.FromSeconds(20));
                if (projectReplace is null && IsWindowVisible(projectSaveHandle))
                {
                    throw new InvalidOperationException(
                        "the Save Project dialog never offered to replace the locked file; " +
                        DescribeWindow(projectSaveDialog));
                }
            }
            if (projectReplace is not null)
            {
                Invoke(projectReplace);
            }
            if (!WaitFor(() => !IsWindowVisible(projectSaveHandle), TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException(
                    "the Save Project dialog stayed open; " +
                    DescribeWindow(projectSaveDialog));
            }

            var saveError = DismissMessageBox(process.Id, mainHandle, TimeSpan.FromSeconds(60));
            if (saveError is null
                || !saveError.Contains("could not be saved", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"saving onto a locked file said {saveError ?? "nothing"}; " +
                    "the app's windows are " + DescribeAppWindows(process.Id));
            }
            Ok($"a locked project destination is reported: {saveError}");
        }
        // The lock is released first: a handle opened with no sharing blocks
        // this process's own read as well, and the point is the bytes on disk.
        if (!File.ReadAllBytes(lockedProject).SequenceEqual(projectSentinel))
        {
            throw new InvalidOperationException(
                "the failed save changed the locked project file");
        }
        Ok("the failed save left the locked project untouched");
        if (!WaitFor(() => window.Current.Name == openTitle, TimeSpan.FromSeconds(15)))
        {
            throw new InvalidOperationException(
                $"a failed save replaced the open document; the title is " +
                $"'{window.Current.Name}' instead of '{openTitle}'");
        }

        // A file another program holds with no sharing cannot be written. The
        // Save dialog still offers to replace it, which is the moment the write
        // is attempted and fails.
        var locked = Path.ChangeExtension(output, ".locked.jpg");
        var placeholder = new byte[1024];
        File.WriteAllBytes(locked, placeholder);
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite,
                                        FileShare.None);
        Invoke(export);
        var saveHandle = WaitFileDialog(process.Id, mainHandle, TimeSpan.FromSeconds(30))
            ?? throw new InvalidOperationException("the Export click opened no dialog");
        var saveDialog = AutomationElement.FromHandle(saveHandle);
        var saveEdit = SetFileName(saveDialog, locked);
        CommitFileName(saveEdit);
        // An existing name first raises the dialog's own replace question. The
        // Enter can be swallowed by an auto-complete suggestion, so Save is
        // pressed when nothing has happened yet.
        var replace = WaitForReplacePrompt(process.Id, saveHandle, TimeSpan.FromSeconds(10));
        if (replace is null && IsWindowVisible(saveHandle))
        {
            PressDefaultButton(saveDialog, "Save");
            replace = WaitForReplacePrompt(process.Id, saveHandle, TimeSpan.FromSeconds(20));
            if (replace is null && IsWindowVisible(saveHandle))
            {
                throw new InvalidOperationException(
                    "the Export dialog never offered to replace the locked file; " +
                    DescribeWindow(saveDialog));
            }
        }
        if (replace is not null)
        {
            Invoke(replace);
        }
        if (!WaitFor(() => !IsWindowVisible(saveHandle), TimeSpan.FromSeconds(30)))
        {
            throw new InvalidOperationException(
                "the Export dialog stayed open; " + DescribeWindow(saveDialog));
        }

        var exportError = DismissMessageBox(process.Id, mainHandle, TimeSpan.FromSeconds(60));
        if (exportError is null
            || !exportError.Contains("could not be exported", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"exporting onto a locked file said {exportError ?? "nothing"}; " +
                "the app's windows are " + DescribeAppWindows(process.Id));
        }
        Ok($"a locked destination is reported: {exportError}");
        if (new FileInfo(locked).Length != placeholder.Length)
        {
            throw new InvalidOperationException(
                "the failed export changed the locked file");
        }
        Ok("the failed export left the locked file untouched");

        CloseCleanly(window, process);
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// The workspace slice, on a running window: the menu bar and the shortcuts it
    /// registers, the recent-files store, the toast surface and the navigation rail.
    ///
    /// The headless suite proves the command catalog, the key map and the store
    /// arithmetic; only an automation client proves the host installs them - that the
    /// bar carries the six macOS sections, that a row this host can serve is enabled
    /// and a row it cannot is disabled with its reason, that an enabled row runs its
    /// command, that a printed gesture reaches the same handler as the toolbar button,
    /// that opening a photo lands under File > Open Recent and Clear Menu takes it
    /// away, that a failed open raises a dismissible card in the window instead of a
    /// dialog, and that the rail offers only the modes this host backs.
    /// </summary>
    private static void RunWorkspace(Process process, string photo, string output)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException("the main window never appeared");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;
        var bounds = FitWindowToScreen(window);
        Ok("the app opened a window UIA can see");

        var bar = Only(FindByIds(process.Id, "menu.bar"), "the menu bar");
        var sections = bar.FindAll(TreeScope.Children, new PropertyCondition(
                AutomationElement.ControlTypeProperty, ControlType.MenuItem))
            .Cast<AutomationElement>().Select(item => item.Current.Name).ToArray();
        var expected = new[] { "File", "Edit", "View", "Retouch", "Window", "Help" };
        if (!sections.SequenceEqual(expected))
        {
            throw new InvalidOperationException(
                $"the menu bar reads '{string.Join("/", sections)}', not " +
                $"'{string.Join("/", expected)}'");
        }
        Ok($"the menu bar shows {string.Join(" ", sections)}");
        Shoot("01-menu-bar", Frame(process.Id, mainHandle, bounds));

        // With nothing open: reaching for a photo works, saving is withheld, and the
        // one File row this host has no feature for is disabled and says why. That is
        // the "no dead buttons" promise checked where a person meets it. The reason a
        // person reads is the plain sentence the catalog prints as the tooltip - WPF
        // surfaces it as live UIA HelpText, and the unit contract (WorkspaceTests)
        // forbids internal row ids in that ink - so the parity row the row is waiting
        // on is checked where the contract holds it: the catalog entry's own ParityRow,
        // the field the checks and the evidence cite.
        ExpandMenu(process.Id, mainHandle, "menu.file");
        if (!MenuRow(process.Id, EditorCommandCatalog.FileOpenImage).Current.IsEnabled)
        {
            throw new InvalidOperationException("Open Image is disabled with nothing open");
        }
        if (MenuRow(process.Id, EditorCommandCatalog.FileSaveProject).Current.IsEnabled)
        {
            throw new InvalidOperationException("Save Project is enabled before a document");
        }
        var settings = MenuRow(process.Id, EditorCommandCatalog.AppSettings);
        if (settings.Current.IsEnabled
            || !string.Equals(settings.Current.HelpText, EditorCommandCatalog.ReasonSettings,
                              StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Settings reads enabled={settings.Current.IsEnabled} with reason " +
                $"'{settings.Current.HelpText}'; a row with no feature behind it has to be " +
                $"disabled and carry exactly the plain reason " +
                $"'{EditorCommandCatalog.ReasonSettings}'");
        }
        var settingsEntry = EditorCommandCatalog.Find(EditorCommandCatalog.AppSettings);
        if (settingsEntry?.ParityRow != "M42")
        {
            throw new InvalidOperationException(
                settingsEntry is null
                    ? "the catalog carries no app.settings entry, so nothing tracks the parity " +
                      "row the disabled Settings row is waiting on"
                    : $"app.settings tracks parity row " +
                      $"'{settingsEntry.ParityRow ?? "nothing"}' instead of M42; the parity row " +
                      "is cited from the catalog entry, not from the tooltip ink");
        }
        Ok("an empty window offers open, withholds save, and explains Settings");
        Shoot("02-file-menu-empty", Frame(process.Id, mainHandle, bounds));

        // A row the menu marks available runs a real command: Open Image… is the
        // picker, and the photo arrives in the window.
        Invoke(MenuRow(process.Id, EditorCommandCatalog.FileOpenImage));
        var picker = WaitWindow(process.Id, "Open Photo", TimeSpan.FromSeconds(90))
            ?? throw new InvalidOperationException("the menu row did not open the picker");
        Ok("the File menu's Open Image row opened its dialog");
        var pickerHandle = picker.Current.NativeWindowHandle;
        CommitPicker(picker, pickerHandle, photo);
        var name = Path.GetFileName(photo);
        if (!WaitFor(() => window.Current.Name.Contains(name, StringComparison.Ordinal),
                     TimeSpan.FromSeconds(90)))
        {
            throw new InvalidOperationException(
                $"the menu row did not open the photo; the title is '{window.Current.Name}'");
        }
        Ok($"a menu row opened {name}");

        // Enabled state is the live editor state, not a snapshot of the build.
        ExpandMenu(process.Id, mainHandle, "menu.file");
        if (!MenuRow(process.Id, EditorCommandCatalog.FileSaveProject).Current.IsEnabled)
        {
            throw new InvalidOperationException(
                "Save Project is still disabled after a photo opened through the menu");
        }
        Ok("the menu follows the editor state once a document is open");

        // The store is written on open, so the photo has to be under Open Recent.
        var listed = RecentRows(OpenRecent(process.Id, mainHandle));
        if (!listed.Contains(name))
        {
            throw new InvalidOperationException(
                $"File > Open Recent reads '{string.Join("/", listed)}', which does not " +
                $"list the photo that was just opened");
        }
        Ok($"the photo is in Open Recent: {string.Join(" ", listed)}");
        Shoot("03-recent-files", Frame(process.Id, mainHandle, bounds));

        Invoke(RecentRow(process.Id, mainHandle, EditorCommandCatalog.FileRecentClear));
        if (!WaitFor(() => !RecentRow(process.Id, mainHandle, EditorCommandCatalog.FileRecentClear)
                            .Current.IsEnabled, TimeSpan.FromSeconds(15)))
        {
            throw new InvalidOperationException(
                "Clear Menu stayed enabled after clearing, so it is a dead row");
        }
        var emptied = RecentRows(OpenRecent(process.Id, mainHandle));
        if (!emptied.Contains(EditorCommandCatalog.EmptyRecentsTitle) || emptied.Contains(name))
        {
            throw new InvalidOperationException(
                $"the cleared list reads '{string.Join("/", emptied)}' instead of the " +
                $"empty state '{EditorCommandCatalog.EmptyRecentsTitle}'");
        }
        Ok("Clear Menu empties the list and leaves the empty-state row");

        // The gestures the rows print. Both spellings of Fit are registered; the
        // check uses the one the macOS menu shows as ⌘0, which is the digit row.
        Collapse(process.Id, "menu.file");
        var zoomIn = FindButton(window, "Zoom in")
            ?? throw new InvalidOperationException("the Zoom in button is missing");
        var zoomOut = FindButton(window, "Zoom out")
            ?? throw new InvalidOperationException("the Zoom out button is missing");
        if (ZoomLabel(window, zoomOut, zoomIn) != "Fit")
        {
            throw new InvalidOperationException(
                $"a freshly opened photo is labelled '{ZoomLabel(window, zoomOut, zoomIn)}'");
        }
        PressChord(mainHandle, VkControl, VkOemPlus);
        if (!WaitFor(() => ZoomLabel(window, zoomOut, zoomIn) == "150%",
                     TimeSpan.FromSeconds(12)))
        {
            throw new InvalidOperationException(
                $"Ctrl++ did not zoom; the dock reads '{ZoomLabel(window, zoomOut, zoomIn)}'");
        }
        Ok("Ctrl++ runs the same Zoom In the menu prints beside the row");
        PressChord(mainHandle, VkControl, VkD0);
        if (!WaitFor(() => ZoomLabel(window, zoomOut, zoomIn) == "Fit",
                     TimeSpan.FromSeconds(12)))
        {
            throw new InvalidOperationException(
                $"Ctrl+0 did not fit; the dock reads '{ZoomLabel(window, zoomOut, zoomIn)}'");
        }
        Ok("Ctrl+0 runs Fit to Window");

        // The rail is the catalog rendered: the entries this host backs, and none of
        // the deferred ones, because a mode with no feature is not a button to press.
        var rail = Only(FindByIds(process.Id, "shell.rail"), "the navigation rail");
        var pills = rail.FindAll(TreeScope.Descendants, new PropertyCondition(
                AutomationElement.ControlTypeProperty, ControlType.Button))
            .Cast<AutomationElement>()
            .ToDictionary(item => item.Current.AutomationId, item => item);
        var visible = ShellModeCatalog.VisibleModes().Select(mode => "mode." + mode.Id).ToArray();
        var deferred = ShellModeCatalog.DeferredModes().Select(mode => "mode." + mode.Id).ToArray();
        if (!visible.All(pills.ContainsKey) || pills.Count != visible.Length)
        {
            throw new InvalidOperationException(
                $"the rail reads '{string.Join("/", pills.Keys.Select(key => key[5..]))}', " +
                $"expected '{string.Join("/", visible.Select(key => key[5..]))}'");
        }
        if (deferred.Any(pills.ContainsKey))
        {
            throw new InvalidOperationException(
                $"the rail renders a mode this host does not back: " +
                $"'{string.Join("/", deferred.Where(pills.ContainsKey))}'");
        }
        Ok($"the rail is {string.Join(" ", visible.Select(key => key[5..]))}, with no dead entries");

        // The crop entry proves navigation through the inspector section it opens,
        // not through the pill itself. The pill is a plain Button (App.xaml,
        // ModePillTemplate): its checked state lands in Tag through the
        // ModeStateConverter MultiBinding, which the automation tree cannot read,
        // and its Description is only ever rendered as static tooltip/help ink
        // (App.xaml ToolTip, MainWindow.xaml ItemContainerStyle HelpText) - it says
        // the same sentence before and after, so it proves nothing moved. What does
        // move is the accordion header: Navigate opens the section the entry names
        // (crop -> inspector.crop, ShellModeCatalog.SectionCrop) and the header's
        // ExpandCollapse state follows the section's IsExpanded (Shell.xaml,
        // RsAccordion; AccordionHeader answers ExpandCollapse as one press). At rest
        // exactly one panel is open - Skin (ShellState builds the sections with
        // IsExpanded = section.Id == "skin" and selects the skin tool by default,
        // which leaves the crop section, Tool "crop", shut) - so the crop header
        // starts Collapsed and selecting the pill must take it to Expanded.
        var cropMode = ShellModeCatalog.Find("crop")
            ?? throw new InvalidOperationException("the catalog has no crop entry");
        var cropSectionId = cropMode.TargetSection
            ?? throw new InvalidOperationException("the crop entry names no inspector section");
        var cropHeader = FindByAutomationId(window, cropSectionId)
            ?? throw new InvalidOperationException(
                $"the inspector section header for '{cropMode.Title}' is missing " +
                $"(AutomationId {cropSectionId})");
        if (!cropHeader.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var cropExpandPattern)
            || cropExpandPattern is not ExpandCollapsePattern cropExpand)
        {
            throw new InvalidOperationException(
                $"the inspector section header for '{cropMode.Title}' does not answer ExpandCollapse");
        }
        var cropBefore = cropExpand.Current.ExpandCollapseState;
        if (cropBefore != ExpandCollapseState.Collapsed)
        {
            throw new InvalidOperationException(
                $"the '{cropSectionId}' header already read {cropBefore} before the selection; " +
                "the rest state keeps every panel but Skin shut, so the crop entry had nothing " +
                "to open");
        }
        Invoke(pills["mode.crop"]);
        if (!WaitFor(() =>
            {
                try
                {
                    return cropExpand.Current.ExpandCollapseState == ExpandCollapseState.Expanded;
                }
                catch (ElementNotAvailableException)
                {
                    return false;
                }
            }, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"selecting '{cropMode.Title}' did not open section '{cropSectionId}': the header " +
                $"still reads {cropBefore}");
        }
        Ok($"the crop entry navigates and says so: '{cropMode.Title}' opened");
        Shoot("04-tool-rail", Frame(process.Id, mainHandle, bounds));

        var compareMode = ShellModeCatalog.Find("compare")
            ?? throw new InvalidOperationException("the catalog has no compare entry");
        if (!compareMode.IsToggle)
        {
            throw new InvalidOperationException("the catalog's compare entry is not a toggle");
        }
        var compareBox = FindButton(window, "Compare before and after")
            ?? throw new InvalidOperationException("the compare control is missing");
        var toggle = (TogglePattern)compareBox.GetCurrentPattern(TogglePattern.Pattern);
        var resting = toggle.Current.ToggleState;
        Invoke(pills["mode.compare"]);
        if (!WaitFor(() => toggle.Current.ToggleState != resting, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                "the compare entry did not reach the canvas; the control still reads " +
                $"{resting}");
        }
        Ok("the compare entry acts on the canvas instead of navigating");
        Invoke(pills["mode.compare"]);

        // A failed open is a card in the window, not a dialog in front of it. The
        // window count is the proof: a modal would add a visible top-level window.
        var quiet = VisibleWindows(process.Id).Count;
        var broken = Path.ChangeExtension(output, ".broken" + Path.GetExtension(photo));
        File.WriteAllText(broken, "this is not a photo");
        ExpandMenu(process.Id, mainHandle, "menu.file");
        Invoke(MenuRow(process.Id, EditorCommandCatalog.FileOpenImage));
        var brokenPicker = WaitWindow(process.Id, "Open Photo", TimeSpan.FromSeconds(90))
            ?? throw new InvalidOperationException("the second open did not raise a picker");
        CommitPicker(brokenPicker, brokenPicker.Current.NativeWindowHandle, broken);
        if (!WaitFor(() => VisibleWindows(process.Id).Count == quiet, TimeSpan.FromSeconds(30)))
        {
            throw new InvalidOperationException(
                $"the failed open left {VisibleWindows(process.Id).Count} windows up, so it " +
                "is still a dialog");
        }
        var card = WaitToast(process.Id, TimeSpan.FromSeconds(60));
        if (card is null)
        {
            throw new InvalidOperationException("a corrupt photo raised no card in the window");
        }
        if (!card.Current.Name.Contains("could not be opened", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"the card says '{card.Current.Name}', which does not report the failure");
        }
        if (!window.Current.Name.Contains(name, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"the failed open cost the document; the title is '{window.Current.Name}'");
        }
        Ok($"a corrupt photo is reported in place: '{card.Current.Name}'");
        Shoot("05-toast-visible", Frame(process.Id, mainHandle, bounds));
        Invoke(Only(FindByIds(process.Id, "ToastDismiss"), "the card's dismiss button"));
        if (!WaitFor(() => FindByIds(process.Id, "ToastCard").Count == 0,
                     TimeSpan.FromSeconds(15)))
        {
            throw new InvalidOperationException("the card stayed after it was dismissed");
        }
        Ok("the card clears, which is what makes it a toast and not a dialog");

        // A recent row whose file has disappeared is handled at the click, the way
        // EditorModel.openRecent does it on macOS: the entry is removed, the status line
        // says where it went, and no card is raised for a file that is simply not there.
        // The copy is opened as an ordinary photo first, so the row is one the store wrote
        // from a real open rather than one the test arranged.
        var vanished = Path.Combine(Path.GetTempPath(), "retouchstudio-s1-vanished.png");
        File.Copy(photo, vanished, overwrite: true);
        ExpandMenu(process.Id, mainHandle, "menu.file");
        Invoke(MenuRow(process.Id, EditorCommandCatalog.FileOpenImage));
        var copyPicker = WaitWindow(process.Id, "Open Photo", TimeSpan.FromSeconds(90))
            ?? throw new InvalidOperationException("the row did not open the picker for the copy");
        CommitPicker(copyPicker, copyPicker.Current.NativeWindowHandle, vanished);
        var vanishedName = Path.GetFileName(vanished);
        if (!WaitFor(() => window.Current.Name.Contains(vanishedName, StringComparison.Ordinal),
                     TimeSpan.FromSeconds(90)))
        {
            throw new InvalidOperationException(
                $"the copy did not open; the title is '{window.Current.Name}'");
        }
        File.Delete(vanished);

        var beforeMissing = VisibleWindows(process.Id).Count;
        Invoke(RecentRowByName(OpenRecent(process.Id, mainHandle), vanishedName));
        var missingLine = EditorCommandCatalog.RecentMissingMessage(vanishedName);
        if (!WaitFor(() => StatusText(process.Id) == missingLine, TimeSpan.FromSeconds(15)))
        {
            throw new InvalidOperationException(
                $"the status line reads '{StatusText(process.Id)}' after a vanished recent " +
                $"file was chosen, not '{missingLine}'");
        }
        if (VisibleWindows(process.Id).Count != beforeMissing)
        {
            throw new InvalidOperationException(
                $"choosing a vanished recent file added a window ({beforeMissing} before, " +
                $"{VisibleWindows(process.Id).Count} after), so it is reported modally");
        }
        if (!window.Current.Name.Contains(vanishedName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"the vanished row cost the document; the title is '{window.Current.Name}'");
        }
        var afterMissing = RecentRows(OpenRecent(process.Id, mainHandle));
        if (afterMissing.Contains(vanishedName))
        {
            throw new InvalidOperationException(
                "Open Recent still offers the vanished file, so the entry was never removed");
        }
        Ok($"a vanished recent file is named on the status line and drops its row: {missingLine}");

        // File > Exit is the last row of the menu; it closes the app outright, and a
        // run that ends by itself is the run an operator can trust.
        ExpandMenu(process.Id, mainHandle, "menu.file");
        Invoke(MenuRow(process.Id, EditorCommandCatalog.FileExit));
        if (!WaitFor(() => process.HasExited, TimeSpan.FromSeconds(30)))
        {
            throw new InvalidOperationException("File > Exit left the app running");
        }
        Ok("File > Exit closes the app");
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// Types a path into a file picker and commits it with the keyboard, then waits for
    /// the picker to go away. The keystroke is what carries the commit here: the dialog
    /// accepts the typed path into its box (checked below) yet leaves a
    /// <c>WM_KEYDOWN</c> sent to that box unhandled on this host, and its default button
    /// is not reachable as a UIA Button - the button-shaped controls it exposes are
    /// Help, View Slider, Organize, New folder, the scroll arrows, Cancel and Close.
    /// Pressing the id-1 control the loose lookup finds instead is not an answer: it
    /// measured as opening whichever thumbnail was highlighted rather than the file that
    /// was typed, so a wrong result would pass. If the Enter below does not close the
    /// picker, the failure names the controls carrying that id, and Draft PR #169 owns
    /// the fix rather than this check.
    /// </summary>
    private static void CommitPicker(AutomationElement picker, IntPtr handle, string path)
    {
        var edit = SetFileName(picker, path);
        if (!WaitFor(() => ReadValue(edit) == path, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"the picker's file-name box holds '{ReadValue(edit)}' instead of '{path}'");
        }
        edit.SetFocus();
        keybd_event(VkReturn, 0, 0, IntPtr.Zero);
        keybd_event(VkReturn, 0, KeyUp, IntPtr.Zero);
        if (!WaitFor(() => !IsWindowVisible(handle), TimeSpan.FromSeconds(20)))
        {
            throw new InvalidOperationException(
                $"the picker stayed open with '{ReadValue(edit)}' in its box; the controls " +
                $"it carries under id 1 are {string.Join(" ", IdOneShapes(picker))}; " +
                DescribeWindow(picker));
        }
    }

    /// <summary>
    /// Everything the dialog exposes under the default-button control id, with the
    /// Win32 class and the UIA control type, because the two do not agree here and the
    /// pair is what a later fix has to reason about.
    /// </summary>
    private static IEnumerable<string> IdOneShapes(AutomationElement dialog)
    {
        var hits = new List<string>();
        foreach (AutomationElement item in dialog.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.AutomationIdProperty, "1")))
        {
            hits.Add($"'{item.Current.Name}'[class '{item.Current.ClassName}'/" +
                     $"{item.Current.ControlType.ProgrammaticName
                         .Replace("ControlType.", "")}]en={item.Current.IsEnabled}");
        }
        return hits.Count == 0 ? new[] { "nothing" } : hits;
    }

    /// <summary>
    /// Walks File, then Open Recent, and returns the submenu element with its rows
    /// realized. A submenu is a popup window of its own that closes as soon as the window
    /// it came from is used for something else, so a check that wants a row has to walk to
    /// it again rather than hold on to one it read a moment ago - and the walk itself is
    /// retried, because the File menu can close between being opened and being searched,
    /// and a submenu cannot be reached at all once its parent is gone.
    /// </summary>
    private static AutomationElement OpenRecent(int processId, IntPtr mainHandle)
    {
        InvalidOperationException? last = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                ExpandMenu(processId, mainHandle, "menu.file");
                var recent = MenuRow(processId, EditorCommandCatalog.FileOpenRecent);
                Expand(recent);
                return recent;
            }
            catch (InvalidOperationException closed)
            {
                last = closed;
                Thread.Sleep(500);
            }
        }
        throw last ?? new InvalidOperationException("Open Recent could not be reached");
    }

    /// <summary>
    /// One row of the Open Recent submenu. The submenu is a popup inside a popup, so the
    /// same race that empties a top-level menu applies to it: the row is asked for a moment
    /// after the parent was told to open, and WPF has not realized it yet. The path is
    /// walked again instead of failing on the first empty read.
    /// </summary>
    private static AutomationElement RecentRow(int processId, IntPtr mainHandle, string id)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var submenu = OpenRecent(processId, mainHandle);
            var rows = FindByIds(processId, "menu." + id);
            if (rows.Count > 0)
            {
                return rows[0];
            }
            Reopen(submenu);
        }
        return MenuRow(processId, id);
    }

    /// <summary>Closes an item and opens it again, which is what realizes its rows.</summary>
    private static void Reopen(AutomationElement item)
    {
        if (!item.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern)
            || pattern is not ExpandCollapsePattern expand)
        {
            return;
        }
        try
        {
            expand.Collapse();
        }
        catch (ElementNotAvailableException)
        {
            return;
        }
        Thread.Sleep(250);
        try
        {
            expand.Expand();
        }
        catch (ElementNotAvailableException)
        {
        }
        Thread.Sleep(350);
    }

    /// <summary>
    /// Opens a top-level menu, whether or not the peer offers the pattern, and does not
    /// return until the menu really has rows. A WPF menu can report itself expanded and
    /// still show no popup: the expand is realized asynchronously, and a focus change in
    /// between can close the window before its items exist. Measured on this host, where a
    /// search made right after an expand sometimes found nothing at all. Reopening is what
    /// a person does when a menu will not stay open.
    /// </summary>
    private static void ExpandMenu(int processId, IntPtr mainHandle, string headerId,
                                   DateTime? hardStop = null)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (hardStop is { } stop && DateTime.UtcNow >= stop)
            {
                break;
            }
            var header = Only(FindByIds(processId, headerId), headerId);
            Expand(header);
            if (header.Current.BoundingRectangle.IsEmpty)
            {
                ClickControl(header, mainHandle);
            }
            if (header.FindAll(TreeScope.Descendants, new PropertyCondition(
                    AutomationElement.ControlTypeProperty, ControlType.MenuItem)).Count > 0)
            {
                return;
            }
            if (hardStop is { } halt
                && DateTime.UtcNow + TimeSpan.FromMilliseconds(400) >= halt)
            {
                // CR F1: no point backing off for a retry the deadline forbids.
                break;
            }
            Thread.Sleep(400);
        }
        throw new InvalidOperationException(
            $"{headerId} never showed a row, so its popup is not opening");
    }

    /// <summary>
    /// Opens an item that has children. A leaf row has no ExpandCollapse peer and is
    /// invoked instead, so this only takes the pattern when it is there.
    /// </summary>
    private static void Expand(AutomationElement item)
    {
        if (item.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern)
            && pattern is ExpandCollapsePattern expand)
        {
            if (expand.Current.ExpandCollapseState != ExpandCollapseState.Expanded)
            {
                expand.Expand();
            }
            Thread.Sleep(350);
            return;
        }
        throw new InvalidOperationException(
            $"'{item.Current.Name}' cannot be opened; the menu gives it no children to show");
    }

    private static void Collapse(int processId, string headerId)
    {
        var header = Only(FindByIds(processId, headerId), headerId);
        if (header.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern)
            && pattern is ExpandCollapsePattern expand
            && expand.Current.ExpandCollapseState != ExpandCollapseState.Collapsed)
        {
            expand.Collapse();
            Thread.Sleep(200);
        }
    }

    /// <summary>
    /// A recent row by the name the store gives it, which is the file name. The name is
    /// what a person reads, so it is what the click is chosen by here; the id is the
    /// command's, and every row of this submenu runs the same command.
    /// </summary>
    private static AutomationElement RecentRowByName(AutomationElement submenu, string name)
    {
        AutomationElement? row = null;
        WaitFor(() =>
        {
            row = submenu.FindAll(TreeScope.Descendants, new PropertyCondition(
                        AutomationElement.ControlTypeProperty, ControlType.MenuItem))
                .Cast<AutomationElement>()
                .FirstOrDefault(item => item.Current.Name == name);
            return row is not null;
        }, TimeSpan.FromSeconds(12));
        return row ?? throw new InvalidOperationException(
            $"Open Recent reads '{string.Join("/", RecentRows(submenu))}', which has no " +
            $"'{name}' row");
    }

    /// <summary>The status line the shell shows, or empty when it carries no text.</summary>
    private static string StatusText(int processId) =>
        FindByIds(processId, "shell.status").FirstOrDefault()?.Current.Name ?? string.Empty;

    /// <summary>
    /// The names of an open submenu's rows, separators aside. A zero-length read is never
    /// the app's truth: an empty store still shows its disabled empty-state row, so an
    /// empty list means the popup was closed between the expand and the read. The item is
    /// opened again until rows appear, then the read is believed.
    /// </summary>
    private static List<string> RecentRows(AutomationElement submenu)
    {
        var names = ReadRows(submenu);
        for (var attempt = 0; attempt < 3 && names.Count == 0; attempt++)
        {
            Reopen(submenu);
            names = ReadRows(submenu);
        }
        return names;
    }

    private static List<string> ReadRows(AutomationElement submenu)
    {
        if (submenu.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern)
            && pattern is ExpandCollapsePattern expand
            && expand.Current.ExpandCollapseState != ExpandCollapseState.Expanded)
        {
            expand.Expand();
            Thread.Sleep(350);
        }
        return submenu.FindAll(TreeScope.Descendants, new PropertyCondition(
                AutomationElement.ControlTypeProperty, ControlType.MenuItem))
            .Cast<AutomationElement>().Select(item => item.Current.Name).ToList();
    }

    /// <summary>
    /// Every element of the process carrying this automation id. A WPF submenu is
    /// hosted in its own popup window, so searching the frame alone misses it; each
    /// visible window of the process is a root, which is how the picker checks work.
    /// </summary>
    private static List<AutomationElement> FindByIds(int processId, string automationId)
    {
        var found = new List<AutomationElement>();
        var condition = new PropertyCondition(AutomationElement.AutomationIdProperty,
                                              automationId);
        foreach (var handle in VisibleWindows(processId))
        {
            try
            {
                found.AddRange(AutomationElement.FromHandle(handle)
                    .FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>());
            }
            catch (ElementNotAvailableException)
            {
            }
        }
        return found;
    }

    private static AutomationElement Only(List<AutomationElement> found, string what) =>
        found.Count > 0
            ? found[0]
            : throw new InvalidOperationException($"{what} is not in the window");

    /// <summary>
    /// A menu row by the id the builder stamps on it. The id, not the title, because
    /// a retitled row is still the same command, and because the check would otherwise
    /// pass while pointing at a row nobody wired. The brief wait is for the popup: a
    /// submenu is a window of its own, and its rows only exist once WPF has realized
    /// them, which is a moment after the parent row is asked to expand. hardStop
    /// (CR F1) caps that brief wait when the caller already runs on a deadline.
    /// </summary>
    private static AutomationElement MenuRow(int processId, string id, DateTime? hardStop = null)
    {
        var rows = new List<AutomationElement>();
        WaitFor(() =>
        {
            rows = FindByIds(processId, "menu." + id);
            return rows.Count > 0;
        }, TimeSpan.FromSeconds(10), hardStop);
        return Only(rows, $"the menu row for {id}");
    }

    /// <summary>
    /// Reads a File menu row's enabled state through a freshly opened popup, with
    /// OpenRecent's retry for a menu that closes between being opened and being
    /// searched. A WPF submenu realizes its rows only while the popup is open, and
    /// the popup comes down when the menu closes — so a reference kept from an
    /// earlier read cannot answer a later question (the running-batch polls in
    /// RunBatchCancel, the post-cancel poll). Each read walks the proven path
    /// again: expand, find, read, collapse, leaving no menu standing over the app
    /// between reads. hardStop (CR F1) is the deadline of the poll this read serves:
    /// without it the four retries — each with ExpandMenu's own retries and
    /// MenuRow's ten-second wait — could run some forty seconds inside a poll that
    /// promised fifteen. With it every nested wait is capped at the same instant,
    /// so one read overshoots the shared deadline by at most the in-flight expand
    /// and collapse sleeps, not by a full retry budget. When the deadline is already
    /// spent the read fails with the last real error rather than reporting a false
    /// enabled-state answer, and the surrounding poll ends on its own message.
    /// CR N5: a read that failed with the popup open used to leave the menu
    /// standing over the app for the next attempt; the failure path collapses it
    /// now (Collapse is state-aware and cannot close what the failure already lost).
    /// </summary>
    private static bool MenuRowEnabled(int processId, IntPtr mainHandle, string commandId,
                                       DateTime? hardStop = null)
    {
        InvalidOperationException? last = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0 && hardStop is { } stop && DateTime.UtcNow >= stop)
            {
                break;
            }
            try
            {
                ExpandMenu(processId, mainHandle, "menu.file", hardStop);
                var enabled = MenuRow(processId, commandId, hardStop).Current.IsEnabled;
                Collapse(processId, "menu.file");
                return enabled;
            }
            catch (InvalidOperationException closed)
            {
                last = closed;
                try
                {
                    Collapse(processId, "menu.file");
                }
                catch (InvalidOperationException)
                {
                }
                if (hardStop is { } halt
                    && DateTime.UtcNow + TimeSpan.FromMilliseconds(500) >= halt)
                {
                    break;
                }
                Thread.Sleep(500);
            }
        }
        throw last ?? new InvalidOperationException(
            $"the menu row for {commandId} could not be read");
    }

    /// <summary>
    /// Invokes a menu command row by its catalog id, after checking the row is
    /// enabled. The shell rework moved the old toolbar buttons (Open Project, Save
    /// Project, Batch Export…) into the File menu as rows stamped "menu." + the
    /// command id. A WPF submenu realizes its rows only when the popup opens —
    /// window 16 measured zero elements with the id while the File popup was
    /// closed — so the menu is expanded first with the same state-aware ExpandMenu
    /// the workspace checks use (it never re-toggles a menu that is already open),
    /// and MenuRow's wait then covers the moment between the expand and WPF
    /// realizing the popup. The enabled check is discovery robustness, not a new
    /// assertion: every command invoked here is one the caller's state is supposed
    /// to enable, and a disabled row would otherwise fail opaquely inside Invoke.
    /// Invoking a row runs its
    /// command and the popup closes with it, so a site that needs the command
    /// again calls this helper again; nothing downstream could reuse the row
    /// reference, and CR N1 made that explicit by returning void.
    /// </summary>
    private static void InvokeMenuCommand(int processId, IntPtr mainHandle,
                                          string commandId, string title)
    {
        ExpandMenu(processId, mainHandle, "menu.file");
        var row = MenuRow(processId, commandId);
        if (!row.Current.IsEnabled)
        {
            throw new InvalidOperationException(
                $"the \"{title}\" menu row ({commandId}) is disabled; the state at this " +
                "point is supposed to enable it");
        }
        Invoke(row);
    }

    /// <summary>
    /// Waits for the card the host raises over the stage and returns it, or null.
    /// Only the text element is asked for, so an information card that leaves on its
    /// own cannot be mistaken for a settled state.
    /// </summary>
    private static AutomationElement? WaitToast(int processId, TimeSpan patience)
    {
        AutomationElement? card = null;
        WaitFor(() =>
        {
            card = FindByIds(processId, "ToastCard").FirstOrDefault();
            return card is not null;
        }, patience);
        return card;
    }

    /// <summary>
    /// One chord to the window under test, sent the way the picker checks send one:
    /// synthetic keys reach the focused window, so it is raised first.
    /// </summary>
    private static void PressChord(IntPtr mainHandle, byte modifier, byte key)
    {
        SetForegroundWindow(mainHandle);
        Thread.Sleep(200);
        keybd_event(modifier, 0, 0, IntPtr.Zero);
        keybd_event(key, 0, 0, IntPtr.Zero);
        keybd_event(key, 0, KeyUp, IntPtr.Zero);
        keybd_event(modifier, 0, KeyUp, IntPtr.Zero);
        Thread.Sleep(250);
    }

    /// <summary>
    /// The rects one screenshot of this state needs. An open menu lives outside the
    /// window frame, so the frame is the window and whatever popups it has raised.
    /// </summary>
    private static Rect[] Frame(int processId, IntPtr mainHandle, Rect bounds)
    {
        var rects = new List<Rect> { bounds };
        foreach (var handle in VisibleWindows(processId))
        {
            if (handle == mainHandle)
            {
                continue;
            }
            try
            {
                var rect = AutomationElement.FromHandle(handle).Current.BoundingRectangle;
                if (!rect.IsEmpty)
                {
                    rects.Add(rect);
                }
            }
            catch (ElementNotAvailableException)
            {
            }
        }
        return rects.ToArray();
    }

    /// <summary>
    /// Writes a PNG of the named state when RETOUCHSTUDIO_UI_SHOTS names a folder, so
    /// the record of a slice is a picture of the running host rather than a sentence
    /// about one. Unset, it does nothing: the checks stay checks.
    /// </summary>
    private static void Shoot(string name, params Rect[] rects)
    {
        var folder = Environment.GetEnvironmentVariable("RETOUCHSTUDIO_UI_SHOTS");
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }
        Directory.CreateDirectory(folder);
        var bounds = new Rect(0, 0, GetSystemMetrics(SmCxScreen),
                              GetSystemMetrics(SmCyScreen));
        var area = Rect.Empty;
        foreach (var rect in rects)
        {
            if (!rect.IsEmpty)
            {
                area.Union(rect);
            }
        }
        if (area.IsEmpty)
        {
            return;
        }
        area.Intersect(bounds);
        var width = (int)Math.Round(area.Width);
        var height = (int)Math.Round(area.Height);
        if (width < 8 || height < 8)
        {
            throw new InvalidOperationException(
                $"the window {area} has nothing on screen to photograph");
        }
        using var bitmap = new System.Drawing.Bitmap(width, height);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen((int)area.X, (int)area.Y, 0, 0,
                                    new System.Drawing.Size(width, height),
                                    System.Drawing.CopyPixelOperation.SourceCopy);
        }
        var path = Path.Combine(folder, $"s1-{name}.png");
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine($"  shot s1-{name}.png ({width}x{height})");
    }

    /// <summary>
    /// Waits for the next failure the host raises, reads what it says, and clears it.
    /// A non-fatal failure is a card inside the window now, so the helper that used to
    /// answer only message boxes reads the toast host first and a box after; either way
    /// it returns the text the person saw. Returns null when neither appears.
    /// </summary>
    private static string? DismissMessageBox(int processId, IntPtr mainHandle,
                                             TimeSpan patience)
    {
        var deadline = DateTime.UtcNow + patience;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var card = AutomationElement.FromHandle(mainHandle)
                    .FindFirst(TreeScope.Descendants, new PropertyCondition(
                        AutomationElement.AutomationIdProperty, "ToastCard"));
                if (card is not null)
                {
                    var said = card.Current.Name;
                    var dismiss = AutomationElement.FromHandle(mainHandle)
                        .FindFirst(TreeScope.Descendants, new PropertyCondition(
                            AutomationElement.AutomationIdProperty, "ToastDismiss"));
                    if (dismiss is not null)
                    {
                        Invoke(dismiss);
                    }
                    return said;
                }
            }
            catch (ElementNotAvailableException)
            {
            }
            foreach (var handle in VisibleWindows(processId))
            {
                if (handle == mainHandle)
                {
                    continue;
                }
                try
                {
                    var box = AutomationElement.FromHandle(handle);
                    var ok = FindButton(box, "OK");
                    if (ok is null)
                    {
                        continue;
                    }
                    var text = DescribeWindow(box);
                    Invoke(ok);
                    return text;
                }
                catch (ElementNotAvailableException)
                {
                }
            }
            Thread.Sleep(250);
        }
        return null;
    }

    /// <summary>A button by name in any of the process's visible windows.</summary>
    private static AutomationElement? TryFindButton(int processId, string name)
    {
        foreach (var handle in VisibleWindows(processId))
        {
            try
            {
                var button = FindButton(AutomationElement.FromHandle(handle), name);
                if (button is not null)
                {
                    return button;
                }
            }
            catch (ElementNotAvailableException)
            {
            }
        }
        return null;
    }

    /// <summary>
    /// The Save dialog's replace question, unless the dialog has already
    /// closed, which means it committed without asking.
    /// </summary>
    private static AutomationElement? WaitForReplacePrompt(int processId, IntPtr dialog,
                                                           TimeSpan patience)
    {
        AutomationElement? found = null;
        WaitFor(() =>
        {
            if (!IsWindowVisible(dialog))
            {
                return true;
            }
            found = TryFindButton(processId, "Yes");
            return found is not null;
        }, patience);
        return found;
    }

    /// <summary>
    /// The next visible window that is a file dialog. A plain "new window" can
    /// be a transient shell popup with no controls, so the dialog is the one
    /// whose tree holds a File name box.
    /// </summary>
    private static IntPtr? WaitFileDialog(int processId, IntPtr except, TimeSpan patience)
    {
        var deadline = DateTime.UtcNow + patience;
        while (DateTime.UtcNow < deadline)
        {
            foreach (var handle in VisibleWindows(processId))
            {
                if (handle == except)
                {
                    continue;
                }
                try
                {
                    if (FindFileNameControl(AutomationElement.FromHandle(handle)) is not null)
                    {
                        return handle;
                    }
                }
                catch (ElementNotAvailableException)
                {
                }
            }
            Thread.Sleep(200);
        }
        return null;
    }

    /// <summary>
    /// Saves the edited photo as a project through its dialog, then proves the
    /// Undo button reaches the same history the headless checks measure.
    /// </summary>
    private static void RunProject(Process process, string app, string photo,
                                   string output, string recoveryDirectory)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException("the main window never appeared");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;

        // Fresh launch, empty state: the canvas pill first, the status card second
        // (both route to the same "Open Photo" dialog); the discovery is shared
        // through FreshOpenButton (CR N3) and each site keeps its own inline flow.
        var open = FreshOpenButton(window);
        Invoke(open);
        var openDialog = WaitWindow(process.Id, "Open Photo", TimeSpan.FromSeconds(90))
            ?? throw new InvalidOperationException("the Open dialog never appeared");
        SetFileName(openDialog, photo);
        PressDefaultButton(openDialog, "Open");
        var photoName = Path.GetFileName(photo);
        if (!WaitFor(() => window.Current.Name.Contains(photoName, StringComparison.Ordinal),
                     TimeSpan.FromSeconds(90)))
        {
            throw new InvalidOperationException(
                $"the photo did not open; the title is '{window.Current.Name}'");
        }
        Ok($"the photo opened: '{window.Current.Name}'");

        var slider = FindInspectorSlider(window, "Exposure")
            ?? throw new InvalidOperationException("the Exposure slider is missing");
        SetRange(slider, 40);
        if (!WaitFor(() => Math.Abs(SliderValue(slider) - 40) < 0.5, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException("the Exposure slider did not reach 40");
        }

        // File menu row now; the photo is open and the editor is idle. The row is
        // NOT kept referenced: invoking it opens this dialog, and the popup goes
        // down with the focus change, taking the row's UIA element with it. The
        // second save below therefore re-resolves the row through the menu (same
        // command, same flow) instead of re-invoking a stale reference.
        InvokeMenuCommand(process.Id, mainHandle, EditorCommandCatalog.FileSaveProject,
                          "Save Project");
        var dialogHandle = WaitNewWindow(process.Id, mainHandle, TimeSpan.FromSeconds(30))
            ?? throw new InvalidOperationException("the Save Project click opened no window");
        var saveDialog = AutomationElement.FromHandle(dialogHandle);
        var project = Path.ChangeExtension(output, ".retouch");
        // Tools/build-windows.ps1 passes a fixed file name, so the second run on
        // the same machine finds the previous run's project there. The common
        // dialog then answers with "…already exists. Do you want to replace it?"
        // and stays open, which reads as a hung save (measured on the second full
        // -RequireMsi chain), and the byte check below could be satisfied by the
        // older file. Removing it first keeps the mode hermetic and the written
        // bytes attributable to this run.
        if (File.Exists(project))
        {
            File.Delete(project);
        }
        var edit = SetFileName(saveDialog, project);
        if (!WaitFor(() => ReadValue(edit) == project, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"the file-name box holds '{ReadValue(edit)}' instead of '{project}'");
        }
        CommitFileName(edit);
        if (!WaitFor(() => !IsWindowVisible(dialogHandle), TimeSpan.FromSeconds(30)))
        {
            PressDefaultButton(saveDialog, "Save", "Open");
            if (!WaitFor(() => !IsWindowVisible(dialogHandle), TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException(
                    "the Save Project dialog stayed open; " + DescribeWindow(saveDialog));
            }
        }
        if (!WaitFor(() => File.Exists(project) && new FileInfo(project).Length > 0,
                     TimeSpan.FromSeconds(60)))
        {
            throw new InvalidOperationException(
                "Save Project wrote no file; the status says " + DescribeTexts(window));
        }
        Ok($"Save Project wrote {new FileInfo(project).Length} bytes through its dialog");

        if (!WaitFor(() => !window.Current.Name.Contains('•'), TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"the title still shows unsaved changes: '{window.Current.Name}'");
        }
        Ok("the saved title shows no unsaved marker");

        var undo = FindButton(window, "Undo")
            ?? throw new InvalidOperationException("the Undo button is missing");
        Invoke(undo);
        if (!WaitFor(() => Math.Abs(SliderValue(slider)) < 0.5, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"Undo left Exposure at {SliderValue(slider)}");
        }
        Ok("Undo returned Exposure to 0 through the UI");

        var redo = FindButton(window, "Redo")
            ?? throw new InvalidOperationException("the Redo button is missing");
        Invoke(redo);
        if (!WaitFor(() => Math.Abs(SliderValue(slider) - 40) < 0.5, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"Redo left Exposure at {SliderValue(slider)}");
        }
        Ok("Redo reapplied Exposure 40 through the UI");

        // The project path is known now, so this save writes without a dialog. The
        // row is re-resolved through the menu: the reference kept from the first
        // save died with that save's popup.
        InvokeMenuCommand(process.Id, mainHandle, EditorCommandCatalog.FileSaveProject,
                          "Save Project");
        if (!WaitFor(() => !window.Current.Name.Contains('•'), TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"the second save left unsaved changes: '{window.Current.Name}'");
        }
        Ok("the second Save Project wrote through the existing path");

        var close = (WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern);
        close.Close();
        if (!process.WaitForExit(30_000))
        {
            DismissClosePrompt(process.Id);
            if (!process.WaitForExit(15_000))
            {
                throw new InvalidOperationException("the app did not close");
            }
        }
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"the app exited with {process.ExitCode}");
        }
        Ok("the app closed cleanly after the project checks");

        // A fresh process must reopen the saved file with its edit intact.
        var start = new ProcessStartInfo(app)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(app)!,
        };
        start.Environment["RETOUCHSTUDIO_NO_DIALOG"] = "1";
        start.Environment["RETOUCHSTUDIO_RECOVERY"] = recoveryDirectory;
        using var reopened = Process.Start(start)
            ?? throw new InvalidOperationException("the app did not restart");
        var second = WaitWindow(reopened.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException("the second window never appeared");
        var secondHandle = (IntPtr)second.Current.NativeWindowHandle;

        // File menu row in the restarted process; fresh launch, idle editor. The
        // handle is this process's own main window.
        InvokeMenuCommand(reopened.Id, secondHandle, EditorCommandCatalog.FileOpenProject,
                          "Open Project…");
        var reopenHandle = WaitNewWindow(reopened.Id, secondHandle, TimeSpan.FromSeconds(30))
            ?? throw new InvalidOperationException("the Open Project click opened no window");
        var reopenDialog = AutomationElement.FromHandle(reopenHandle);
        var reopenEdit = SetFileName(reopenDialog, project);
        if (!WaitFor(() => ReadValue(reopenEdit) == project, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"the file-name box holds '{ReadValue(reopenEdit)}' instead of '{project}'");
        }
        CommitFileName(reopenEdit);
        if (!WaitFor(() => !IsWindowVisible(reopenHandle), TimeSpan.FromSeconds(30)))
        {
            PressDefaultButton(reopenDialog, "Open");
            if (!WaitFor(() => !IsWindowVisible(reopenHandle), TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException(
                    "the Open Project dialog stayed open; " + DescribeWindow(reopenDialog));
            }
        }
        if (!WaitFor(() => second.Current.Name.Contains(photoName, StringComparison.Ordinal),
                     TimeSpan.FromSeconds(90)))
        {
            throw new InvalidOperationException(
                $"the saved project did not reopen; the title is '{second.Current.Name}'; " +
                $"the windows are {DescribeAppWindows(reopened.Id)}");
        }
        Ok($"the saved project reopened: '{second.Current.Name}'");

        var reopenedSlider = FindInspectorSlider(second, "Exposure")
            ?? throw new InvalidOperationException("the Exposure slider is missing after reopening");
        if (!WaitFor(() => Math.Abs(SliderValue(reopenedSlider) - 40) < 0.5,
                     TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"the reopened Exposure is {SliderValue(reopenedSlider)}, not 40");
        }
        Ok("the reopened project kept Exposure at 40");

        var closeAgain = (WindowPattern)second.GetCurrentPattern(WindowPattern.Pattern);
        closeAgain.Close();
        if (!reopened.WaitForExit(30_000))
        {
            DismissClosePrompt(reopened.Id);
            if (!reopened.WaitForExit(15_000))
            {
                throw new InvalidOperationException("the restarted app did not close");
            }
        }
        if (reopened.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"the restarted app exited with {reopened.ExitCode}");
        }
        Ok("the restarted app closed cleanly");
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// Runs a batch of one photo from the UI: the photo picker, the folder
    /// picker, and the written file decoded back. The selection is one photo
    /// because a multi-select tick is a pointer gesture UIA does not model.
    /// </summary>
    private static void RunBatch(Process process, string photo, string output)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException("the main window never appeared");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;

        // Fresh launch, empty state: the canvas pill first, the status card second
        // (both route to the same "Open Photo" dialog); the discovery is shared
        // through FreshOpenButton (CR N3) and each site keeps its own inline flow.
        var open = FreshOpenButton(window);
        Invoke(open);
        var openDialog = WaitWindow(process.Id, "Open Photo", TimeSpan.FromSeconds(90))
            ?? throw new InvalidOperationException("the Open dialog never appeared");
        SetFileName(openDialog, photo);
        PressDefaultButton(openDialog, "Open");
        var photoName = Path.GetFileName(photo);
        if (!WaitFor(() => window.Current.Name.Contains(photoName, StringComparison.Ordinal),
                     TimeSpan.FromSeconds(90)))
        {
            throw new InvalidOperationException(
                $"the photo did not open; the title is '{window.Current.Name}'");
        }

        var folder = Path.Combine(
            Path.GetDirectoryName(output)!, "retouchstudio-ui-batch");
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
        Directory.CreateDirectory(folder);

        // File menu row now; the photo is open and the editor is idle, which is what
        // the row's HasDocument|IsIdle requirement asks for.
        InvokeMenuCommand(process.Id, mainHandle, EditorCommandCatalog.FileBatchExport,
                          "Batch Export…");
        var photosHandle = WaitFileDialog(process.Id, mainHandle, TimeSpan.FromSeconds(30))
            ?? throw new InvalidOperationException("the Batch Export click opened no dialog");
        var photosDialog = AutomationElement.FromHandle(photosHandle);
        var photosEdit = SetFileName(photosDialog, photo);
        if (!WaitFor(() => ReadValue(photosEdit) == photo, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"the photo box holds '{ReadValue(photosEdit)}' instead of '{photo}'");
        }
        CommitFileName(photosEdit);
        if (!WaitFor(() => !IsWindowVisible(photosHandle), TimeSpan.FromSeconds(30)))
        {
            PressDefaultButton(photosDialog, "Open");
            if (!WaitFor(() => !IsWindowVisible(photosHandle), TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException(
                    "the photo picker stayed open; " + DescribeWindow(photosDialog));
            }
        }
        Ok("the batch photo picker took the photo");

        var folderHandle = WaitNewWindow(process.Id, mainHandle, TimeSpan.FromSeconds(30))
            ?? throw new InvalidOperationException("the folder picker never appeared");
        var folderDialog = AutomationElement.FromHandle(folderHandle);
        var folderEdit = FindFolderEdit(folderDialog);
        if (folderEdit is null || !TypeInto(folderEdit, folder))
        {
            throw new InvalidOperationException(
                "the folder picker has no Folder box: " + DescribeEditors(folderDialog));
        }
        if (!WaitFor(() => ReadValue(folderEdit) == folder, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                $"the Folder box holds '{ReadValue(folderEdit)}' instead of '{folder}'");
        }
        CommitFileName(folderEdit);
        if (!WaitFor(() => !IsWindowVisible(folderHandle), TimeSpan.FromSeconds(30)))
        {
            var select = FindDefaultButton(folderDialog)
                ?? FindButton(folderDialog, "Select Folder")
                ?? throw new InvalidOperationException(
                    "the folder picker has no Select Folder button: " +
                    DescribeWindow(folderDialog));
            PressButton(select);
            if (!WaitFor(() => !IsWindowVisible(folderHandle), TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException(
                    "the folder picker stayed open; " + DescribeWindow(folderDialog));
            }
        }
        Ok($"the folder picker took '{folder}'");

        var written = Path.Combine(
            folder, Path.GetFileNameWithoutExtension(photo) + "-retouched.jpg");
        if (!WaitFor(() => File.Exists(written) && new FileInfo(written).Length > 1024,
                     TimeSpan.FromMinutes(2)))
        {
            throw new InvalidOperationException(
                "the batch wrote no file; the status says " + DescribeTexts(window) +
                "; the folder holds " + RecentFiles(folder));
        }
        var codec = new WindowsImageCodec();
        var source = codec.ReadSizeAsync(photo).GetAwaiter().GetResult();
        var decoded = codec.ReadSizeAsync(written).GetAwaiter().GetResult();
        if (decoded.Width != source.Width || decoded.Height != source.Height)
        {
            throw new InvalidOperationException(
                $"the batch photo is {decoded.Width}x{decoded.Height}, the source is " +
                $"{source.Width}x{source.Height}");
        }
        Ok($"the batch wrote and decoded {new FileInfo(written).Length} bytes at " +
           $"{decoded.Width}x{decoded.Height}");

        var close = (WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern);
        close.Close();
        if (!process.WaitForExit(30_000))
        {
            DismissClosePrompt(process.Id);
            if (!process.WaitForExit(15_000))
            {
                throw new InvalidOperationException("the app did not close");
            }
        }
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"the app exited with {process.ExitCode}");
        }
        Ok("the app closed cleanly after the batch");
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    private static void Run(Process process, string photo, string output)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException(
                "the app window never appeared for UI Automation");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;
        Ok("the app opened a window UIA can see");

        OpenPhoto(window, process, photo);

        var slider = FindInspectorSlider(window, "Exposure")
            ?? throw new InvalidOperationException("the Exposure slider is missing");
        SetRange(slider, 40);
        var moved = WaitFor(
            () => slider.TryGetCurrentPattern(RangeValuePattern.Pattern, out var pattern)
                  && pattern is RangeValuePattern range
                  && Math.Abs(range.Current.Value - 40) < 0.5,
            TimeSpan.FromSeconds(10));
        if (!moved)
        {
            throw new InvalidOperationException("the Exposure slider did not take the value");
        }
        Ok("the Exposure slider moved through UIA");

        // Every other global slider must be wired the same way; a missing one
        // here is a dead control, not a rendering difference.
        foreach (var (name, value) in new[]
                 {
                     ("Contrast", 12.0), ("Blacks", -8.0), ("Whites", 6.0),
                     ("Saturation", 14.0), ("Vibrance", 10.0), ("Warmth", -6.0),
                     ("Clarity", 18.0), ("Vignette", 20.0),
                 })
        {
            var control = FindInspectorSlider(window, name)
                ?? throw new InvalidOperationException($"the {name} slider is missing");
            SetRange(control, value);
            if (!WaitFor(() => Math.Abs(SliderValue(control) - value) < 0.5,
                         TimeSpan.FromSeconds(10)))
            {
                throw new InvalidOperationException(
                    $"the {name} slider holds {SliderValue(control)} instead of {value}");
            }
        }
        Ok("the other eight global sliders moved through UIA");

        // The zoom dock proves a second kind of wiring: a button whose effect
        // is a text readout, not a value the harness sets itself.
        var zoomIn = FindButton(window, "Zoom in")
            ?? throw new InvalidOperationException("the Zoom in button is missing");
        Invoke(zoomIn);
        var zoomed = WaitFor(() => FindText(window, "150%") is not null,
                             TimeSpan.FromSeconds(10));
        if (!zoomed)
        {
            throw new InvalidOperationException("the zoom readout never reached 150%");
        }
        Ok("the zoom control reached 150% through UIA");
        var fit = FindButton(window, "Fit to window")
            ?? throw new InvalidOperationException("the Fit button is missing");
        Invoke(fit);

        var photoSize = PhotoSize(photo);
        var written = ExportTo(window, process, mainHandle, output);
        if (written.Width != photoSize.Width || written.Height != photoSize.Height)
        {
            throw new InvalidOperationException(
                $"the export is {written.Width}x{written.Height}, the photo is " +
                $"{photoSize.Width}x{photoSize.Height}");
        }
        Ok($"the exported file decodes at the photo's {written.Width}x{written.Height}");

        // The slider edit is still unsaved; undo it so Closing has nothing to
        // ask about, then close like a person would.
        var undo = FindButton(window, "Undo");
        if (undo is not null)
        {
            Invoke(undo);
        }
        var close = (WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern);
        close.Close();
        if (!process.WaitForExit(30_000))
        {
            DismissClosePrompt(process.Id);
            if (!process.WaitForExit(15_000))
            {
                throw new InvalidOperationException("the app did not close");
            }
        }
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"the app exited with {process.ExitCode}");
        }
        Ok("the app closed cleanly");
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// The crop path proves a pointer gesture, which no UIA pattern can
    /// express: the bottom-right handle is dragged with injected mouse input,
    /// the size badge is read before and after, and the applied crop is
    /// exported. The written frame must equal the badge, so the drag reached
    /// the same crop maths the headless checks cover.
    /// </summary>
    private static void RunCrop(Process process, string photo, string output)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException(
                "the app window never appeared for UI Automation");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;
        Ok("the app opened a window UIA can see");
        OpenPhoto(window, process, photo);

        // The chip's Content is "Custom…" but its explicit AutomationProperties.Name
        // (MainWindow.xaml, crop chip) overrides the UIA name; FindButton matches Name.
        // The chip lives inside the "Crop & Orientation" accordion, and a shut
        // RsAccordion keeps its body Visibility="Collapsed" (Themes/Shell.xaml), so
        // the chip is not in the UIA tree until the header is expanded — the same
        // realization the tone sliders needed, and exactly what CI run 49880914298
        // measured here: the pre-open lookup failed on the reworked shell. Try the
        // direct walk first, so a section that is already open behaves exactly as
        // before; otherwise open the section and poll for realization rather than
        // sleep a fixed time (FindInspectorSlider's proven shape).
        var custom = FindButton(window, "Enter a custom crop ratio");
        if (custom is null)
        {
            OpenInspectorSection(window, RetouchStudio.Core.Design.InspectorCatalog.CropSection,
                                 "Crop & Orientation");
            AutomationElement? realizedChip = null;
            WaitFor(() =>
            {
                realizedChip = FindButton(window, "Enter a custom crop ratio");
                return realizedChip is not null;
            }, TimeSpan.FromSeconds(30));
            custom = realizedChip;
        }
        if (custom is null)
        {
            throw new InvalidOperationException(
                "the custom crop ratio button is missing " +
                "(Name 'Enter a custom crop ratio', Content 'Custom…', no AutomationId) " +
                "even with the Crop & Orientation section expanded");
        }
        Invoke(custom);
        var handles = WaitForHandles(window, "Crop corner handle", 4, TimeSpan.FromSeconds(15));
        if (handles is null)
        {
            throw new InvalidOperationException(
                "the crop overlay showed fewer than four handles; the texts are " +
                DescribeTexts(window));
        }
        Ok("the crop overlay opened with four corner handles");

        var before = CropBadgeSize(window)
            ?? throw new InvalidOperationException(
                $"the crop badge shows no size; the texts are {DescribeTexts(window)}");

        // The runner's virtual desktop can be smaller than the window. A handle
        // past the screen edge cannot be clicked — the injected pointer clamps
        // to the last pixel — so the window is moved fully onto the screen and
        // only a corner the screen shows is used.
        var windowRect = FitWindowToScreen(window);
        var rect = WaitForUsableCorner(window, windowRect, TimeSpan.FromSeconds(10))
            ?? throw new InvalidOperationException(
                "no crop corner handle can be reached by the pointer");
        // Pull the corner towards the photo's centre: right/bottom corners move
        // left and up, left/top corners move right and down.
        var dx = rect.X + rect.Width / 2 < windowRect.X + windowRect.Width / 2 ? 70 : -70;
        var dy = rect.Y + rect.Height / 2 < windowRect.Y + windowRect.Height / 2 ? 45 : -45;
        Console.WriteLine($"  dragging handle at {rect} by {dx},{dy}");

        var foreground = SetForegroundWindow(mainHandle);
        Thread.Sleep(300);
        Console.WriteLine($"  set foreground: {foreground}; " +
                          $"active window is the app: {GetForegroundWindow() == mainHandle}");
        var resized = DragHandle(window, rect, dx, dy, before);
        if (!resized)
        {
            // A first click can be what gives the window real input focus on an
            // unattended desktop; the drag is then repeated once.
            Console.WriteLine("  the first drag changed nothing; retrying after a focus click");
            SetForegroundWindow(mainHandle);
            Thread.Sleep(500);
            resized = DragHandle(window, rect, dx, dy, before);
        }
        var after = CropBadgeSize(window);
        if (!resized || after is not { } cropped)
        {
            GetCursorPos(out var cursor);
            var under = WindowFromPoint(cursor);
            throw new InvalidOperationException(
                $"the drag left the badge at {before.Width}×{before.Height}; " +
                $"cursor {cursor.X},{cursor.Y}, window under it {under}, app {mainHandle}, " +
                $"active {GetForegroundWindow()}");
        }
        if (cropped.Width >= before.Width || cropped.Height >= before.Height)
        {
            throw new InvalidOperationException(
                $"the drag grew the crop from {before.Width}×{before.Height} to " +
                $"{cropped.Width}×{cropped.Height}");
        }
        Ok($"dragging the corner shrank the crop from {before.Width}×{before.Height} " +
           $"to {cropped.Width}×{cropped.Height}");

        var apply = FindButton(window, "Apply crop")
            ?? throw new InvalidOperationException("the Apply crop button is missing");
        Invoke(apply);
        // The "Custom" caption is the CropLabel inside the same accordion body the
        // chip lived in, so it is only in the tree while the section is open. The
        // crop flow selects no different tool, and ShellState re-focuses sections
        // only on SelectedTool changes, so the section is still open here; this
        // idempotent re-open (the helper presses only a header that is not
        // Expanded) is a harness-side guarantee, not a relaxation — the assertion
        // below still requires the caption to appear.
        OpenInspectorSection(window, RetouchStudio.Core.Design.InspectorCatalog.CropSection,
                             "Crop & Orientation");
        if (!WaitFor(() => FindText(window, "Custom") is not null, TimeSpan.FromSeconds(10)))
        {
            throw new InvalidOperationException(
                "the crop label never named the drawn frame; the texts are " +
                DescribeTexts(window));
        }
        Ok("Apply crop committed the drawn frame");

        var written = ExportTo(window, process, mainHandle, output);
        if (written.Width != cropped.Width || written.Height != cropped.Height)
        {
            throw new InvalidOperationException(
                $"the export is {written.Width}x{written.Height}, the badge said " +
                $"{cropped.Width}×{cropped.Height}");
        }
        Ok($"the exported crop is the badge's {written.Width}x{written.Height}");

        var undo = FindButton(window, "Undo");
        if (undo is not null)
        {
            Invoke(undo);
        }
        CloseCleanly(window, process);
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// The before/after split is another pointer-only control: its Thumb has no
    /// UIA pattern that moves it, so the divider is dragged with injected mouse
    /// input and the only observable evidence is the Thumb's own screen
    /// rectangle. The split starts at a fixed fraction and must come back when
    /// the drag is reversed.
    /// </summary>
    private static void RunCompare(Process process, string photo)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException(
                "the app window never appeared for UI Automation");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;
        Ok("the app opened a window UIA can see");
        OpenPhoto(window, process, photo);
        FitWindowToScreen(window);

        var compare = FindButton(window, "Compare before and after")
            ?? throw new InvalidOperationException("the Compare toggle is missing");
        bool IsOn() =>
            compare.TryGetCurrentPattern(TogglePattern.Pattern, out var pattern)
            && pattern is TogglePattern toggle
            && toggle.Current.ToggleState == ToggleState.On;
        ClickControl(compare, mainHandle);
        var turnedOn = WaitFor(IsOn, TimeSpan.FromSeconds(8));
        if (!turnedOn)
        {
            Console.WriteLine("  the first click left Compare off; clicking again");
            ClickControl(compare, mainHandle);
            turnedOn = WaitFor(IsOn, TimeSpan.FromSeconds(8));
        }
        if (!turnedOn)
        {
            throw new InvalidOperationException(
                $"the Compare toggle reads {ToggleStateText(compare)} after a click at " +
                $"{compare.Current.BoundingRectangle}");
        }
        Ok("Compare turned on through a real click");

        var handles = WaitForHandles(window, "Compare split", 1, TimeSpan.FromSeconds(15));
        if (handles is null || handles[0].Current.BoundingRectangle.IsEmpty)
        {
            throw new InvalidOperationException(
                $"the compare divider did not appear; the toggle reads {ToggleStateText(compare)}; " +
                $"the thumbs are {DescribeThumbs(window)}; the texts are " + DescribeTexts(window));
        }
        var thumb = handles[0];
        var start = thumb.Current.BoundingRectangle;
        Console.WriteLine($"  compare divider at {start}");

        var foreground = SetForegroundWindow(mainHandle);
        Thread.Sleep(300);
        Console.WriteLine($"  set foreground: {foreground}; " +
                          $"active window is the app: {GetForegroundWindow() == mainHandle}");
        Drag(start.X + start.Width / 2, start.Y + start.Height / 2, dx: 80, dy: 0, steps: 20);
        var movedRight = WaitFor(
            () => thumb.Current.BoundingRectangle.X >= start.X + 50,
            TimeSpan.FromSeconds(10));
        if (!movedRight)
        {
            throw new InvalidOperationException(
                $"the divider stayed at {thumb.Current.BoundingRectangle.X}, " +
                $"it started at {start.X}");
        }
        var shifted = thumb.Current.BoundingRectangle;
        Ok($"dragging the divider moved it {shifted.X - start.X:0}px right");

        Drag(shifted.X + shifted.Width / 2, shifted.Y + shifted.Height / 2,
             dx: -80, dy: 0, steps: 20);
        var returned = WaitFor(
            () => Math.Abs(thumb.Current.BoundingRectangle.X - start.X) <= 6,
            TimeSpan.FromSeconds(10));
        if (!returned)
        {
            throw new InvalidOperationException(
                $"the divider did not return: {thumb.Current.BoundingRectangle.X} " +
                $"against a start of {start.X}");
        }
        Ok("dragging it back returned the divider to its start");

        ClickControl(compare, mainHandle);
        var disappeared = WaitFor(() => HandleCount(window, "Compare split") == 0,
                                  TimeSpan.FromSeconds(10));
        if (!disappeared)
        {
            throw new InvalidOperationException(
                "the divider stayed after Compare was turned off");
        }
        Ok("turning Compare off removed the divider");

        CloseCleanly(window, process);
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// Zoom and pan are canvas gestures with no automation pattern behind them:
    /// the dock's label is the only text, and a pan moves pixels nobody exposes
    /// to UIA. The label is read for zoom state, and a sampled screen hash
    /// proves the photo moved and that Fit restored the opening view.
    /// </summary>
    private static void RunZoomPan(Process process, string photo)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException(
                "the app window never appeared for UI Automation");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;
        Ok("the app opened a window UIA can see");
        OpenPhoto(window, process, photo);
        var windowRect = FitWindowToScreen(window);

        var zoomIn = FindButton(window, "Zoom in")
            ?? throw new InvalidOperationException("the Zoom in button is missing");
        var zoomOut = FindButton(window, "Zoom out")
            ?? throw new InvalidOperationException("the Zoom out button is missing");
        var fit = FindButton(window, "Fit to window")
            ?? throw new InvalidOperationException("the Fit to window button is missing");

        var label = ZoomLabel(window, zoomOut, zoomIn);
        if (label != "Fit")
        {
            throw new InvalidOperationException(
                $"a freshly opened photo is labelled '{label}', not Fit");
        }
        if (zoomOut.Current.IsEnabled || fit.Current.IsEnabled)
        {
            throw new InvalidOperationException(
                "Zoom out and Fit are enabled while the photo is fitted");
        }
        Ok("the photo opens fitted, with Zoom out and Fit disabled");

        // The pointer rests in the canvas margin between captures so a hover
        // highlight cannot be mistaken for the gesture's own effect.
        var neutral = new Point(windowRect.X + 20, windowRect.Y + windowRect.Height / 2);
        var fittedShot = StableSamples(windowRect, neutral);

        ClickControl(zoomIn, mainHandle);
        var zoomed = WaitFor(() => ZoomLabel(window, zoomOut, zoomIn) != "Fit", TimeSpan.FromSeconds(8));
        if (!zoomed)
        {
            throw new InvalidOperationException(
                $"Zoom in left the dock at '{ZoomLabel(window, zoomOut, zoomIn)}'");
        }
        label = ZoomLabel(window, zoomOut, zoomIn);
        if (label != "150%")
        {
            throw new InvalidOperationException(
                $"one Zoom in step reads '{label}', expected 150%");
        }
        if (!zoomOut.Current.IsEnabled || !fit.Current.IsEnabled)
        {
            throw new InvalidOperationException(
                "Zoom out and Fit are still disabled on a zoomed photo");
        }
        Ok($"Zoom in took the dock to {label} and enabled Zoom out and Fit");

        var zoomedShot = StableSamples(windowRect, neutral);
        if (Difference(zoomedShot, fittedShot) < 0.05)
        {
            throw new InvalidOperationException(
                "the photo looks identical after zooming in; the canvas did not change");
        }

        // Portrait photos have a wider canvas than the fitted photo, so the
        // vertical axis is the one with room to pan when zoomed.
        var canvasWidth = windowRect.Width - 336;
        var startX = windowRect.X + canvasWidth / 2;
        var startY = windowRect.Y + (windowRect.Height - 40) / 2;
        Console.WriteLine($"  dragging the zoomed photo at {startX:0},{startY:0}");
        Drag(startX, startY, dx: 0, dy: 70, steps: 20);
        var pannedShot = StableSamples(windowRect, neutral);
        if (Difference(pannedShot, zoomedShot) < 0.01)
        {
            throw new InvalidOperationException(
                "dragging the zoomed photo changed no pixel; the pan never reached the canvas");
        }
        if (ZoomLabel(window, zoomOut, zoomIn) != label)
        {
            throw new InvalidOperationException(
                $"the pan changed the zoom from {label} to {ZoomLabel(window, zoomOut, zoomIn)}");
        }
        Ok("dragging the zoomed photo panned it without changing the zoom");

        ClickControl(fit, mainHandle);
        var refitted = WaitFor(() => ZoomLabel(window, zoomOut, zoomIn) == "Fit", TimeSpan.FromSeconds(8));
        if (!refitted)
        {
            throw new InvalidOperationException(
                $"Fit left the dock at '{ZoomLabel(window, zoomOut, zoomIn)}'");
        }
        if (zoomOut.Current.IsEnabled || fit.Current.IsEnabled)
        {
            throw new InvalidOperationException(
                "Zoom out and Fit stay enabled after Fit");
        }
        var refitShot = StableSamples(windowRect, neutral);
        // A focus mark or antialiased edge may move a few pixels; the photo
        // and the dock must be back to what they were, which is all of it.
        if (Difference(refitShot, fittedShot) > 0.002)
        {
            throw new InvalidOperationException(
                $"Fit left {Difference(refitShot, fittedShot):P1} of the canvas changed");
        }
        Ok("Fit restored the exact view the photo opened with");

        CloseCleanly(window, process);
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// Drop-to-open is an OLE operation no UIA pattern can express. The drag
    /// source is a real WPF drag: a helper STA thread shows a small window at
    /// the press point, the test presses inside it, and the window's own
    /// pressed-button move starts DragDrop.DoDragDrop, so OLE's source owns a
    /// capture that began on a genuine click. The moves then carry the pointer
    /// into PreviewHost and the release drops the photo there; the opened title
    /// plus the exported file prove the drop reached the same open path the
    /// dialogs use.
    /// </summary>
    private static void RunDrop(Process process, string photo, string output)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException(
                "the app window never appeared for UI Automation");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;
        Ok("the app opened a window UIA can see");
        // The launcher passed no photo, so a title with the photo's name after
        // the drop can only come from the drop.
        if (window.Current.Name != "Retouch Studio")
        {
            throw new InvalidOperationException(
                $"the app did not start as an empty editor; the title is " +
                $"'{window.Current.Name}'");
        }

        var windowRect = FitWindowToScreen(window);
        // A drop lands on whichever window owns the destination pixel, and a
        // developer desktop has windows over the canvas where an empty CI runner
        // has none. The harness cannot settle that from outside: SetForegroundWindow
        // and SetWindowPos(app, HWND_TOPMOST) aimed at the app's handle from this
        // process both reported success while the app's topmost bit stayed clear and
        // the canvas point stayed owned by another pid (measured on 10.0.26300.0),
        // and an always-on-top app window would cover the desktop the later modes
        // read. Asking the app's own UIA provider for the focus is the route that
        // works: with another process's full-screen window over the canvas the point
        // went from foreign to the app's with the window rect unchanged, so the
        // canvas centre computed below still describes the same control.
        try
        {
            window.SetFocus();
        }
        catch (Exception notFocusable)
        {
            // The canvas check before the drag names this instead of letting the
            // failure surface as an unrelated "the app rejected the photo".
            Console.WriteLine($"  the app's window refused the focus request: " +
                              $"{notFocusable.GetType().Name}");
        }
        Thread.Sleep(300);

        // PreviewHost is the canvas column left of the 336-pixel accordion and
        // below the top bar. It is a bare Grid with no automation peer, so its
        // centre is found from the window rectangle, not from the tree.
        var target = new Point(
            windowRect.X + Math.Max(40, (windowRect.Width - 336) / 2),
            windowRect.Y + windowRect.Height / 2);
        var start = new Point(target.X - 80, target.Y);
        var screen = new Rect(0, 0, GetSystemMetrics(SmCxScreen),
                              GetSystemMetrics(SmCyScreen));
        if (!screen.Contains(start) || !screen.Contains(target))
        {
            throw new InvalidOperationException(
                $"the canvas at {target} is off the screen {screen}");
        }
        // The device coordinate the release must land on, fixed here so the same
        // point can be checked before the button goes down and after the pointer
        // arrives.
        var arrival = new NativePoint
        {
            X = (int)Math.Round(target.X),
            Y = (int)Math.Round(target.Y),
        };

        // Not disposed: a failing check can leave the helper waiting on one of
        // them, and ManualResetEventSlim only allocates a handle when a wait
        // handle is explicitly requested.
        var helperReady = new ManualResetEventSlim(false);
        var dragReturned = new ManualResetEventSlim(false);
        Application? helperApp = null;
        var helperHandle = IntPtr.Zero;
        string? helperFailure = null;
        string? dragFailure = null;
        var dragStarted = new int[1];
        var pressedMoves = new int[1];
        var dragEffect = DragDropEffects.None;

        void ShutHelperDown()
        {
            // BeginInvokeShutdown is the only shutdown member that is safe
            // from another thread. It throws once the dispatcher has begun
            // shutting down, which the check and the catch both cover.
            var dispatcher = helperApp?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted
                || dispatcher.HasShutdownFinished)
            {
                return;
            }
            try
            {
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            }
            catch (InvalidOperationException)
            {
            }
        }

        var helper = new Thread(() =>
        {
            Application? app = null;
            try
            {
                app = new Application
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown,
                };
                helperApp = app;
                var source = new Window
                {
                    Width = 24,
                    Height = 24,
                    SizeToContent = SizeToContent.Manual,
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    Topmost = true,
                    ShowInTaskbar = false,
                    Background = System.Windows.Media.Brushes.White,
                };
                source.PreviewMouseLeftButtonDown += (_, down) =>
                {
                    // The drag only exists if the press reached this window;
                    // capturing keeps the button state flowing to it while the
                    // pointer leaves.
                    var captured = source.CaptureMouse();
                    Console.WriteLine(
                        $"  drop helper: button down at {down.GetPosition(source)}; " +
                        $"mouse captured: {captured}");
                };
                source.PreviewMouseMove += (_, move) =>
                {
                    if (move.LeftButton != MouseButtonState.Pressed)
                    {
                        return;
                    }
                    Interlocked.Increment(ref pressedMoves[0]);
                    if (Interlocked.Exchange(ref dragStarted[0], 1) != 0)
                    {
                        return;
                    }
                    // The canonical WPF drag: the window is the source, the
                    // photo travels as CF_HDROP, and WPF's own drag loop ends
                    // the drag on the button release.
                    Console.WriteLine("  drop helper: a pressed-button move arrived; " +
                                      "DoDragDrop starts");
                    try
                    {
                        var data = new DataObject(
                            DataFormats.FileDrop, new[] { photo });
                        dragEffect = DragDrop.DoDragDrop(
                            source, data, DragDropEffects.Copy);
                        Console.WriteLine(
                            $"  drop helper: DoDragDrop returned {dragEffect}; " +
                            "the drag ended on the button-up");
                    }
                    catch (Exception error)
                    {
                        dragFailure = $"{error.GetType().Name}: {error.Message}";
                    }
                    finally
                    {
                        source.ReleaseMouseCapture();
                        dragReturned.Set();
                    }
                };
                source.Show();
                // Window.Left/Top are DIPs and the press point is a device
                // coordinate; the window's own DPI converts between them, so
                // the helper really sits under the press.
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(source);
                source.Left = start.X / dpi.DpiScaleX;
                source.Top = start.Y / dpi.DpiScaleY;
                source.UpdateLayout();
                helperHandle = new WindowInteropHelper(source).Handle;
                Console.WriteLine(
                    $"  drop helper: a {source.ActualWidth}x{source.ActualHeight} " +
                    $"window covers {source.Left:0},{source.Top:0} at " +
                    $"{dpi.PixelsPerInchX:0} dpi");
                helperReady.Set();
                app.Run();
            }
            catch (Exception error)
            {
                helperFailure = $"{error.GetType().Name}: {error.Message}";
                Console.WriteLine($"  drop helper: {helperFailure}");
                helperReady.Set();
            }
            finally
            {
                // A helper that failed before Run left nothing to wait for.
                dragReturned.Set();
                if (app is not null && !app.Dispatcher.HasShutdownStarted)
                {
                    try
                    {
                        app.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
            }
        })
        {
            IsBackground = true,
            Name = "WPF drop helper",
        };
        helper.SetApartmentState(ApartmentState.STA);
        helper.Start();

        try
        {
            if (!helperReady.Wait(TimeSpan.FromSeconds(15)))
            {
                throw new InvalidOperationException(
                    "the drop helper never showed its window");
            }
            if (helperFailure is not null)
            {
                throw new InvalidOperationException(
                    $"the drop helper failed: {helperFailure}");
            }
            // The focus request above is asynchronous inside the app, so wait for
            // the canvas to actually belong to it before the button goes down.
            // Otherwise the drag is delivered to whatever window covers the point
            // and the app looks like it rejected the photo.
            var canvasIsApp = WaitFor(() => PointBelongsToProcess(arrival, process.Id),
                                      TimeSpan.FromSeconds(5));
            if (!canvasIsApp)
            {
                // A foreign overlay (measured live: a borderless desktop
                // assistant window) was covering the arrival point. A person
                // would just release somewhere else on the canvas, so scan the
                // canvas band for the first app-owned point (D2). No other
                // app's window is moved, hidden or closed, and the product
                // still decides on its own whether the drop is accepted.
                if (TryFreeCanvasPoint(arrival, process.Id, out var free))
                {
                    Console.WriteLine($"  drop: ({arrival.X},{arrival.Y}) was covered; the " +
                                      $"release moves to the free canvas point ({free.X},{free.Y})");
                    arrival = free;
                    target = new Point(free.X, free.Y);
                }
                else
                {
                    var blocker = WindowFromPoint(arrival);
                    GetWindowThreadProcessId(blocker, out var blockerOwner);
                    throw new InvalidOperationException(
                        $"the canvas point ({arrival.X},{arrival.Y}) is not the app's before the " +
                        $"drag: the window there is 0x{blocker.ToInt64():X} owned by pid " +
                        $"{blockerOwner} class '{WindowClassAt(blocker)}', no other canvas point " +
                        $"is free either, the app pid is {process.Id}, the window is {windowRect}, " +
                        $"the window dpi is {GetDpiForWindow(mainHandle)}");
                }
            }
            Console.WriteLine($"  the canvas ({arrival.X},{arrival.Y}) belongs to the app " +
                              $"before the drag");
            SetForegroundWindow(helperHandle);
            Thread.Sleep(300);
            // The press must land on the helper, or no drag starts at all. The
            // old point was re-derived from the same fractional window maths
            // that produced the miss: an odd window top made the nominal centre
            // 516.5, the round-to-even cast pressed 516, while DWM had snapped
            // the helper's 24x24 window to cover from 517 — the pixel between
            // belonged to a foreign overlay (D2). GetWindowRect reports the
            // snapped device pixels that hit-testing itself uses, so its centre
            // cannot disagree with WindowFromPoint; the inner candidates cover
            // an overlay that still sits over the centre. If nothing inside the
            // helper is reachable the run fails honestly with full
            // diagnostics; no foreign window is moved or dismissed.
            if (!GetWindowRect(helperHandle, out var helperRect))
            {
                throw new InvalidOperationException(
                    "the drop helper's window 0x" + helperHandle.ToInt64().ToString("X") +
                    " reports no screen rectangle");
            }
            NativePoint[] pressPoints =
            {
                new() { X = (helperRect.Left + helperRect.Right) / 2,
                        Y = (helperRect.Top + helperRect.Bottom) / 2 },
                new() { X = (helperRect.Left * 3 + helperRect.Right) / 4,
                        Y = (helperRect.Top * 3 + helperRect.Bottom) / 4 },
                new() { X = (helperRect.Left + helperRect.Right * 3) / 4,
                        Y = (helperRect.Top + helperRect.Bottom * 3) / 4 },
                new() { X = helperRect.Left + 4, Y = helperRect.Top + 4 },
                new() { X = helperRect.Right - 5, Y = helperRect.Bottom - 5 },
            };
            var down = pressPoints[0];
            var under = WindowFromPoint(down);
            foreach (var candidate in pressPoints)
            {
                under = WindowFromPoint(candidate);
                if (under == helperHandle)
                {
                    down = candidate;
                    break;
                }
            }
            if (under != helperHandle)
            {
                GetWindowThreadProcessId(under, out var underOwner);
                Console.WriteLine($"  drop press diagnostic: window rect {windowRect}, helper " +
                                  $"device rect {helperRect.Left},{helperRect.Top},{helperRect.Right},{helperRect.Bottom}, " +
                                  $"app window dpi {GetDpiForWindow(mainHandle)}, helper dpi {GetDpiForWindow(helperHandle)}; " +
                                  $"the press point ({down.X},{down.Y}) is covered by 0x{under.ToInt64():X} " +
                                  $"(pid {underOwner}, class '{WindowClassAt(under)}')");
                throw new InvalidOperationException(
                    $"the drop helper's window 0x{helperHandle.ToInt64():X} is not under the press point " +
                    $"({down.X},{down.Y}) or any inner candidate inside its device rect " +
                    $"{helperRect.Left},{helperRect.Top},{helperRect.Right},{helperRect.Bottom}; " +
                    $"the covering window is 0x{under.ToInt64():X} (pid {underOwner}, " +
                    $"class '{WindowClassAt(under)}')");
            }
            Console.WriteLine($"  drop: pressing ({down.X},{down.Y}) inside the helper's snapped " +
                              $"rect {helperRect.Left},{helperRect.Top},{helperRect.Right},{helperRect.Bottom}");
            SetCursorPos(down.X, down.Y);
            Thread.Sleep(150);
            Console.WriteLine($"  pressing at {down.X},{down.Y} inside the drop " +
                              $"helper and dragging to {target.X:0},{target.Y:0}");
            mouse_event(MouseLeftDown, 0, 0, 0, IntPtr.Zero);
            // WPF must see the down before a move can start the drag.
            Thread.Sleep(400);

            const int steps = 12;
            for (var step = 1; step <= steps; step++)
            {
                MovePointer(down.X + (target.X - down.X) * step / steps,
                            down.Y + (target.Y - down.Y) * step / steps);
                Thread.Sleep(50);
            }
            if (!PointBelongsToProcess(arrival, process.Id))
            {
                mouse_event(MouseLeftUp, 0, 0, 0, IntPtr.Zero);
                var left = WindowFromPoint(arrival);
                GetWindowThreadProcessId(left, out var leftOwner);
                throw new InvalidOperationException(
                    $"the drag left the preview: ({arrival.X},{arrival.Y}) is not over " +
                    $"the app; the window there is 0x{left.ToInt64():X} owned by pid " +
                    $"{leftOwner} class '{WindowClassAt(left)}', the app pid is {process.Id}; " +
                    $"the window is {windowRect}, the window dpi is {GetDpiForWindow(mainHandle)}");
            }
            // The release must land inside PreviewHost so the drop goes to the
            // app's target; WPF's drag source ends the drag on that button-up.
            mouse_event(MouseLeftUp, 0, 0, 0, IntPtr.Zero);

            if (!dragReturned.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException(
                    Volatile.Read(ref dragStarted[0]) == 0
                        ? "the drop helper never started the drag: its window saw " +
                          $"{Volatile.Read(ref pressedMoves[0])} pressed-button " +
                          "moves, so DoDragDrop was never called"
                        : "DoDragDrop in the drop helper never returned after the " +
                          $"button was released; the helper saw " +
                          $"{Volatile.Read(ref pressedMoves[0])} pressed-button moves");
            }
            if (dragFailure is not null)
            {
                throw new InvalidOperationException(
                    $"the drop helper's DoDragDrop failed: {dragFailure}");
            }
            if (Volatile.Read(ref dragStarted[0]) == 0)
            {
                throw new InvalidOperationException(
                    "the drop helper never started the drag: its window saw " +
                    $"{Volatile.Read(ref pressedMoves[0])} pressed-button moves, " +
                    "so DoDragDrop was never called");
            }
            if (dragEffect != DragDropEffects.Copy)
            {
                throw new InvalidOperationException(
                    $"the drop ended with effect {dragEffect}, not Copy (ended by: " +
                    "WPF's drag source on the button-up); PreviewHost never " +
                    "accepted the file drop");
            }
            Ok("the helper's own DragDrop.DoDragDrop dropped with Copy");
            Ok("the drag ended by: WPF's drag source on the injected button-up");
        }
        finally
        {
            // However this ended, the helper must not keep the process alive
            // or its window on screen during the evidence checks.
            ShutHelperDown();
        }

        var photoName = Path.GetFileName(photo);
        var opened = WaitFor(
            () => window.Current.Name.Contains(photoName, StringComparison.Ordinal),
            TimeSpan.FromSeconds(90));
        if (!opened)
        {
            throw new InvalidOperationException(
                $"the drop did not open the photo; the title is '{window.Current.Name}'; " +
                $"the status says {DescribeTexts(window)}");
        }
        Ok($"the drop opened the photo: '{window.Current.Name}'");

        var written = ExportTo(window, process, mainHandle, output);
        var source = PhotoSize(photo);
        if (written.Width != source.Width || written.Height != source.Height)
        {
            throw new InvalidOperationException(
                $"the export is {written.Width}x{written.Height}, the photo is " +
                $"{source.Width}x{source.Height}");
        }
        Ok($"the dropped photo exported at its own {written.Width}x{written.Height}");

        CloseCleanly(window, process);
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// The zoom dock's label: "Fit", or the percentage it shows. A button
    /// exposes its caption as a Text element too, and the export panel shows a
    /// quality percentage, so the label is picked by where it sits: between the
    /// Zoom out and Zoom in buttons, on their row.
    /// </summary>
    private static string ZoomLabel(AutomationElement window, AutomationElement zoomOut,
                                    AutomationElement zoomIn)
    {
        var left = zoomOut.Current.BoundingRectangle;
        var right = zoomIn.Current.BoundingRectangle;
        foreach (AutomationElement candidate in window.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty,
                                           ControlType.Text)))
        {
            var rect = candidate.Current.BoundingRectangle;
            if (rect.IsEmpty
                || rect.Left < left.Right - 2 || rect.Right > right.Left + 2
                || rect.Top < left.Top - 6 || rect.Bottom > left.Bottom + 6)
            {
                continue;
            }
            var text = candidate.Current.Name;
            if (text == "Fit" || Regex.IsMatch(text, @"^\d{1,3}%$"))
            {
                return text;
            }
        }
        throw new InvalidOperationException("the zoom label is not in the UIA tree");
    }

    /// <summary>
    /// Sampled screen pixels inside a region, once two captures a moment apart
    /// agree. Zoom and pan leave no UIA evidence, so the pixels are the
    /// witness; waiting for agreement keeps a repainting canvas from passing
    /// as a gesture.
    /// </summary>
    private static uint[] StableSamples(Rect rect, Point pointer)
    {
        SetCursorPos((int)Math.Round(pointer.X), (int)Math.Round(pointer.Y));
        Thread.Sleep(300);
        var previous = ScreenSamples(rect);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            Thread.Sleep(400);
            var current = ScreenSamples(rect);
            if (current.AsSpan().SequenceEqual(previous))
            {
                return current;
            }
            previous = current;
        }
        throw new InvalidOperationException(
            "the window kept repainting; there is no stable frame to compare");
    }

    private static uint[] ScreenSamples(Rect rect)
    {
        var screen = new Rect(0, 0, GetSystemMetrics(SmCxScreen),
                              GetSystemMetrics(SmCyScreen));
        rect.Intersect(screen);
        var width = (int)Math.Round(rect.Width);
        var height = (int)Math.Round(rect.Height);
        if (width < 8 || height < 8)
        {
            throw new InvalidOperationException(
                $"the window {rect} has nothing on screen to capture");
        }
        using var bitmap = new System.Drawing.Bitmap(width, height);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen((int)rect.X, (int)rect.Y, 0, 0,
                                    new System.Drawing.Size(width, height),
                                    System.Drawing.CopyPixelOperation.SourceCopy);
        }
        var samples = new uint[(width / 8 + 1) * (height / 8 + 1)];
        var index = 0;
        for (var y = 0; y < height; y += 8)
        {
            for (var x = 0; x < width; x += 8)
            {
                samples[index++] = (uint)bitmap.GetPixel(x, y).ToArgb();
            }
        }
        return samples;
    }

    /// <summary>The share of sampled pixels that differ between two captures.</summary>
    private static double Difference(uint[] a, uint[] b)
    {
        if (a.Length != b.Length)
        {
            throw new InvalidOperationException(
                "the two captures cover different areas");
        }
        var changed = 0;
        for (var index = 0; index < a.Length; index++)
        {
            if (a[index] != b[index])
            {
                changed++;
            }
        }
        return (double)changed / a.Length;
    }

    /// <summary>
    /// A batch is cancelled by its own button mid-run, not by a dialog. The
    /// status line is the shop window: it counts finished files while the
    /// batch runs and reports how many landed after a cancel, so the button's
    /// enabled state and that line are the whole test.
    /// </summary>
    private static void RunBatchCancel(Process process, string photo, string output)
    {
        // Small frames finish in well under a second each, and sixty-four of
        // them measured only a few seconds end to end on this host: the batch
        // really did count its files, but the whole run ended before any
        // expand-read-collapse poll plus menu click could land between counted
        // frames, so the cancel raced and lost (D1). Five hundred and twelve
        // frames stretch the running window to tens of seconds so the click
        // deterministically arrives mid-count. Nothing about the check is
        // relaxed: the status must still count files while running, the cancel
        // row must still be live when clicked, the verdict must still report
        // done < total, and the folder must still hold exactly the exported
        // frames — a product that stops counting or ignores the cancel still
        // fails here.
        const int count = 512;
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException("the main window never appeared");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;
        Ok("the app opened a window UIA can see");

        // Every source needs its own name, or the batch would export one file
        // and call the rest duplicates of it. The sources are made before the
        // document opens so the picker, which remembers the folder the photo
        // came from, starts in the folder that holds them.
        var sources = Directory.CreateTempSubdirectory("retouchstudio-ui-cancel-");
        var extension = Path.GetExtension(photo);
        for (var index = 1; index <= count; index++)
        {
            File.Copy(photo, Path.Combine(sources.FullName, $"frame-{index:00}{extension}"));
        }
        OpenPhoto(window, process, Path.Combine(sources.FullName, $"frame-01{extension}"));
        var folder = Path.Combine(
            Path.GetDirectoryName(output)!, "retouchstudio-ui-batch-cancel");
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
        Directory.CreateDirectory(folder);

        try
        {
            // "Cancel Batch" is the File menu row "Cancel Batch Export"
            // (menu.file.cancel.batch) now, enabled only while a batch runs — which
            // is what the assertions below check. A submenu's rows exist only while
            // its popup is open (window 16 measured the tree with the popup closed:
            // zero rows), so each read walks MenuRowEnabled's expand-read-collapse
            // path instead of keeping a reference.
            if (MenuRowEnabled(process.Id, mainHandle, EditorCommandCatalog.FileCancelBatch))
            {
                throw new InvalidOperationException(
                    "Cancel Batch Export is enabled before a batch starts");
            }

            // File menu row now; the frame-01 photo is open and the editor is idle.
            InvokeMenuCommand(process.Id, mainHandle, EditorCommandCatalog.FileBatchExport,
                              "Batch Export…");
            var photosDialog = WaitWindow(process.Id, "Batch Export", TimeSpan.FromSeconds(30))
                ?? throw new InvalidOperationException(
                    "the Batch Export picker never appeared");
            var photosHandle = (IntPtr)photosDialog.Current.NativeWindowHandle;
            SelectAllInPicker(photosDialog, sources.FullName, "frame-",
                              $"frame-*{extension}", count);
            if (!WaitFor(() => !IsWindowVisible(photosHandle), TimeSpan.FromSeconds(30)))
            {
                throw new InvalidOperationException(
                    "the photo picker did not take the selection; " +
                    DescribeWindow(photosDialog));
            }
            Ok($"the batch photo picker took {count} photos");

            var folderDialog = WaitWindow(process.Id, "Export the selection to",
                                          TimeSpan.FromSeconds(30))
                ?? throw new InvalidOperationException("the folder picker never appeared");
            var folderHandle = (IntPtr)folderDialog.Current.NativeWindowHandle;
            var folderEdit = FindFolderEdit(folderDialog);
            if (folderEdit is null || !TypeInto(folderEdit, folder))
            {
                throw new InvalidOperationException(
                    "the folder picker has no Folder box: " + DescribeEditors(folderDialog));
            }
            CommitFileName(folderEdit);
            if (!WaitFor(() => !IsWindowVisible(folderHandle), TimeSpan.FromSeconds(30)))
            {
                var select = FindDefaultButton(folderDialog)
                    ?? FindButton(folderDialog, "Select Folder")
                    ?? throw new InvalidOperationException(
                        "the folder picker has no Select Folder button: " +
                        DescribeWindow(folderDialog));
                PressButton(select);
                if (!WaitFor(() => !IsWindowVisible(folderHandle), TimeSpan.FromSeconds(30)))
                {
                    throw new InvalidOperationException(
                        "the folder picker stayed open; " + DescribeWindow(folderDialog));
                }
            }
            Ok($"the folder picker took '{folder}'");

            // CR F1: the read and this poll share one deadline, so a wedged popup
            // cannot stretch the wait past its patience plus one in-flight read.
            var runningBy = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            var running = WaitFor(
                () => MenuRowEnabled(process.Id, mainHandle,
                                     EditorCommandCatalog.FileCancelBatch, runningBy),
                TimeSpan.FromSeconds(15), runningBy);
            if (!running)
            {
                throw new InvalidOperationException(
                    "the batch never showed itself as running; the status says " +
                    DescribeTexts(window) + "; the folder holds " + RecentFiles(folder));
            }
            string? progress = null;
            var counting = WaitFor(
                () => (progress = BatchStatus(window)) is not null
                      && Regex.IsMatch(progress, $@"^Exported \d+ of {count}…$"),
                TimeSpan.FromSeconds(10));
            if (!counting)
            {
                // With the run window stretched to hundreds of frames this can
                // no longer be a finish-too-early race: the wording on display
                // (a completion line naming the destination, or silence) is a
                // genuine product observation.
                throw new InvalidOperationException(
                    "a running batch does not count its files; the status says " +
                    DescribeTexts(window) + "; the folder holds " + RecentFiles(folder));
            }
            Ok($"the batch counted progress: '{progress}'");

            try
            {
                // The row is re-resolved through a freshly opened popup: the
                // reference from the running poll's last read died with its menu.
                ExpandMenu(process.Id, mainHandle, "menu.file");
                Invoke(MenuRow(process.Id, EditorCommandCatalog.FileCancelBatch));
            }
            catch (ElementNotEnabledException)
            {
                throw new InvalidOperationException(
                    "the batch ended before the cancel was clicked; the status says " +
                    DescribeTexts(window) + "; the folder holds " + RecentFiles(folder));
            }
            var stopped = WaitFor(
                () => BatchStatus(window)?.StartsWith("Export cancelled after ",
                                                      StringComparison.Ordinal) == true,
                TimeSpan.FromSeconds(30));
            if (!stopped)
            {
                throw new InvalidOperationException(
                    "the cancel left no verdict; the status says " + DescribeTexts(window) +
                    "; the folder holds " + RecentFiles(folder));
            }
            var verdict = BatchStatus(window)!;
            var numbers = Regex.Match(verdict, @"^Export cancelled after (\d+) of (\d+) photos\.$");
            if (!numbers.Success
                || !int.TryParse(numbers.Groups[1].Value, out var done)
                || !int.TryParse(numbers.Groups[2].Value, out var total)
                || total != count || done >= total)
            {
                throw new InvalidOperationException(
                    $"the cancel verdict reads '{verdict}', not a partial of {count}");
            }
            // CR F1: shared deadline for the read and the poll (see runningBy).
            var cancelOffBy = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            if (!WaitFor(
                    () => !MenuRowEnabled(process.Id, mainHandle,
                                          EditorCommandCatalog.FileCancelBatch,
                                          cancelOffBy),
                    TimeSpan.FromSeconds(30), cancelOffBy))
            {
                throw new InvalidOperationException(
                    "Cancel Batch stayed enabled after the batch stopped");
            }
            var written = Directory.GetFiles(folder).Length;
            if (written != done)
            {
                throw new InvalidOperationException(
                    $"the folder holds {written} files, the status reports {done}");
            }
            Ok($"cancelling stopped after {done} of {total} photos and left " +
               $"{written} written files");
        }
        finally
        {
            try
            {
                sources.Delete(recursive: true);
            }
            catch (IOException)
            {
            }
        }

        CloseCleanly(window, process);
        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// A photo large enough that its export is still running when the harness
    /// acts. Sixteen-bit samples with per-pixel noise: the PNG is both slow to
    /// decode and slow to encode, so the cancel and the close land inside the
    /// work instead of after it.
    /// </summary>
    private static string MakeBusyPhoto(string folder)
    {
        const int width = 4000;
        const int height = 3000;
        var buffer = new PixelBuffer16(width, height);
        var pixels = buffer.Pixels;
        var state = 0x2F6E2B1u;
        for (var index = 0; index < width * height; index++)
        {
            state = state * 1664525u + 1013904223u;
            var red = (ushort)(state >> 16);
            state = state * 1664525u + 1013904223u;
            var green = (ushort)(state >> 16);
            state = state * 1664525u + 1013904223u;
            var blue = (ushort)(state >> 16);
            var offset = index * 4;
            pixels[offset] = red;
            pixels[offset + 1] = green;
            pixels[offset + 2] = blue;
            pixels[offset + 3] = ushort.MaxValue;
        }
        var path = Path.Combine(folder, "busy-4000x3000.png");
        new WindowsImageCodec().Encode16Async(buffer, path, "png")
            .GetAwaiter().GetResult();
        return path;
    }

    /// <summary>
    /// The format control is the ComboBox inside the "Export & Batch" accordion
    /// (MainWindow.xaml, ExportSection): a shut RsAccordion keeps its body
    /// Collapsed, so the box is not in the UIA tree until the header is expanded —
    /// the same realization the tone sliders and the crop chip needed. The product
    /// stamps the explicit AutomationId export.format, which takes precedence over
    /// the x:Name FormatBox, so an id lookup resolves it AutomationId-first. Arrow
    /// keys change the selection of a closed WPF ComboBox and raise the same change
    /// the mouse would, and the selection pattern reads back what the app now holds.
    /// </summary>
    private static void SelectFormat(AutomationElement window, string name, IntPtr mainHandle)
    {
        static AutomationElement? FindFormatBox(AutomationElement scope) =>
            scope.FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "export.format"));
        var box = FindFormatBox(window);
        if (box is null)
        {
            OpenInspectorSection(window, RetouchStudio.Core.Design.InspectorCatalog.ExportSection,
                                 "Export & Batch");
            AutomationElement? realizedBox = null;
            WaitFor(() =>
            {
                realizedBox = FindFormatBox(window);
                return realizedBox is not null;
            }, TimeSpan.FromSeconds(30));
            box = realizedBox;
        }
        if (box is null)
        {
            throw new InvalidOperationException(
                "the Format box is missing (AutomationId export.format, Name 'Export format') " +
                "even with the Export & Batch section expanded");
        }
        SetForegroundWindow(mainHandle);
        box.SetFocus();
        for (var attempt = 0; attempt < 4 && SelectedFormat(box) != name; attempt++)
        {
            keybd_event(VkDown, 0, 0, IntPtr.Zero);
            keybd_event(VkDown, 0, KeyUp, IntPtr.Zero);
            Thread.Sleep(300);
        }
        var selected = SelectedFormat(box);
        if (selected != name)
        {
            throw new InvalidOperationException(
                $"the Format box shows '{selected}', not '{name}'");
        }
        // Arrow keys on a closed combo change the selection without opening the
        // dropdown, but if any step here did open one, its live capture is the
        // transient state that can swallow a later close request (D3/D4). Escape
        // is the user-level way to put an open dropdown away; on a closed box it
        // does nothing.
        keybd_event(VkEscape, 0, 0, IntPtr.Zero);
        keybd_event(VkEscape, 0, KeyUp, IntPtr.Zero);
        Thread.Sleep(150);
    }

    private static string? SelectedFormat(AutomationElement box)
    {
        if (!box.TryGetCurrentPattern(SelectionPattern.Pattern, out var pattern)
            || pattern is not SelectionPattern selection)
        {
            return null;
        }
        return selection.Current.GetSelection().FirstOrDefault()?.Current.Name;
    }

    /// <summary>
    /// The single-export cancel, clicked while a 24-megapixel 16-bit PNG is
    /// still being encoded. The token the button sets is read between the
    /// finished encode and the publish, so nothing may appear at the
    /// destination and the temp sibling must be gone.
    /// </summary>
    private static void RunExportCancel(Process process, string output)
    {
        var busy = Directory.CreateTempSubdirectory("retouchstudio-ui-export-cancel-");
        try
        {
            var (window, mainHandle, _, destination) =
                PrepareBusyExport(process, busy, output);
            // "Cancel Export" is the File menu row (menu.file.cancel.export) now,
            // enabled only while an export runs — the assertions below check exactly
            // that. The row exists only while the popup is open, so every read walks
            // MenuRowEnabled's expand-read-collapse path.
            if (MenuRowEnabled(process.Id, mainHandle, EditorCommandCatalog.FileCancelExport))
            {
                throw new InvalidOperationException(
                    "Cancel Export is enabled before an export starts");
            }
            SelectFormat(window, "PNG", mainHandle);
            Ok("the export format is PNG, so the export takes the 16-bit path");
            DriveExportDialog(window, process, mainHandle, destination);
            // CR F1: shared deadline for the read and the poll (see runningBy).
            var exportOnBy = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            if (!WaitFor(
                    () => MenuRowEnabled(process.Id, mainHandle,
                                         EditorCommandCatalog.FileCancelExport,
                                         exportOnBy),
                    TimeSpan.FromSeconds(30), exportOnBy))
            {
                throw new InvalidOperationException(
                    "the export never showed itself as running; the status says " +
                    DescribeTexts(window) + "; the folder holds " +
                    RecentFiles(Path.GetDirectoryName(destination)!));
            }
            try
            {
                // Re-resolved through a freshly opened popup; the row read in the
                // poll above died with its menu.
                ExpandMenu(process.Id, mainHandle, "menu.file");
                Invoke(MenuRow(process.Id, EditorCommandCatalog.FileCancelExport));
            }
            catch (ElementNotEnabledException)
            {
                throw new InvalidOperationException(
                    "the export ended before the cancel was clicked; the status says " +
                    DescribeTexts(window) + "; the folder holds " +
                    RecentFiles(Path.GetDirectoryName(destination)!));
            }
            var stopped = WaitFor(
                () => ExportStatus(window) == "Export cancelled.",
                TimeSpan.FromSeconds(120));
            if (!stopped)
            {
                throw new InvalidOperationException(
                    "the button left no cancelled verdict; the status says " +
                    DescribeTexts(window) + "; the folder holds " +
                    RecentFiles(Path.GetDirectoryName(destination)!));
            }
            Ok("Cancel Export stopped the export");
            // CR F1: shared deadline for the read and the poll (see runningBy).
            var exportOffBy = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            if (!WaitFor(
                    () => !MenuRowEnabled(process.Id, mainHandle,
                                          EditorCommandCatalog.FileCancelExport,
                                          exportOffBy),
                    TimeSpan.FromSeconds(30), exportOffBy))
            {
                throw new InvalidOperationException(
                    "Cancel Export stayed enabled after the export stopped");
            }
            if (File.Exists(destination))
            {
                throw new InvalidOperationException(
                    $"a cancelled export left {new FileInfo(destination).Length} bytes " +
                    "at the destination");
            }
            var leftovers = TempSiblings(destination);
            if (leftovers.Count != 0)
            {
                throw new InvalidOperationException(
                    "a cancelled export left a temp sibling: " +
                    string.Join(", ", leftovers.Select(Path.GetFileName)));
            }
            Ok("a cancelled export left no destination and no temp sibling");
            CloseCleanly(window, process);
        }
        finally
        {
            try
            {
                busy.Delete(recursive: true);
            }
            catch (IOException)
            {
            }
        }

        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// The window closed while the same export is running. The closing handler
    /// must cancel the work and let it unwind before the process exits, so the
    /// destination is untouched and the temp sibling is removed.
    /// </summary>
    private static void RunExportClose(Process process, string output)
    {
        var busy = Directory.CreateTempSubdirectory("retouchstudio-ui-export-close-");
        try
        {
            var (window, mainHandle, _, destination) =
                PrepareBusyExport(process, busy, output);
            // File menu row (menu.file.cancel.export); this site only waits for the
            // row to enable while the export runs, it never clicks it. The row
            // exists only while the popup is open, so each poll re-walks the
            // expand-read-collapse path instead of keeping a reference.
            SelectFormat(window, "PNG", mainHandle);
            DriveExportDialog(window, process, mainHandle, destination);
            // CR F1: shared deadline for the read and the poll (see runningBy).
            var closeExportOnBy = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            if (!WaitFor(
                    () => MenuRowEnabled(process.Id, mainHandle,
                                         EditorCommandCatalog.FileCancelExport,
                                         closeExportOnBy),
                    TimeSpan.FromSeconds(30), closeExportOnBy))
            {
                throw new InvalidOperationException(
                    "the export never showed itself as running; the status says " +
                    DescribeTexts(window));
            }
            var closeReport = RequestCloseAndConfirm(window, process, mainHandle);
            // Choosing PNG changed an export setting, so the document is dirty
            // and the close asks "Close anyway?" before the export is touched.
            // The encode is data-dependent and can run for a while, so the
            // prompt is answered on a repeating window across the whole exit
            // patience instead of a single scan right after Close (D4).
            var sawPrompt = AnswerClosePrompts(process, TimeSpan.FromSeconds(120));
            if (!process.HasExited)
            {
                if (!sawPrompt && File.Exists(destination))
                {
                    // Positive diagnosis rather than a blame: every reachable
                    // branch of the product's Window_Closing either shows the
                    // unconditional dirty-close prompt or cancels the export
                    // before publishing. No prompt ever appeared AND a full file
                    // landed at the destination, which means the closing handler
                    // was never reached — the close request itself failed to be
                    // delivered (an automation-layer failure), not a product
                    // cancel-on-close hang.
                    throw new InvalidOperationException(
                        "close-request delivery failure: " + closeReport +
                        "; no close prompt ever appeared and the export ran to completion (" +
                        new FileInfo(destination).Length +
                        " bytes published at the destination), which means the product " +
                        "closing handler was never reached; the status says " +
                        DescribeTexts(window));
                }
                throw new InvalidOperationException(
                    "the app did not close while an export was running; " + closeReport +
                    (sawPrompt ? "; the close prompt was answered"
                               : "; no close prompt appeared") +
                    "; the status says " + DescribeTexts(window));
            }
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"the app exited with {process.ExitCode} after closing during an export");
            }
            Ok("the app closed during an export and exited cleanly");
            if (File.Exists(destination))
            {
                throw new InvalidOperationException(
                    $"a close during an export left {new FileInfo(destination).Length} " +
                    "bytes at the destination");
            }
            var leftovers = TempSiblings(destination);
            if (leftovers.Count != 0)
            {
                throw new InvalidOperationException(
                    "a close during an export left a temp sibling: " +
                    string.Join(", ", leftovers.Select(Path.GetFileName)));
            }
            Ok("the close cancelled the export: no destination and no temp sibling");
        }
        finally
        {
            try
            {
                busy.Delete(recursive: true);
            }
            catch (IOException)
            {
            }
        }

        Console.WriteLine("UI HOST TESTS: PASS");
    }

    /// <summary>
    /// Opens the big source and answers with the window and the paths the two
    /// close/cancel scenarios share.
    /// </summary>
    private static (AutomationElement Window, IntPtr MainHandle, string Photo, string Destination)
        PrepareBusyExport(Process process, DirectoryInfo folder, string output)
    {
        var window = WaitWindow(process.Id, "Retouch Studio", StartUpPatience)
            ?? throw new InvalidOperationException("the main window never appeared");
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;
        Ok("the app opened a window UIA can see");
        var photo = MakeBusyPhoto(folder.FullName);
        var size = PhotoSize(photo);
        Ok($"a {size.Width}x{size.Height} 16-bit source is ready");
        OpenPhoto(window, process, photo);
        var destination = Path.ChangeExtension(output, ".png");
        if (File.Exists(destination))
        {
            File.Delete(destination);
        }
        return (window, mainHandle, photo, destination);
    }

    private static List<string> TempSiblings(string destination)
    {
        var folder = Path.GetDirectoryName(destination);
        if (folder is null || !Directory.Exists(folder))
        {
            return new List<string>();
        }
        return Directory.GetFiles(folder)
            .Where(file => TemporaryFiles.IsSiblingTemp(
                Path.GetFileName(file), Path.GetFileName(destination)))
            .ToList();
    }

    private static string? ExportStatus(AutomationElement window)
    {
        foreach (AutomationElement candidate in window.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty,
                                           ControlType.Text)))
        {
            var text = candidate.Current.Name;
            if (text == "Export cancelled."
                || text.StartsWith("Exported ", StringComparison.Ordinal))
            {
                return text;
            }
        }
        return null;
    }

    /// <summary>
    /// Hands the picker every file of a folder. The shell remembers the folder
    /// the single-photo dialog last opened, so the files are sometimes in view
    /// already. A picker that starts elsewhere is navigated by typing the
    /// folder and pressing Enter for real: a posted key message leaves the
    /// shell's own file-name state unchanged, which is why a posted Enter
    /// never moves the view. The view itself is virtualised and exposes only
    /// the rows on screen, so one file is clicked and Ctrl+A takes the rest.
    /// </summary>
    private static void SelectAllInPicker(AutomationElement dialog, string folder,
                                          string namePrefix, string pattern, int expected)
    {
        var handle = (IntPtr)dialog.Current.NativeWindowHandle;
        // A file view that shows any of the sources is in the right folder;
        // the rest may be scrolled out of UIA's reach, so their presence is
        // proved by the batch that later reports 'of 16'.
        var items = PollPickerItems(dialog, namePrefix, 1, TimeSpan.FromSeconds(3));
        if (items.Count == 0)
        {
            var edit = SetFileName(dialog, folder + Path.DirectorySeparatorChar);
            SetForegroundWindow(handle);
            try
            {
                edit.SetFocus();
            }
            catch (ElementNotAvailableException)
            {
            }
            Thread.Sleep(200);
            keybd_event(VkReturn, 0, 0, IntPtr.Zero);
            keybd_event(VkReturn, 0, KeyUp, IntPtr.Zero);
            items = PollPickerItems(dialog, namePrefix, 1, TimeSpan.FromSeconds(20));
        }
        if (items.Count == 0)
        {
            // Last resort: the shell expands a wildcard path into every match.
            SetFileName(dialog, Path.Combine(folder, pattern));
            PressDefaultButton(dialog, "Open");
            if (WaitFor(() => !IsWindowVisible(handle), TimeSpan.FromSeconds(10)))
            {
                Ok($"the picker took the wildcard '{pattern}'");
                return;
            }
            // The wildcard stays in the box and would win over a ticked list,
            // so it is cleared before the list becomes the selection.
            SetFileName(dialog, "");
            items = PollPickerItems(dialog, namePrefix, 1, TimeSpan.FromSeconds(5));
        }
        if (items.Count == 0)
        {
            throw new InvalidOperationException(
                $"the picker shows none of the {expected} files in {folder}; the items are " +
                $"{DescribePickerItems(dialog)}; the editors are {DescribeEditors(dialog)}; " +
                "the texts are " + DescribeWindow(dialog));
        }
        var first = items[0].Current.BoundingRectangle;
        if (first.IsEmpty)
        {
            throw new InvalidOperationException("the picker's first file has no screen bounds");
        }
        ClickControl(items[0], handle);
        keybd_event(VkControl, 0, 0, IntPtr.Zero);
        keybd_event(VkA, 0, 0, IntPtr.Zero);
        keybd_event(VkA, 0, KeyUp, IntPtr.Zero);
        keybd_event(VkControl, 0, KeyUp, IntPtr.Zero);
        Thread.Sleep(300);
        // Ctrl+A selects every file, not only the rows the view exposes.
        var exposed = PickerItems(dialog, namePrefix);
        var selected = exposed.Count(item =>
            item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var tick)
            && tick is SelectionItemPattern selection
            && selection.Current.IsSelected);
        if (selected != exposed.Count)
        {
            throw new InvalidOperationException(
                $"Ctrl+A left {selected} of the {exposed.Count} visible files selected");
        }
        Ok($"Ctrl+A selected all {exposed.Count} visible files of {expected}");
        var open = FindDefaultButton(dialog) ?? FindButton(dialog, "Open")
            ?? throw new InvalidOperationException(
                "the photo picker has no Open button: " + DescribeWindow(dialog));
        PressButton(open);
    }

    private static List<AutomationElement> PollPickerItems(AutomationElement dialog,
                                                           string namePrefix, int expected,
                                                           TimeSpan patience)
    {
        var items = new List<AutomationElement>();
        var deadline = DateTime.UtcNow + patience;
        while (DateTime.UtcNow < deadline)
        {
            items = PickerItems(dialog, namePrefix);
            if (items.Count >= expected)
            {
                break;
            }
            Thread.Sleep(300);
        }
        return items;
    }

    /// <summary>
    /// The files in the picker's list. Explorer hides extensions in this view,
    /// so the test's own names are the match, not the file extension.
    /// </summary>
    private static List<AutomationElement> PickerItems(AutomationElement dialog,
                                                       string namePrefix)
    {
        var items = new List<AutomationElement>();
        foreach (AutomationElement candidate in dialog.FindAll(
                     TreeScope.Descendants,
                     new OrCondition(
                         new PropertyCondition(AutomationElement.ControlTypeProperty,
                                               ControlType.ListItem),
                         new PropertyCondition(AutomationElement.ControlTypeProperty,
                                               ControlType.DataItem))))
        {
            var name = candidate.Current.Name;
            if (!string.IsNullOrEmpty(name)
                && name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
            {
                items.Add(candidate);
            }
        }
        return items;
    }

    private static string DescribePickerItems(AutomationElement dialog)
    {
        var names = new List<string>();
        foreach (AutomationElement candidate in dialog.FindAll(
                     TreeScope.Descendants,
                     new OrCondition(
                         new PropertyCondition(AutomationElement.ControlTypeProperty,
                                               ControlType.ListItem),
                         new PropertyCondition(AutomationElement.ControlTypeProperty,
                                               ControlType.DataItem))))
        {
            names.Add($"'{candidate.Current.Name}'");
            if (names.Count == 20)
            {
                break;
            }
        }
        return names.Count == 0 ? "(none)" : string.Join(", ", names);
    }

    /// <summary>The status line while a batch runs or after it stops.</summary>
    private static string? BatchStatus(AutomationElement window)
    {
        foreach (AutomationElement candidate in window.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty,
                                           ControlType.Text)))
        {
            var text = candidate.Current.Name;
            if (text.StartsWith("Exported ", StringComparison.Ordinal)
                || text.StartsWith("Export cancelled ", StringComparison.Ordinal))
            {
                return text;
            }
        }
        return null;
    }

    /// <summary>
    /// One pass over the process's visible windows looking for the dirty-close
    /// prompt's Yes button, without answering it (see DismissClosePrompt).
    /// </summary>
    private static AutomationElement? FindClosePromptYes(int processId)
    {
        foreach (var handle in VisibleWindows(processId))
        {
            try
            {
                var yes = FindButton(AutomationElement.FromHandle(handle), "Yes",
                                     contains: true);
                if (yes is not null)
                {
                    return yes;
                }
            }
            catch (ElementNotAvailableException)
            {
            }
        }
        return null;
    }

    /// <summary>
    /// Answers the dirty-close prompt once if it is standing right now.
    /// </summary>
    private static bool TryDismissClosePromptOnce(int processId)
    {
        var yes = FindClosePromptYes(processId);
        if (yes is null)
        {
            return false;
        }
        try
        {
            Invoke(yes);
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// Keeps answering the dirty-close prompt on a short repeating window until
    /// the process is gone or the patience runs out, because the prompt can
    /// arrive long after the close request on a busy machine (a single scan can
    /// only win a race). Reports whether a prompt was ever seen; never throws.
    /// </summary>
    private static bool AnswerClosePrompts(Process process, TimeSpan patience)
    {
        var sawPrompt = false;
        var deadline = DateTime.UtcNow + patience;
        while (DateTime.UtcNow < deadline && !process.HasExited)
        {
            if (TryDismissClosePromptOnce(process.Id))
            {
                sawPrompt = true;
                Console.WriteLine("  close: answered the dirty-close prompt (Yes)");
            }
            Thread.Sleep(400);
        }
        return sawPrompt;
    }

    /// <summary>
    /// Puts transient UI state away before a close request: an open combo
    /// dropdown or menu strip that is still standing holds the capture, and a
    /// WindowPattern.Close delivered over it returns without the window ever
    /// seeing it (the D3/D4 no-op). Everything here is the ordinary user
    /// gesture — collapse the control the tree says is expanded, then Escape —
    /// and it only ever touches this process's own UI.
    /// </summary>
    private static void DismissTransientPopups(int processId, IntPtr mainHandle)
    {
        var collapsed = new List<string>();
        try
        {
            var root = AutomationElement.FromHandle(mainHandle);
            foreach (AutomationElement candidate in root.FindAll(TreeScope.Descendants,
                         new OrCondition(
                             new PropertyCondition(AutomationElement.ControlTypeProperty,
                                                   ControlType.ComboBox),
                             new PropertyCondition(AutomationElement.ControlTypeProperty,
                                                   ControlType.MenuItem))))
            {
                if (!candidate.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,
                                                    out var provider)
                    || provider is not ExpandCollapsePattern expand)
                {
                    continue;
                }
                if (expand.Current.ExpandCollapseState == ExpandCollapseState.Collapsed)
                {
                    continue;
                }
                try
                {
                    expand.Collapse();
                    collapsed.Add($"'{candidate.Current.Name}'");
                }
                catch (ElementNotAvailableException)
                {
                }
                catch (InvalidOperationException)
                {
                }
            }
        }
        catch (ElementNotAvailableException)
        {
            return;
        }
        catch (Exception error)
        {
            Console.WriteLine("  close: the expanded-control sweep threw " +
                              $"{error.GetType().Name}: {error.Message}");
        }
        if (collapsed.Count > 0)
        {
            Console.WriteLine("  close: collapsed the expanded controls: " +
                              string.Join(", ", collapsed));
        }
        SetForegroundWindow(mainHandle);
        Thread.Sleep(150);
        keybd_event(VkEscape, 0, 0, IntPtr.Zero);
        keybd_event(VkEscape, 0, KeyUp, IntPtr.Zero);
        Thread.Sleep(150);
        keybd_event(VkEscape, 0, 0, IntPtr.Zero);
        keybd_event(VkEscape, 0, KeyUp, IntPtr.Zero);
        Thread.Sleep(150);
    }

    /// <summary>
    /// Turns the silent no-op into a positive diagnosis: which of the pid's
    /// windows are visible right now, their classes and device rects, the main
    /// window's dpi, and every UIA control the tree still reports as expanded.
    /// A #32768/#32770/ComboLBox window or an expanded combo/menu at close time
    /// is the transient state this run is about to dismiss (recommendation 4).
    /// </summary>
    private static void LogPreCloseState(int processId, IntPtr mainHandle)
    {
        var windows = VisibleWindows(processId);
        Console.WriteLine($"  pre-close: pid {processId} has {windows.Count} visible " +
                          $"windows, main window dpi {GetDpiForWindow(mainHandle)}");
        foreach (var handle in windows)
        {
            var cls = new StringBuilder(256);
            GetClassNameW(handle, cls, cls.Capacity);
            var text = new StringBuilder(256);
            GetWindowTextW(handle, text, text.Capacity);
            var rectText = GetWindowRect(handle, out var rect)
                ? $"{rect.Left},{rect.Top},{rect.Right},{rect.Bottom}"
                : "unavailable";
            var transient = cls.ToString() is "#32768" or "#32770" or "ComboLBox"
                ? " [transient popup class]"
                : string.Empty;
            Console.WriteLine($"  pre-close: 0x{handle.ToInt64():X} class='{cls}' " +
                              $"title='{text}' rect={rectText}{transient}" +
                              (handle == mainHandle ? " (main)" : string.Empty));
        }
        try
        {
            var root = AutomationElement.FromHandle(mainHandle);
            foreach (AutomationElement candidate in root.FindAll(TreeScope.Descendants,
                         new OrCondition(
                             new PropertyCondition(AutomationElement.ControlTypeProperty,
                                                   ControlType.ComboBox),
                             new PropertyCondition(AutomationElement.ControlTypeProperty,
                                                   ControlType.MenuItem))))
            {
                if (candidate.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,
                                                   out var provider)
                    && provider is ExpandCollapsePattern expand
                    && expand.Current.ExpandCollapseState != ExpandCollapseState.Collapsed)
                {
                    Console.WriteLine("  pre-close: UIA reports an expanded transient " +
                                      $"control: '{candidate.Current.Name}' " +
                                      $"[{candidate.Current.ControlType.ProgrammaticName}] " +
                                      $"state={expand.Current.ExpandCollapseState}");
                }
            }
        }
        catch (Exception error)
        {
            Console.WriteLine("  pre-close: the UIA sweep threw " +
                              $"{error.GetType().Name}");
        }
    }

    /// <summary>
    /// The app took the close request if it exited, the main window stopped
    /// being visible, or a modal dirty-close prompt is standing (the Closing
    /// event fired). Checked without stale-element risk: only win32 state.
    /// </summary>
    private static bool CloseLanded(Process process, IntPtr mainHandle) =>
        process.HasExited
        || !IsWindowVisible(mainHandle)
        || FindClosePromptYes(process.Id) is not null;

    /// <summary>
    /// Requests the close through the ordinary user path and confirms the
    /// request actually landed. WindowPattern.Close alone was the D3/D4 blind
    /// spot: the pattern call returns without an exception while nothing
    /// happens, and the harness later blames the app for its own undelivered
    /// request. Sequence: log the pre-close state, dismiss transient UI, close
    /// via UIA, confirm within two seconds; if nothing landed, post WM_CLOSE —
    /// exactly what the title-bar ✕ sends — and confirm again; once more after
    /// a second transient dismissal. Every variant is a normal close: no
    /// Terminate, no kill, nothing that bypasses the product's dirty/busy
    /// guards. The returned sentence lets the caller's failure text separate
    /// an automation-method failure from an app defect.
    /// </summary>
    private static string RequestCloseAndConfirm(AutomationElement window, Process process,
                                                 IntPtr mainHandle)
    {
        LogPreCloseState(process.Id, mainHandle);
        DismissTransientPopups(process.Id, mainHandle);
        var via = "WindowPattern.Close";
        try
        {
            ((WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern)).Close();
        }
        catch (Exception error)
        {
            via = $"WindowPattern.Close threw {error.GetType().Name}";
            Console.WriteLine($"  close: {via}: {error.Message}");
        }
        if (WaitFor(() => CloseLanded(process, mainHandle), TimeSpan.FromSeconds(2)))
        {
            return via + " landed";
        }
        Console.WriteLine($"  close: nothing landed within 2s; posting WM_CLOSE to " +
                          $"0x{mainHandle.ToInt64():X}");
        PostMessageW(mainHandle, WmClose, IntPtr.Zero, IntPtr.Zero);
        if (WaitFor(() => CloseLanded(process, mainHandle), TimeSpan.FromSeconds(2)))
        {
            return via + "; WM_CLOSE landed";
        }
        DismissTransientPopups(process.Id, mainHandle);
        PostMessageW(mainHandle, WmClose, IntPtr.Zero, IntPtr.Zero);
        if (WaitFor(() => CloseLanded(process, mainHandle), TimeSpan.FromSeconds(2)))
        {
            return via + "; WM_CLOSE landed after a second transient-UI dismissal";
        }
        return via + "; no close request landed (no prompt, no window loss, " +
               "process still alive)";
    }

    /// <summary>
    /// The class name of whatever window sits under a point, for the hit-test
    /// diagnostics (empty when the handle is gone).
    /// </summary>
    private static string WindowClassAt(IntPtr handle)
    {
        var cls = new StringBuilder(256);
        GetClassNameW(handle, cls, cls.Capacity);
        return cls.ToString();
    }

    /// <summary>
    /// First point around the nominal canvas centre that the desktop leaves to
    /// the app. Offsets stay inside the canvas band (PreviewHost is roughly the
    /// window minus the 336px inspector rail), so a release here still reaches
    /// the product's own drop target; the product decides whether the drop is
    /// acceptable, this only avoids dropping onto someone else's overlay.
    /// </summary>
    private static bool TryFreeCanvasPoint(NativePoint arrival, int processId,
                                           out NativePoint free)
    {
        var screenX = GetSystemMetrics(SmCxScreen);
        var screenY = GetSystemMetrics(SmCyScreen);
        int[] offsetsX = { 0, 120, -120, 60, -60, 240, -240 };
        int[] offsetsY = { 0, 60, -60, 120, -120 };
        foreach (var dy in offsetsY)
        {
            foreach (var dx in offsetsX)
            {
                var candidate = new NativePoint { X = arrival.X + dx, Y = arrival.Y + dy };
                if (candidate.X < 0 || candidate.Y < 0
                    || candidate.X >= screenX || candidate.Y >= screenY)
                {
                    continue;
                }
                if (PointBelongsToProcess(candidate, processId))
                {
                    free = candidate;
                    return true;
                }
            }
        }
        free = arrival;
        return false;
    }

    private static void CloseCleanly(AutomationElement window, Process process)
    {
        var mainHandle = (IntPtr)window.Current.NativeWindowHandle;
        var closeReport = RequestCloseAndConfirm(window, process, mainHandle);
        var sawPrompt = AnswerClosePrompts(process, TimeSpan.FromSeconds(30));
        if (!process.HasExited)
        {
            sawPrompt |= AnswerClosePrompts(process, TimeSpan.FromSeconds(15));
        }
        if (!process.HasExited)
        {
            throw new InvalidOperationException(
                "the app did not close; " + closeReport +
                (sawPrompt ? "; the close prompt was answered but the app stayed alive"
                           : "; no close prompt ever appeared"));
        }
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"the app exited with {process.ExitCode}");
        }
        Ok("the app closed cleanly");
    }

    /// <summary>
    /// Clicks the middle of a control with injected pointer input. The WPF
    /// ToggleButton exposes no InvokePattern, and TogglePattern flips IsChecked
    /// without raising Click, which is where the app reads its state.
    /// </summary>
    private static void ClickControl(AutomationElement control, IntPtr mainHandle)
    {
        var rect = control.Current.BoundingRectangle;
        if (rect.IsEmpty || rect.Width < 1 || rect.Height < 1)
        {
            throw new InvalidOperationException(
                $"'{control.Current.Name}' has no screen bounds");
        }
        SetForegroundWindow(mainHandle);
        Thread.Sleep(200);
        var screen = new Rect(0, 0, GetSystemMetrics(SmCxScreen),
                              GetSystemMetrics(SmCyScreen));
        // A maximized window keeps a frame past the screen edge, and the top
        // bar can overflow it; a user clicks the visible part, so the pointer
        // is aimed at the centre of the control's on-screen intersection.
        var left = Math.Max(rect.Left, screen.Left);
        var right = Math.Min(rect.Right, screen.Right);
        var top = Math.Max(rect.Top, screen.Top);
        var bottom = Math.Min(rect.Bottom, screen.Bottom);
        if (right - left < 4 || bottom - top < 4)
        {
            throw new InvalidOperationException(
                $"'{control.Current.Name}' sits at {rect}, outside the screen {screen}; " +
                "the injected pointer cannot reach it");
        }
        var x = (left + right) / 2;
        var y = (top + bottom) / 2;
        Console.WriteLine($"  clicking '{control.Current.Name}' at {x:0},{y:0}");
        SetCursorPos((int)Math.Round(x), (int)Math.Round(y));
        Thread.Sleep(120);
        mouse_event(MouseLeftDown, 0, 0, 0, IntPtr.Zero);
        Thread.Sleep(60);
        mouse_event(MouseLeftUp, 0, 0, 0, IntPtr.Zero);
        Thread.Sleep(250);
    }

    private static string DescribeThumbs(AutomationElement window) =>
        string.Join(" | ", window.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Thumb))
            .Cast<AutomationElement>()
            .Select(item => $"'{item.Current.Name}' {item.Current.BoundingRectangle}"));

    private static string ToggleStateText(AutomationElement element) =>
        element.TryGetCurrentPattern(TogglePattern.Pattern, out var pattern)
        && pattern is TogglePattern toggle
            ? toggle.Current.ToggleState.ToString()
            : "not a toggle";

    private static int HandleCount(AutomationElement window, string name) =>
        window.FindAll(
                TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty,
                                          ControlType.Thumb),
                    new PropertyCondition(AutomationElement.NameProperty, name)))
            .Count;
    /// <summary>
    /// AutomationId-first lookup: the shell rework stamps every control it owns
    /// (menu rows, card buttons, canvas pills, export bar) with a stable
    /// AutomationId, while the exact-Name FindButton stays available as a fallback
    /// for controls the rework did not stamp. Optional controlType narrows the
    /// search; pass null for any type.
    /// </summary>
    private static AutomationElement? FindByAutomationId(AutomationElement scope, string automationId,
                                                         ControlType? controlType = null)
    {
        System.Windows.Automation.Condition condition = controlType is { } type
            ? new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, type),
                new PropertyCondition(AutomationElement.AutomationIdProperty, automationId))
            : new PropertyCondition(AutomationElement.AutomationIdProperty, automationId);
        // FindFirst is the single-match form of the same descendants walk and
        // returns the first match in tree order, which is what the loop returned
        // (CR N2); null when nothing matches, as before.
        return scope.FindFirst(TreeScope.Descendants, condition);
    }

    /// <summary>
    /// Whether the control is still there and would take a click (CR F2). A stale
    /// or greyed element answers false instead of throwing, so the open resolvers
    /// can prefer a live candidate over a dead id match.
    /// </summary>
    private static bool IsInteractive(AutomationElement? element)
    {
        if (element is null)
        {
            return false;
        }
        try
        {
            return element.Current.IsEnabled;
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
    }

    /// <summary>
    /// The empty-state canvas pill: AutomationId canvas.openImage, accessible Name
    /// "Open Image" (MainWindow.xaml, ShellCopy.OpenImage; Click OpenPhoto_Click).
    /// Present only while no document is loaded — RefreshSlotPhases moves the
    /// empty-state host out of the visual tree the moment a photo opens. The
    /// exact-Name FindButton search stays as the fallback. CR F2: when the id
    /// resolves to a disabled control (a pill the shell greyed but has not yet
    /// removed) an enabled Name match is preferred, because invoking a dead id
    /// match fails inside Invoke while the same ink under its Name is clickable.
    /// On every live-verified path the id match was enabled — those modes passed
    /// by invoking it — so the verified flows take exactly this first branch and
    /// return the same element, at the cost of one cached property read.
    /// </summary>
    private static AutomationElement? FindCanvasOpenImageButton(AutomationElement window)
    {
        var byId = FindByAutomationId(window, "canvas.openImage", ControlType.Button);
        if (IsInteractive(byId))
        {
            return byId;
        }
        var byName = FindButton(window, "Open Image");
        return IsInteractive(byName) ? byName : byId ?? byName;
    }

    /// <summary>
    /// The status card's Open: AutomationId card.status.open, accessible Name "Open"
    /// (MainWindow.xaml, ShellCopy.Open; Click OpenPhoto_Click). Present in BOTH the
    /// empty and the populated state, and it is the only open control once a document
    /// is loaded. "Open Photo" is kept as a last-resort Name fallback: it was the
    /// pre-rework toolbar button's accessible name, so an older build still resolves.
    /// CR F2: an enabled candidate wins over a disabled earlier one, but a disabled
    /// first-found control is still returned when nothing is enabled, so the failure
    /// reads downstream as "found but disabled" inside Invoke rather than a
    /// misleading "the Open button is missing" while the shell visibly has one.
    /// </summary>
    private static AutomationElement? FindStatusCardOpenButton(AutomationElement window)
    {
        var byId = FindByAutomationId(window, "card.status.open", ControlType.Button);
        if (IsInteractive(byId))
        {
            return byId;
        }
        var byName = FindButton(window, "Open");
        if (IsInteractive(byName))
        {
            return byName;
        }
        var legacy = FindButton(window, "Open Photo");
        return IsInteractive(legacy) ? legacy : byId ?? byName ?? legacy;
    }

    /// <summary>
    /// The open control of a freshly launched empty-state window: the canvas pill
    /// first, the status card second, with one shared failure naming both ids.
    /// CR N3: RunProject and RunBatch inlined this identical walk. OpenPhoto keeps
    /// its own form because its failure text names which control it sought.
    /// </summary>
    private static AutomationElement FreshOpenButton(AutomationElement window) =>
        FindCanvasOpenImageButton(window) ?? FindStatusCardOpenButton(window)
        ?? throw new InvalidOperationException(
            "the Open button is missing; neither canvas.openImage ('Open Image') " +
            "nor card.status.open ('Open') resolved");

    /// <summary>
    /// The one dialog flow every open helper performs, unchanged from the old
    /// OpenPhoto: invoke the button, wait for the picker, type the path, press its
    /// default button, then wait for the window title to carry the photo name. Both
    /// shell buttons route to OpenPhoto_Click -> OpenImage(), whose native dialog is
    /// still titled "Open Photo" (MainWindow.xaml.cs), so the title wait still
    /// matches. `sought` names the control so a failure says which id/Name was
    /// looked for.
    /// </summary>
    private static void OpenPhotoThroughDialog(AutomationElement window, Process process,
                                               string photo, AutomationElement open, string sought)
    {
        Invoke(open);
        var openDialog = WaitWindow(process.Id, "Open Photo", TimeSpan.FromSeconds(90))
            ?? throw new InvalidOperationException(
                $"the Open dialog never appeared after invoking {sought}");
        Ok("Open Photo opened its dialog");

        SetFileName(openDialog, photo);
        PressDefaultButton(openDialog, "Open");
        var photoName = Path.GetFileName(photo);
        var opened = WaitFor(
            () => window.Current.Name.Contains(photoName, StringComparison.Ordinal),
            TimeSpan.FromSeconds(90));
        if (!opened)
        {
            var mainHandle = (IntPtr)window.Current.NativeWindowHandle;
            throw new InvalidOperationException(
                $"the photo did not open; the title is '{window.Current.Name}'; " +
                $"the status says {DescribeTexts(window)}; " +
                AppErrorText(process.Id, mainHandle));
        }
        Ok($"the photo opened: '{window.Current.Name}'");
    }

    /// <summary>
    /// The shared open for the fresh-launch modes (golden, crop, compare, zoom,
    /// batchcancel, PrepareBusyExport): they all start in the empty state, so this
    /// tries the empty-state canvas pill first (canvas.openImage, the affordance
    /// RefreshSlotPhases removes from the visual tree once a photo opens), then the
    /// status card (card.status.open, present in both states). The loaded-document
    /// reopen is a different interaction: RunErrors' corrupt-file site resolves
    /// FindStatusCardOpenButton directly, since the card is the only open control
    /// there and that site drives its own picker flow.
    /// </summary>
    private static void OpenPhoto(AutomationElement window, Process process, string photo)
    {
        var canvas = FindCanvasOpenImageButton(window);
        var open = canvas ?? FindStatusCardOpenButton(window);
        if (open is null)
        {
            throw new InvalidOperationException(
                "the Open button is missing; the empty-state shell exposes the canvas pill " +
                "(AutomationId canvas.openImage, Name 'Open Image') and the status card " +
                "(AutomationId card.status.open, Name 'Open'), and neither resolved");
        }
        OpenPhotoThroughDialog(window, process, photo, open,
            canvas is not null
                ? "the canvas Open Image button (canvas.openImage)"
                : "the status-card Open button (card.status.open)");
    }

    private static (int Width, int Height) PhotoSize(string path)
    {
        var size = new WindowsImageCodec().ReadSizeAsync(path).GetAwaiter().GetResult();
        return (size.Width, size.Height);
    }

    /// <summary>
    /// Drives the Export button and its Save dialog and returns once the dialog
    /// has closed, which is when the export starts. A caller that intends to
    /// stop the export drives this and then acts on the running window.
    /// </summary>
    private static void DriveExportDialog(AutomationElement window, Process process,
                                          IntPtr mainHandle, string output)
    {
        var export = FindButton(window, "Export")
            ?? throw new InvalidOperationException("the Export button is missing");
        Invoke(export);
        // The dialog is the new window the click opened. Its caption is not
        // asserted: on this host the common dialog carries the app title, so
        // the evidence is the window itself plus the export it writes.
        var dialogHandle = WaitFileDialog(process.Id, mainHandle, TimeSpan.FromSeconds(30))
            ?? throw new InvalidOperationException("the Export click opened no dialog");
        var saveDialog = AutomationElement.FromHandle(dialogHandle);
        var caption = saveDialog.Current.Name;
        if (FindFileNameControl(saveDialog) is null)
        {
            throw new InvalidOperationException(
                $"the Export window '{caption}' has no file-name box: " +
                DescribeWindow(saveDialog));
        }
        Ok($"Export opened its window '{caption}'");

        var saveEdit = SetFileName(saveDialog, output);
        Ok($"typed '{ReadValue(saveEdit)}' into the file-name box " +
           $"[{saveEdit.Current.ControlType.ProgrammaticName} " +
           $"'{saveEdit.Current.AutomationId}' '{saveEdit.Current.Name}']; " +
           $"the window has {DescribeEditors(saveDialog)}");
        var typed = WaitFor(() => ReadValue(saveEdit) == output, TimeSpan.FromSeconds(10));
        if (!typed)
        {
            throw new InvalidOperationException(
                $"the file-name box holds '{ReadValue(saveEdit)}' instead of '{output}'");
        }
        CommitFileName(saveEdit);
        var dismissed = WaitFor(() => !IsWindowVisible(dialogHandle),
                                TimeSpan.FromSeconds(30));
        if (!dismissed)
        {
            // An auto-complete suggestion can swallow the Enter; the button
            // still saves, so the path is only reported as uncommitted.
            PressDefaultButton(saveDialog, "Save", "Open");
            dismissed = WaitFor(() => !IsWindowVisible(dialogHandle),
                                TimeSpan.FromSeconds(30));
        }
        if (!dismissed)
        {
            throw new InvalidOperationException(
                "the Export dialog stayed open after Save; " + DescribeWindow(saveDialog));
        }
    }

    /// <summary>
    /// Exports through the Export button and its Save dialog, waits for the
    /// file, and decodes what was written. The caller decides what the size
    /// must mean: the whole photo, or the crop the overlay shows.
    /// </summary>
    private static (int Width, int Height) ExportTo(AutomationElement window, Process process,
                                                    IntPtr mainHandle, string output)
    {
        DriveExportDialog(window, process, mainHandle, output);
        var wrote = WaitFor(
            () => File.Exists(output) && new FileInfo(output).Length > 1024,
            TimeSpan.FromMinutes(2));
        if (!wrote)
        {
            throw new InvalidOperationException(
                "the export never wrote a file; the app's windows are " +
                DescribeAppWindows(process.Id) + "; the status says " +
                DescribeTexts(window) + "; recent files are " +
                RecentFiles(Path.GetDirectoryName(output)) + " and " +
                RecentFiles(AppDirectory(process)));
        }
        Ok($"the export wrote {new FileInfo(output).Length} bytes");

        var codec = new WindowsImageCodec();
        var written = codec.ReadSizeAsync(output).GetAwaiter().GetResult();
        Ok($"the exported file decodes at {written.Width}x{written.Height}");
        return (written.Width, written.Height);
    }

    /// <summary>
    /// A still-dirty document asks "Close anyway?"; the answer drops the edits,
    /// which is what a person choosing to close would accept here.
    /// </summary>
    private static void DismissClosePrompt(int processId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            if (TryDismissClosePromptOnce(processId))
            {
                return;
            }
            Thread.Sleep(250);
        }
    }

    private static AutomationElement? WaitWindow(int processId, string title,
                                                 TimeSpan patience)
        => WaitWindow((int?)processId, title, patience);

    /// <summary>
    /// The desktop's top-level windows are found through Win32. The common
    /// dialogs are plain visible windows, but this hosted session's UIA root
    /// does not list them among its children; the handle still yields a normal
    /// automation element for their controls.
    /// </summary>
    private static AutomationElement? WaitWindow(int? processId, string title,
                                                 TimeSpan patience)
    {
        var deadline = DateTime.UtcNow + patience;
        while (DateTime.UtcNow < deadline)
        {
            var handle = FindVisibleWindow(processId, title);
            if (handle != IntPtr.Zero)
            {
                try
                {
                    return AutomationElement.FromHandle(handle);
                }
                catch (ElementNotAvailableException)
                {
                }
            }
            Thread.Sleep(250);
        }
        return null;
    }

    private static IntPtr FindVisibleWindow(int? processId, string title)
    {
        var found = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window))
            {
                return true;
            }
            GetWindowThreadProcessId(window, out var owner);
            if (processId is { } wanted && owner != (uint)wanted)
            {
                return true;
            }
            var text = new StringBuilder(256);
            GetWindowTextW(window, text, text.Capacity);
            if (text.ToString() != title)
            {
                return true;
            }
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static List<IntPtr> VisibleWindows(int processId)
    {
        var handles = new List<IntPtr>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner == (uint)processId && IsWindowVisible(window))
            {
                handles.Add(window);
            }
            return true;
        }, IntPtr.Zero);
        return handles;
    }

    /// <summary>
    /// Whether the top-level window under a screen point belongs to the app.
    /// A drop lands on whatever window is under the pointer, so the gesture is
    /// checked against a hit test instead of trusting the UIA rectangle.
    /// </summary>
    private static bool PointBelongsToProcess(NativePoint point, int processId)
    {
        var window = WindowFromPoint(point);
        if (window == IntPtr.Zero)
        {
            return false;
        }
        GetWindowThreadProcessId(window, out var owner);
        return owner == (uint)processId;
    }

    /// <summary>
    /// The first visible top-level window of the app other than the one named.
    /// A click that opens a dialog has to produce such a window; the caption is
    /// the dialog's own choice and is reported, not asserted.
    /// </summary>
    private static IntPtr? WaitNewWindow(int processId, IntPtr except, TimeSpan patience)
    {
        var deadline = DateTime.UtcNow + patience;
        while (DateTime.UtcNow < deadline)
        {
            foreach (var handle in VisibleWindows(processId))
            {
                if (handle != except)
                {
                    return handle;
                }
            }
            Thread.Sleep(250);
        }
        return null;
    }

    private static string DescribeWindow(AutomationElement window)
    {
        var text = new StringBuilder();
        foreach (AutomationElement item in window.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty,
                                           ControlType.Text)))
        {
            text.Append('\'').Append(item.Current.Name).Append("' ");
        }
        return $"texts are {text}".TrimEnd();
    }

    /// <summary>
    /// A failing action reports in a message box captioned with the app title.
    /// Reading its text turns 'the photo did not open' into the reason the app
    /// gave, instead of a guess about the wait.
    /// </summary>
    private static string AppErrorText(int processId, IntPtr mainHandle)
    {
        var found = new List<string>();
        foreach (var handle in VisibleWindows(processId))
        {
            if (handle == mainHandle)
            {
                continue;
            }
            try
            {
                var text = AllTexts(AutomationElement.FromHandle(handle));
                if (text.Length > 0)
                {
                    found.Add(text);
                }
            }
            catch (ElementNotAvailableException)
            {
            }
        }
        return found.Count == 0
            ? "the app shows no message box"
            : "the app says " + string.Join(" / ", found);
    }

    private static string DescribeAppWindows(int processId)
    {
        var described = new List<string>();
        foreach (var handle in VisibleWindows(processId))
        {
            var text = new StringBuilder(256);
            GetWindowTextW(handle, text, text.Capacity);
            var name = new StringBuilder(128);
            GetClassNameW(handle, name, name.Capacity);
            described.Add($"'{text}' [{name}]");
        }
        return string.Join(", ", described);
    }

    /// <summary>
    /// Polls until the probe is true or the patience runs out. hardStop (CR F1) is
    /// a deadline shared with the probe's own helpers: a probe that walks a bounded
    /// path (a menu popup read) can be handed the same instant, which caps its
    /// nested waits too, so a single probe can never stretch the wall time past the
    /// outer patience plus one in-flight read. Callers that do not share a deadline
    /// are unchanged.
    /// </summary>
    private static bool WaitFor(Func<bool> probe, TimeSpan patience, DateTime? hardStop = null)
    {
        var deadline = DateTime.UtcNow + patience;
        if (hardStop is { } stop && stop < deadline)
        {
            deadline = stop;
        }
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (probe())
                {
                    return true;
                }
            }
            catch (ElementNotAvailableException)
            {
            }
            Thread.Sleep(250);
        }
        return false;
    }

    private static AutomationElement? FindButton(AutomationElement scope, string name,
                                                 bool contains = false)
    {
        foreach (AutomationElement candidate in scope.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty,
                                           ControlType.Button)))
        {
            var text = candidate.Current.Name.Replace("&", "");
            if (text == name || (contains && text.Contains(name, StringComparison.Ordinal)))
            {
                return candidate;
            }
        }
        return null;
    }

    private static AutomationElement? FindText(AutomationElement scope, string name)
    {
        foreach (AutomationElement candidate in scope.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty,
                                           ControlType.Text)))
        {
            if (candidate.Current.Name == name)
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>
    /// Finds one inspector slider by identity. The row template (Shell.xaml,
    /// RsSliderRow) gives every slider two stable identities: its AutomationId is
    /// the catalogue key ("exposure") and its Name the catalogue title ("Exposure").
    /// The AutomationId is checked first and the exact-Name match the modes have
    /// always used stays as the fallback, so existing callers that pass a title
    /// behave exactly as before and a caller may also pass the catalogue key.
    /// </summary>
    private static AutomationElement? FindSlider(AutomationElement scope, string name)
    {
        foreach (AutomationElement candidate in scope.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty,
                                           ControlType.Slider)))
        {
            if (string.Equals(candidate.Current.AutomationId, name, StringComparison.Ordinal)
                || candidate.Current.Name == name)
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>
    /// Opens one inspector accordion section through its header and waits until the
    /// header reports Expanded.
    ///
    /// The shell opens exactly one panel at rest — Skin (ShellState builds the
    /// sections with IsExpanded = section.Id == "skin") — and a shut section's body
    /// is Visibility.Collapsed (the RsAccordion template's ContentPresenter), so
    /// its rows are absent from the UIA tree entirely; that is why the tone
    /// sliders read as "missing" while the header itself sits enabled in the tree.
    /// The header (AccordionHeader's peer) answers ExpandCollapse, Invoke and
    /// Toggle as one press, and its Expand is idempotent — the peer only presses a
    /// shut header — so this reads the state first and expands only when needed;
    /// a bare Invoke would toggle, collapsing an already-open section. The title
    /// also names the tool pill that opens the same section, so the Name fallback
    /// keeps only candidates that answer ExpandCollapse — a pill does not.
    /// </summary>
    private static void OpenInspectorSection(AutomationElement window, string automationId,
                                             string title)
    {
        AutomationElement? header = FindByAutomationId(window, automationId);
        if (header is null)
        {
            foreach (AutomationElement candidate in window.FindAll(
                         TreeScope.Descendants,
                         new PropertyCondition(AutomationElement.NameProperty, title)))
            {
                if (candidate.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _))
                {
                    header = candidate;
                    break;
                }
            }
        }
        if (header is null)
        {
            throw new InvalidOperationException(
                $"the inspector section header for '{title}' is missing " +
                $"(AutomationId {automationId}, Name '{title}')");
        }
        if (!header.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern)
            || pattern is not ExpandCollapsePattern expand)
        {
            throw new InvalidOperationException(
                $"the inspector section header for '{title}' does not answer ExpandCollapse");
        }
        if (expand.Current.ExpandCollapseState != ExpandCollapseState.Expanded)
        {
            expand.Expand();
        }
        var opened = WaitFor(() =>
        {
            try
            {
                return expand.Current.ExpandCollapseState == ExpandCollapseState.Expanded;
            }
            catch (ElementNotAvailableException)
            {
                return false;
            }
        }, TimeSpan.FromSeconds(15));
        if (!opened)
        {
            throw new InvalidOperationException(
                $"the inspector section '{title}' did not report Expanded after its " +
                "header was pressed");
        }
    }

    /// <summary>
    /// Finds an inspector slider by its catalogue title after opening the section
    /// that hosts it. Every mode that reads sliders reads tone rows (Exposure plus
    /// the eight global sliders of golden mode), and the tone section — "Color &
    /// Light", AutomationId inspector.tone — is shut at rest, so its rows only
    /// exist in the UIA tree once its header has been expanded; the rows then
    /// realize on layout, which is waited for by polling rather than a fixed
    /// sleep. Throws when the section header is missing or never reports Expanded;
    /// returns null only when the section is open and the row still never appears,
    /// so a genuinely missing slider still fails at the caller's own throw.
    /// </summary>
    private static AutomationElement? FindInspectorSlider(AutomationElement window, string title)
    {
        var slider = FindSlider(window, title);
        if (slider is not null)
        {
            return slider;
        }
        OpenInspectorSection(window, RetouchStudio.Core.Design.InspectorCatalog.ToneSection,
                             "Color & Light");
        AutomationElement? realized = null;
        WaitFor(() =>
        {
            realized = FindSlider(window, title);
            return realized is not null;
        }, TimeSpan.FromSeconds(30));
        return realized;
    }

    private static void Invoke(AutomationElement element)
    {
        ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    /// <summary>
    /// Press a dialog button that may not carry a usable control pattern: Invoke
    /// when the provider exposes one, otherwise BM_CLICK on its Win32 handle. The
    /// Pane-typed default button measured on Windows 10.0.26300 supports no pattern at
    /// all, so a hard InvokePattern cast cannot press it. Callers poll for the visible
    /// result, so the click only has to be delivered, not awaited.
    /// </summary>
    private static void PressButton(AutomationElement button)
    {
        if (button.TryGetCurrentPattern(InvokePattern.Pattern, out var provider)
            && provider is InvokePattern invoke)
        {
            invoke.Invoke();
            return;
        }
        var handle = new IntPtr(button.Current.NativeWindowHandle);
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                $"'{button.Current.Name}' exposes no InvokePattern and has no window handle " +
                $"(class '{button.Current.ClassName}', AutomationId '{button.Current.AutomationId}')");
        }
        SendMessageW(handle, BmClick, IntPtr.Zero, IntPtr.Zero);
    }

    private static void SetRange(AutomationElement element, double value)
    {
        ((RangeValuePattern)element.GetCurrentPattern(RangeValuePattern.Pattern))
            .SetValue(value);
    }

    private static double SliderValue(AutomationElement element) =>
        element.TryGetCurrentPattern(RangeValuePattern.Pattern, out var pattern)
        && pattern is RangeValuePattern range
            ? range.Current.Value
            : double.NaN;

    /// <summary>
    /// Types an absolute path into the file-name edit one character at a time.
    /// The common dialog mirrors the name from the edit's keystroke
    /// notifications; a value pasted into the automation property, or set on
    /// the window in one call, leaves the dialog's own copy at its default and
    /// Save then returns that default. Only keystrokes update it.
    /// </summary>
    private static AutomationElement SetFileName(AutomationElement dialog, string path)
    {
        var target = FindFileNameControl(dialog)
            ?? throw new InvalidOperationException("the dialog has no file-name box");
        var edit = FindFileNameEdit(dialog);
        if (edit is null)
        {
            if (target.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
                && pattern is ValuePattern value)
            {
                value.SetValue(path);
            }
            return target;
        }
        if (!TypeInto(edit, path))
        {
            target.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern);
            (pattern as ValuePattern)?.SetValue(path);
        }
        return edit;
    }

    /// <summary>Clears an edit and types the text as keystrokes, as a person would.</summary>
    private static bool TypeInto(AutomationElement edit, string text)
    {
        var handle = (IntPtr)edit.Current.NativeWindowHandle;
        if (handle == IntPtr.Zero)
        {
            return false;
        }
        SendMessageW(handle, WmSetText, IntPtr.Zero, "");
        foreach (var character in text)
        {
            SendMessageW(handle, WmChar, (IntPtr)(int)character, IntPtr.Zero);
        }
        return true;
    }

    /// <summary>The edit the common dialogs label "Folder:" in the folder picker.</summary>
    private static AutomationElement? FindFolderEdit(AutomationElement dialog)
    {
        foreach (AutomationElement edit in dialog.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty,
                                           ControlType.Edit)))
        {
            if (edit.Current.Name.StartsWith("Folder", StringComparison.OrdinalIgnoreCase)
                && (IntPtr)edit.Current.NativeWindowHandle != IntPtr.Zero)
            {
                return edit;
            }
        }
        return null;
    }

    /// <summary>
    /// Presses Enter inside the file-name edit so the dialog commits its own
    /// copy of the typed path before it closes.
    /// </summary>
    private static void CommitFileName(AutomationElement edit)
    {
        try
        {
            edit.SetFocus();
        }
        catch (ElementNotAvailableException)
        {
            return;
        }
        var handle = (IntPtr)edit.Current.NativeWindowHandle;
        if (handle == IntPtr.Zero)
        {
            return;
        }
        SendMessageW(handle, WmKeyDown, (IntPtr)VkReturn, IntPtr.Zero);
        SendMessageW(handle, WmKeyUp, (IntPtr)VkReturn, IntPtr.Zero);
    }

    private static AutomationElement? FindFileNameEdit(AutomationElement dialog)
    {
        foreach (AutomationElement edit in dialog.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty,
                                           ControlType.Edit)))
        {
            var name = edit.Current.Name;
            if ((edit.Current.AutomationId == "1001"
                 || name.StartsWith("File name", StringComparison.OrdinalIgnoreCase))
                && (IntPtr)edit.Current.NativeWindowHandle != IntPtr.Zero)
            {
                return edit;
            }
        }
        return null;
    }

    private static AutomationElement? FindFileNameControl(AutomationElement dialog)
    {
        AutomationElement? labelled = null;
        AutomationElement? identified = null;
        AutomationElement? anyCombo = null;
        AutomationElement? anyEdit = null;
        foreach (ControlType type in new[] { ControlType.ComboBox, ControlType.Edit })
        {
            foreach (AutomationElement candidate in dialog.FindAll(
                         TreeScope.Descendants,
                         new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
            {
                var name = candidate.Current.Name;
                if (name.StartsWith("File name", StringComparison.OrdinalIgnoreCase))
                {
                    labelled ??= candidate;
                }
                if (candidate.Current.AutomationId == "1148")
                {
                    identified ??= candidate;
                }
                if (type == ControlType.ComboBox)
                {
                    anyCombo ??= candidate;
                }
                else
                {
                    anyEdit ??= candidate;
                }
            }
        }
        return labelled ?? identified ?? anyCombo ?? anyEdit;
    }

    private static string ReadValue(AutomationElement control) =>
        control.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
        && pattern is ValuePattern value
            ? value.Current.Value
            : "";

    /// <summary>Every editable control the dialog exposes, with its current text.</summary>
    private static string DescribeEditors(AutomationElement dialog)
    {
        var editors = new List<string>();
        foreach (ControlType type in new[] { ControlType.ComboBox, ControlType.Edit })
        {
            foreach (AutomationElement item in dialog.FindAll(
                         TreeScope.Descendants,
                         new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
            {
                editors.Add($"[{type.ProgrammaticName.Replace("ControlType.", "")} " +
                            $"id '{item.Current.AutomationId}' name '{item.Current.Name}' " +
                            $"value '{ReadValue(item)}']");
            }
        }
        return editors.Count == 0 ? "no editors" : string.Join(" ", editors);
    }

    /// <summary>Every non-empty text the window shows, for a failure report.</summary>
    private static string DescribeTexts(AutomationElement window)
    {
        var texts = new List<string>();
        foreach (AutomationElement item in window.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty,
                                           ControlType.Text)))
        {
            var name = item.Current.Name;
            if (name.Length is > 0 and < 160)
            {
                texts.Add(name);
            }
        }
        return texts.Count == 0 ? "nothing" : string.Join(" | ", texts);
    }

    /// <summary>Every text the window shows, however long — a prompt's body included.</summary>
    private static string AllTexts(AutomationElement window) =>
        string.Join(" ", window.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))
            .Cast<AutomationElement>()
            .Select(item => item.Current.Name));

    private static string AppDirectory(Process process)
    {
        try
        {
            return Path.GetDirectoryName(process.MainModule?.FileName ?? "") ?? "";
        }
        catch (InvalidOperationException)
        {
            return "";
        }
    }

    /// <summary>Files written to the folder in the last five minutes.</summary>
    private static string RecentFiles(string? directory)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return $"no folder at '{directory}'";
        }
        var since = DateTime.UtcNow.AddMinutes(-5);
        var files = new DirectoryInfo(directory).GetFiles()
            .Where(file => file.LastWriteTimeUtc >= since)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .Select(file => $"'{file.Name}' ({file.Length} bytes at " +
                            $"{file.LastWriteTimeUtc:HH:mm:ss}Z)")
            .ToList();
        return files.Count == 0 ? "none" : string.Join(", ", files);
    }

    /// <summary>
    /// Press the standard dialog's default button. It is control id 1, which UI
    /// Automation reports as AutomationId "1" and the Win32 class names 'Button';
    /// the name is the fallback, with the accelerator ampersand removed. The
    /// lookup polls, because a fresh dialog's client area is still settling,
    /// and it widens across the shapes the modern IFileDialog renders the commit
    /// control under (Button, SplitButton, MenuItem, Pane). The id-and-class
    /// predicate (IsDefaultPushButton) is what keeps a folder-pane ListItem whose
    /// AutomationId is also "1" from being picked, and PressButton keeps the
    /// Invoke route with the BM_CLICK fallback for the pattern-less Pane-typed
    /// button measured on Windows 10.0.26300. Failure text and name arguments are
    /// unchanged.
    /// </summary>
    private static void PressDefaultButton(AutomationElement dialog, params string[] names)
    {
        AutomationElement? button = null;
        WaitFor(() =>
        {
            button = FindDefaultButton(dialog);
            if (button is null)
            {
                button = FindDialogCommitById(dialog);
            }
            foreach (var name in names)
            {
                if (button is not null)
                {
                    break;
                }
                button = FindButton(dialog, name) ?? FindDialogCommitByName(dialog, name);
            }
            return button is not null;
        }, TimeSpan.FromSeconds(30));
        if (button is null)
        {
            throw new InvalidOperationException(
                $"the dialog has no '{string.Join("' or '", names)}' button");
        }
        PressButton(button);
    }

    // begin-default-button-selection (Tools/test-ui-dialog-default-button.ps1 extracts
    // this method verbatim and runs it against the recorded host shapes)
    /// <summary>
    /// Decide whether a control reported under AutomationId "1" really is the dialog's
    /// default push button. The Win32 class is the identity, not the UIA ControlType:
    /// measured on Windows 10.0.26300 the common file dialog's default button is a
    /// class 'Button' child with control id 1 that the provider exposes as
    /// ControlType.Pane, while the items of the dialog's folder pane use their list
    /// index as AutomationId, so "1" also matches a class 'UIItem' ListItem there.
    /// Filtering on ControlType.Button therefore misses the button and keeps a decoy.
    /// </summary>
    private static bool IsDefaultPushButton(string automationId, string className,
                                           bool isEnabled)
    {
        return automationId == "1" && className == "Button" && isEnabled;
    }
    // end-default-button-selection

    /// <summary>
    /// The default push button, selected by control id and Win32 class. The live query
    /// still filters on AutomationId so the dialog's whole subtree is not walked, and the
    /// predicate re-reads the id so a widened query cannot pick a list item by accident.
    /// </summary>
    private static AutomationElement? FindDefaultButton(AutomationElement scope)
    {
        foreach (AutomationElement candidate in scope.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.AutomationIdProperty, "1")))
        {
            var current = candidate.Current;
            if (IsDefaultPushButton(current.AutomationId, current.ClassName,
                                    current.IsEnabled))
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>
    /// The id search across the shapes the modern file dialog renders the commit
    /// control under: with the dialog as the root, id "1" is the unambiguous IDOK
    /// stamp, so a MenuItem-typed commit is safe in this search (the name search
    /// deliberately omits MenuItem). SplitButton and Pane keep the coverage the
    /// host measurements gave; a Pane-typed id "1" that is not the default push
    /// button is still separated by class in the predicate above.
    /// </summary>
    private static AutomationElement? FindDialogCommitById(AutomationElement dialog)
    {
        foreach (var type in new[]
                 {
                     ControlType.Button, ControlType.SplitButton, ControlType.MenuItem,
                     ControlType.Pane,
                 })
        {
            var button = dialog.FindFirst(TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, type),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "1")));
            if (button is not null)
            {
                return button;
            }
        }
        return null;
    }

    /// <summary>
    /// The name fallback across the commit shapes: Button, SplitButton, and a Pane
    /// only when its Win32 class is 'Button' (so arbitrary panes cannot match by
    /// name). MenuItem is deliberately omitted, because any menu item can carry
    /// the same ink as the commit button.
    /// </summary>
    private static AutomationElement? FindDialogCommitByName(AutomationElement dialog,
                                                             string name)
    {
        foreach (var type in new[]
                 { ControlType.Button, ControlType.SplitButton, ControlType.Pane })
        {
            foreach (AutomationElement candidate in dialog.FindAll(
                         TreeScope.Descendants,
                         new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
            {
                if (type == ControlType.Pane
                    && !string.Equals(candidate.Current.ClassName, "Button",
                                      StringComparison.Ordinal))
                {
                    continue;
                }
                var text = candidate.Current.Name.Replace("&", string.Empty);
                if (text == name)
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    /// <summary>The Thumb controls, once the crop overlay has laid them out.</summary>
    private static List<AutomationElement>? WaitForHandles(AutomationElement window, string name,
                                                          int wanted, TimeSpan patience)
    {
        List<AutomationElement>? found = null;
        WaitFor(() =>
        {
            var current = window.FindAll(
                    TreeScope.Descendants,
                    new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty,
                                              ControlType.Thumb),
                        new PropertyCondition(AutomationElement.NameProperty, name)))
                .Cast<AutomationElement>()
                .ToList();
            found = current;
            return current.Count >= wanted;
        }, patience);
        return found is not null && found.Count >= wanted ? found : null;
    }

    /// <summary>
    /// The crop overlay's "width × height" badge, in source pixels, or null
    /// when no badge is on screen.
    /// </summary>
    private static (int Width, int Height)? CropBadgeSize(AutomationElement window)
    {
        foreach (AutomationElement item in window.FindAll(
                     TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty,
                                           ControlType.Text)))
        {
            var match = Regex.Match(item.Current.Name, @"^(\d[\d,]*)\s*×\s*(\d[\d,]*)$");
            if (match.Success
                && int.TryParse(match.Groups[1].Value, NumberStyles.AllowThousands,
                                CultureInfo.InvariantCulture, out var width)
                && int.TryParse(match.Groups[2].Value, NumberStyles.AllowThousands,
                                CultureInfo.InvariantCulture, out var height))
            {
                return (width, height);
            }
        }
        return null;
    }

    /// <summary>
    /// Brings the window fully onto the virtual desktop. Shrinking it would
    /// relayout the crop overlay between measuring a handle and dragging it, so
    /// a window that only hangs over an edge is moved instead.
    /// Returns the window's rect on screen afterwards.
    /// </summary>
    private static Rect FitWindowToScreen(AutomationElement window)
    {
        var screenWidth = GetSystemMetrics(SmCxScreen);
        var screenHeight = GetSystemMetrics(SmCyScreen);
        Console.WriteLine($"  virtual screen: {screenWidth}x{screenHeight}");
        var rect = window.Current.BoundingRectangle;
        Console.WriteLine($"  window rect: {rect}");
        bool Fits(Rect bounds) => bounds.Left >= 0 && bounds.Top >= 0
            && bounds.Right <= screenWidth && bounds.Bottom <= screenHeight;
        if (Fits(rect))
        {
            return rect;
        }
        // The host's minimum window width can exceed a 1024-pixel runner
        // desktop, and a control past the last screen pixel cannot be clicked.
        // Maximizing is the one state the platform itself keeps on screen.
        if (window.TryGetCurrentPattern(WindowPattern.Pattern, out var statePattern)
            && statePattern is WindowPattern windowState && windowState.Current.CanMaximize)
        {
            windowState.SetWindowVisualState(WindowVisualState.Maximized);
            Thread.Sleep(800);
            rect = window.Current.BoundingRectangle;
            Console.WriteLine($"  window rect after maximize: {rect}");
            if (Fits(rect))
            {
                return rect;
            }
        }
        if (!window.TryGetCurrentPattern(TransformPattern.Pattern, out var pattern)
            || pattern is not TransformPattern transform)
        {
            Console.WriteLine("  the window does not accept a transform");
            return rect;
        }
        if (rect.Width > screenWidth || rect.Height > screenHeight)
        {
            if (!transform.Current.CanResize)
            {
                Console.WriteLine("  the window is larger than the screen and cannot shrink");
                return rect;
            }
            transform.Resize(screenWidth - 40, screenHeight - 80);
            Thread.Sleep(800);
            rect = window.Current.BoundingRectangle;
            Console.WriteLine($"  window rect after resize: {rect}");
        }
        if (transform.Current.CanMove)
        {
            transform.Move(Math.Max(0, Math.Min(rect.Left, screenWidth - rect.Width)),
                           Math.Max(0, Math.Min(rect.Top, screenHeight - rect.Height)));
            Thread.Sleep(500);
            rect = window.Current.BoundingRectangle;
            Console.WriteLine($"  window rect after move: {rect}");
        }
        return rect;
    }

    /// <summary>
    /// The bottom-right crop corner the pointer can actually reach: fully on
    /// screen, inside the window, and the element under its centre is the
    /// handle itself. UIA bounds are believed only once a hit test agrees.
    /// </summary>
    private static Rect? WaitForUsableCorner(AutomationElement window, Rect windowRect,
                                             TimeSpan patience)
    {
        var deadline = DateTime.UtcNow + patience;
        var screen = new Rect(0, 0, GetSystemMetrics(SmCxScreen),
                              GetSystemMetrics(SmCyScreen));
        var last = "no corner handle was reported";
        while (DateTime.UtcNow < deadline)
        {
            var handles = WaitForHandles(window, "Crop corner handle", 4,
                                         TimeSpan.FromMilliseconds(500));
            if (handles is not null)
            {
                var inside = handles
                    .Select(item => item.Current.BoundingRectangle)
                    .Where(bounds => bounds.Width >= 1 && bounds.Height >= 1)
                    .Where(bounds => windowRect.Contains(bounds) && screen.Contains(bounds))
                    .OrderByDescending(bounds => bounds.Right + bounds.Bottom)
                    .ToList();
                if (inside.Count == 0)
                {
                    last = $"no corner sits inside {windowRect}; the corners are " +
                           string.Join(", ", handles.Select(item =>
                               item.Current.BoundingRectangle.ToString()));
                }
                else
                {
                    var corner = inside[0];
                    var centre = new Point(corner.X + corner.Width / 2,
                                           corner.Y + corner.Height / 2);
                    AutomationElement? hit = null;
                    try
                    {
                        hit = AutomationElement.FromPoint(centre);
                    }
                    catch (ElementNotAvailableException)
                    {
                    }
                    if (hit is not null
                        && hit.Current.ControlType == ControlType.Thumb
                        && hit.Current.Name == "Crop corner handle")
                    {
                        Console.WriteLine($"  usable corner at {corner}; the pointer reaches it");
                        return corner;
                    }
                    last = $"the pointer at {centre} hits " +
                           (hit is null
                               ? "nothing"
                               : $"{hit.Current.ControlType.ProgrammaticName} " +
                                 $"'{hit.Current.Name}'");
                }
            }
            Thread.Sleep(300);
        }
        Console.WriteLine($"  no usable crop corner: {last}");
        return null;
    }

    private static bool DragHandle(AutomationElement window, Rect rect, double dx, double dy,
                                   (int Width, int Height) before)
    {
        Drag(rect.X + rect.Width / 2, rect.Y + rect.Height / 2, dx, dy, steps: 20);
        return WaitFor(() => CropBadgeSize(window) is { } size && size != before,
                       TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// A real left-button drag in screen pixels. WPF's Thumb reports DragDelta
    /// only for pointer input, so an automation client must move the pointer.
    /// </summary>
    private static void Drag(double x, double y, double dx, double dy, int steps = 12)
    {
        SetCursorPos((int)Math.Round(x), (int)Math.Round(y));
        Thread.Sleep(150);
        mouse_event(MouseLeftDown, 0, 0, 0, IntPtr.Zero);
        for (var step = 1; step <= steps; step++)
        {
            SetCursorPos((int)Math.Round(x + dx * step / steps),
                         (int)Math.Round(y + dy * step / steps));
            Thread.Sleep(30);
        }
        mouse_event(MouseLeftUp, 0, 0, 0, IntPtr.Zero);
        Thread.Sleep(250);
    }

    /// <summary>
    /// Moves the pointer with SetCursorPos and then with an absolute
    /// mouse_event move. The cursor move alone may not be delivered as input
    /// while OLE's drag loop owns the mouse; the injected move is the input
    /// message a drag loop sees, carrying the button state with it.
    /// </summary>
    private static void MovePointer(double x, double y)
    {
        var screenWidth = Math.Max(2, GetSystemMetrics(SmCxScreen));
        var screenHeight = Math.Max(2, GetSystemMetrics(SmCyScreen));
        SetCursorPos((int)Math.Round(x), (int)Math.Round(y));
        // MOUSEEVENTF_ABSOLUTE takes 0..65535 across the primary screen.
        mouse_event(
            MouseMoveAbsolute,
            (uint)Math.Round(Math.Clamp(x, 0, screenWidth - 1) * 65535.0
                             / (screenWidth - 1)),
            (uint)Math.Round(Math.Clamp(y, 0, screenHeight - 1) * 65535.0
                             / (screenHeight - 1)),
            0, IntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, IntPtr extra);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy,
                                           uint data, IntPtr extra);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;

    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseMoveAbsolute = 0x0001 | 0x8000;
    private const uint KeyUp = 0x0002;
    private const byte VkControl = 0x11;
    private const byte VkA = 0x41;
    // The two zoom keys the command catalog prints on its View rows. OemPlus is the
    // =/+ key, which is what a ⌘+ gesture is on a US layout.
    private const byte VkOemPlus = 0xBB;
    private const byte VkD0 = 0x30;

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr extra);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr window, StringBuilder text, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr window, StringBuilder name, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageW(IntPtr window, uint message,
                                              IntPtr wParam, string text);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr window, uint message,
                                              IntPtr wParam, IntPtr lParam);

    // WM_CLOSE, for the title-bar ✕ the harness posts when the UIA close request
    // itself never lands (see RequestCloseAndConfirm).
    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr window, uint message,
                                            IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // BM_CLICK, for the dialog button that carries no InvokePattern (see PressButton).
    private const uint BmClick = 0x00F5;

    private const uint WmSetText = 0x000C;
    private const uint WmChar = 0x0102;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmClose = 0x0010;
    private const int VkReturn = 0x0D;
    private const int VkDown = 0x28;
    private const int VkEscape = 0x1B;

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr extra);

    private static void Dump(Process process)
    {
        try
        {
            Console.Error.WriteLine(
                $"  the app {(process.HasExited ? "exited" : "is running")} (pid {process.Id})");
            Console.Error.WriteLine("  win32 windows:");
            EnumWindows((window, _) =>
            {
                var text = new StringBuilder(256);
                GetWindowTextW(window, text, text.Capacity);
                GetWindowThreadProcessId(window, out var pid);
                Console.Error.WriteLine(
                    $"    pid {pid} visible={IsWindowVisible(window)} '{text}'");
                return true;
            }, IntPtr.Zero);
            Console.Error.WriteLine("  windows:");
            foreach (AutomationElement window in AutomationElement.RootElement.FindAll(
                         TreeScope.Children,
                         new PropertyCondition(AutomationElement.ControlTypeProperty,
                                               ControlType.Window)))
            {
                Console.Error.WriteLine(
                    $"    pid {window.Current.ProcessId}: '{window.Current.Name}'");
            }
            var own = AutomationElement.RootElement.FindFirst(
                TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id));
            var handles = VisibleWindows(process.Id);
            if (own is null && handles.Count > 0)
            {
                own = AutomationElement.FromHandle(handles[0]);
            }
            if (own is null)
            {
                return;
            }
            Console.Error.WriteLine("  buttons:");
            foreach (AutomationElement button in own.FindAll(
                         TreeScope.Descendants,
                         new PropertyCondition(AutomationElement.ControlTypeProperty,
                                               ControlType.Button)))
            {
                Console.Error.WriteLine($"    '{button.Current.Name}' " +
                                        $"[{button.Current.AutomationId}] " +
                                        $"enabled={button.Current.IsEnabled}");
            }
            // Windows 17/18 hid the commit control behind the Button-only filter
            // above: the probe shows it as ControlType.Pane (class 'Button', id
            // '1'). This diagnostic lists every descendant carrying the picker's
            // commit id or an Open/Save name (with or without the accelerator
            // ampersand), with the four fields that pin its shape, so a future
            // failure is self-diagnosing. Failure path only; nothing else in the
            // dump changes.
            Console.Error.WriteLine(
                "  commit candidates (id '1' or name Open/Save, any type):");
            var commitCondition = new OrCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty, "1"),
                new PropertyCondition(AutomationElement.NameProperty, "Open"),
                new PropertyCondition(AutomationElement.NameProperty, "&Open"),
                new PropertyCondition(AutomationElement.NameProperty, "Save"),
                new PropertyCondition(AutomationElement.NameProperty, "&Save"));
            // One OrCondition walk: every element is returned at most once.
            foreach (AutomationElement candidate in
                     own.FindAll(TreeScope.Descendants, commitCondition))
            {
                Console.Error.WriteLine(
                    $"    type={candidate.Current.ControlType.ProgrammaticName} " +
                    $"class='{candidate.Current.ClassName}' " +
                    $"id='{candidate.Current.AutomationId}' " +
                    $"name='{candidate.Current.Name}'");
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"  the dump failed: {error.Message}");
        }
    }

    private static void Ok(string message) => Console.WriteLine($"  ok {message}");
}
