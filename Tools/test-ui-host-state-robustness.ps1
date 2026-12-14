# Focused regression test for the run-state robustness of the UI harness
# Windows/RetouchStudio.UiTests/Program.cs (defects C10 and C11).
#
# Why this file exists
# --------------------
# Two failures in the Windows build chain were both traced to the harness
# depending on state the machine happened to be in, rather than on the app:
#
# C10 - window order. The drop mode presses the mouse on a small helper window
#       and releases it over the app's canvas, so the release is delivered to
#       whichever window owns that pixel. On Windows 10.0.26300 (the host this
#       migration is being finished on) another process's full-screen window sat
#       over the canvas, and the mode failed with a message that pointed at the
#       app's drop handler instead:
#
#         UI CHECK FAILED: the drag left the preview: (550,498) is not over the
#         app; the window is 78,78,1280,840
#
#       Raising the app from the harness process was measured as ineffective
#       (evidence-windows/eng-ui-10-raise-probe.ps1, eng-ui-10-blocker-probe.ps1
#       and the RAISEPROBE lines quoted in eng-ui-07-ui-dialog-fix.md):
#         * SetForegroundWindow(app) left the canvas owned by another pid for 5 s.
#         * SetWindowPos(app, HWND_TOPMOST, SWP_NOSIZE|NOMOVE|NOACTIVATE) returned
#           True while the app's WS_EX_TOPMOST bit stayed clear and the pixel
#           stayed foreign, because the harness is not the owner of that window.
#         * An always-on-top app window is wrong for the other modes too: it
#           covers the desktop their UI Automation reads walk.
#         * window.SetFocus() on the app's own automation element - executed by
#           the app's UI thread - flipped the canvas point from foreign to the
#           app's with the window rectangle unchanged.
#
# C11 - file state. Tools/build-windows.ps1 passes fixed output names under the
#       runner temp directory, so the second run on one machine finds the first
#       run's files there. The Save Project dialog then answered
#
#         'C:\...\retouchstudio-ui-project.retouch' already exists.
#         Do you want to replace it?
#
#       and stayed open, which read as a hung save (second full -RequireMsi
#       chain, evidence-windows/eng-ui-08-require-msi.log). The byte check that
#       follows could also have been satisfied by the older file. The mode must
#       remove its own destination first.
#
# Both behaviours depend on the desktop and the temp directory, so they cannot be
# asserted offline; what this file guards is the shape of the code that produces
# them, and that the failures name the real owner when they do happen.
#
# Requirements
# ------------
# Windows PowerShell 5.1 or later. Nothing is launched: every case reads source
# text, so this suite runs offline and deterministically. The behavioural proof
# is Tools/build-windows.ps1 itself: drop passed 6 times in a row on the
# obstructed desktop and project passed twice in a row with a seeded stale file.
#
# Usage
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools/test-ui-host-state-robustness.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools/test-ui-host-state-robustness.ps1 `
#       -ProgramCsPath <path to another copy of Program.cs>
#
# Exit code 0 = every case passed. Exit code 1 = at least one case failed.

[CmdletBinding()]
param(
    [string] $ProgramCsPath = $null
)

$ErrorActionPreference = 'Stop'

# $PSScriptRoot is not populated while param() defaults are evaluated under
# Windows PowerShell 5.1, so the default path is resolved here.
$ScriptRoot = $PSScriptRoot
if (-not $ScriptRoot) {
    $ScriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
}
if (-not $ProgramCsPath) {
    $RepoRoot = Split-Path -Parent $ScriptRoot
    $ProgramCsPath = Join-Path $RepoRoot 'Windows\RetouchStudio.UiTests\Program.cs'
}

$script:Passed = 0
$script:Failed = 0
$script:FailureDetails = @()

function Report-Ok {
    param([string] $Name, [string] $Detail = '')
    $script:Passed = $script:Passed + 1
    if ($Detail) {
        Write-Host ("ok   " + $Name + " - " + $Detail)
    } else {
        Write-Host ("ok   " + $Name)
    }
}

function Report-Bad {
    param([string] $Name, [string] $Detail)
    $script:Failed = $script:Failed + 1
    $script:FailureDetails += ($Name + ": " + $Detail)
    Write-Host ("BAD  " + $Name + " - " + $Detail)
}

function Assert-True {
    param([bool] $Condition, [string] $Message)
    if (-not $Condition) { throw $Message }
}

# Contains() is a literal match, so parentheses and $ in these needles are safe.
function Assert-Has {
    param([string] $Haystack, [string] $Needle, [string] $Where)
    Assert-True ($Haystack.Contains($Needle)) ("$Where does not contain '" + $Needle + "'")
}

function Assert-HasNot {
    param([string] $Haystack, [string] $Needle, [string] $Where)
    Assert-True (-not $Haystack.Contains($Needle)) ("$Where still contains '" + $Needle + "'")
}

function Count-Of {
    param([string] $Haystack, [string] $Needle)
    $count = 0
    $at = $Haystack.IndexOf($Needle)
    while ($at -ge 0) {
        $count = $count + 1
        $at = $Haystack.IndexOf($Needle, $at + $Needle.Length)
    }
    return $count
}

# IndexOf that fails loudly: an ordering case must not pass because a needle was
# absent, which IndexOf would report as -1 and compare as "before everything".
function Get-Position {
    param([string] $Haystack, [string] $Needle, [string] $Where)
    $at = $Haystack.IndexOf($Needle)
    Assert-True ($at -ge 0) ($Where + " does not contain '" + $Needle + "'")
    return $at
}

# The method text between a signature and its closing brace, found by brace
# matching. Callers pin the result with Assert-Has so a truncated extraction
# cannot pass a case vacuously.
function Get-CsharpMember {
    param([string] $Text, [string] $Signature)
    $start = $Text.IndexOf($Signature)
    if ($start -lt 0) { return $null }
    $open = $Text.IndexOf('{', $start)
    if ($open -lt 0) { return $null }
    $depth = 0
    for ($i = $open; $i -lt $Text.Length; $i++) {
        $ch = $Text[$i]
        if ($ch -eq '{') { $depth = $depth + 1 }
        elseif ($ch -eq '}') {
            $depth = $depth - 1
            if ($depth -eq 0) { return $Text.Substring($start, $i - $start + 1) }
        }
    }
    return $null
}

# ---------------------------------------------------------------------------
# Load the harness source and extract the two modes. Line endings are normalised
# to \n so the extraction helpers behave the same on a checkout made with or
# without autocrlf.
# ---------------------------------------------------------------------------
$script:Source = $null
$script:Drop = $null
$script:Project = $null
try {
    Assert-True (Test-Path -LiteralPath $ProgramCsPath) ("Program.cs not found: " + $ProgramCsPath)
    $script:Source = (Get-Content -LiteralPath $ProgramCsPath -Raw) -replace "`r`n", "`n"
    $dropSignature = 'private static void RunDrop(Process process, string photo, string output)'
    Assert-True ((Count-Of $script:Source $dropSignature) -eq 1) `
        ('expected exactly one RunDrop definition, found ' + (Count-Of $script:Source $dropSignature))
    $script:Drop = Get-CsharpMember $script:Source $dropSignature
    Assert-True ($null -ne $script:Drop) 'the drop mode could not be extracted'
    Assert-True ($script:Drop.Length -ge 4000) `
        ('extracted drop mode is only ' + $script:Drop.Length + ' characters; extraction looks truncated')
    $projectSignature = 'private static void RunProject(Process process, string app, string photo,'
    Assert-True ((Count-Of $script:Source $projectSignature) -eq 1) `
        ('expected exactly one RunProject definition, found ' + (Count-Of $script:Source $projectSignature))
    $script:Project = Get-CsharpMember $script:Source $projectSignature
    Assert-True ($null -ne $script:Project) 'the project mode could not be extracted'
    Assert-True ($script:Project.Length -ge 2000) `
        ('extracted project mode is only ' + $script:Project.Length + ' characters; extraction looks truncated')
    Report-Ok 'harness-source-loaded' ('chars=' + $script:Source.Length +
        ' drop_chars=' + $script:Drop.Length + ' project_chars=' + $script:Project.Length +
        ' path=' + $ProgramCsPath)
} catch {
    Report-Bad 'harness-source-loaded' $_.Exception.Message
}
if ($null -eq $script:Drop -or $null -eq $script:Project) {
    Write-Host ''
    Write-Host ('UI HOST STATE ROBUSTNESS TEST: FAIL (' + $script:Failed + ' cases)')
    exit 1
}

# ---------------------------------------------------------------------------
# Case 1 - the app raises itself through its own automation provider.
#
# SetFocus on the app's window element is the only measured route that wins the
# canvas pixel from another process's window on this host. A window that refuses
# the request must say so; the canvas check below then decides.
# ---------------------------------------------------------------------------
try {
    Assert-Has $script:Drop 'window.SetFocus();' 'the drop mode'
    Assert-Has $script:Drop 'catch (Exception notFocusable)' 'the drop mode focus request'
    Assert-Has $script:Drop 'refused the focus request' 'the drop mode focus catch'
    Report-Ok 'drop-asks-the-app-to-take-the-focus' 'focus request, reported and not swallowed'
} catch {
    Report-Bad 'drop-asks-the-app-to-take-the-focus' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 2 - the focus request precedes the drag, and nothing reorders windows
# from outside the app.
#
# The raise is only useful before the button goes down, and the foreign
# SetWindowPos route was measured to return True without effect: leaving it in
# would make a future reader believe the z-order was handled.
# ---------------------------------------------------------------------------
try {
    $focusAt = Get-Position $script:Drop 'window.SetFocus();' 'the drop mode'
    $downAt = Get-Position $script:Drop 'mouse_event(MouseLeftDown, 0, 0, 0, IntPtr.Zero);' `
        'the drop mode'
    Assert-True ($focusAt -lt $downAt) 'the focus request happens after the button goes down'
    # Code needles, not prose: the comment above the focus request names the
    # ineffective route on purpose, so a bare 'SetWindowPos(' would match it.
    foreach ($needle in @('SetWindowPos(mainHandle', 'SetWindowPos(helperHandle',
                          'HwndTopmost', 'HwndNotTopmost', 'BringWindowToTop',
                          'ShowWindow(')) {
        Assert-HasNot $script:Drop $needle 'the drop mode'
    }
    Assert-HasNot $script:Source 'private static extern bool SetWindowPos' `
        'the harness (the ineffective route must not stay declared)'
    Report-Ok 'app-raises-itself-before-the-button-goes-down' ('focus at ' + $focusAt +
        ', button down at ' + $downAt + ', no foreign reordering')
} catch {
    Report-Bad 'app-raises-itself-before-the-button-goes-down' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 3 - the canvas is proven to be the app's before and after the drag.
#
# One point is computed once (arrival) and checked on both sides of the gesture:
# before the press so a covered canvas fails as a window-order fact, and after
# the pointer arrives so a canvas lost mid-drag still fails.
# ---------------------------------------------------------------------------
try {
    Assert-Has $script:Drop 'var arrival = new NativePoint' 'the drop mode'
    Assert-True ((Count-Of $script:Drop 'var arrival = new NativePoint') -eq 1) `
        'the arrival point must be computed once and reused, not recomputed per check'
    $downAt = Get-Position $script:Drop 'mouse_event(MouseLeftDown, 0, 0, 0, IntPtr.Zero);' `
        'the drop mode'
    $beforeAt = Get-Position $script:Drop `
        'WaitFor(() => PointBelongsToProcess(arrival, process.Id)' 'the drop mode'
    Assert-True ($beforeAt -lt $downAt) 'the canvas is not proven before the button goes down'
    $afterAt = Get-Position $script:Drop 'if (!PointBelongsToProcess(arrival, process.Id))' `
        'the drop mode'
    Assert-True ($afterAt -gt $downAt) 'the arrival check runs before the drag, not after'
    Assert-True ((Count-Of $script:Drop 'PointBelongsToProcess(arrival, process.Id)') -eq 2) `
        ('both canvas checks are expected, found ' +
         (Count-Of $script:Drop 'PointBelongsToProcess(arrival, process.Id)'))
    Report-Ok 'canvas-ownership-is-proven-on-both-sides-of-the-drag' `
        ('before at ' + $beforeAt + ', after at ' + $afterAt)
} catch {
    Report-Bad 'canvas-ownership-is-proven-on-both-sides-of-the-drag' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 4 - both window-order failures name the window and pid that own the point
#
# The original failure text ("is not over the app; the window is 78,78,1280,840")
# sent three investigations towards the app's drop handler. The rectangle of the
# app window is not the cause of a covered canvas; the owner of that pixel is.
# ---------------------------------------------------------------------------
try {
    Assert-Has $script:Drop "is not the app's before the " 'the pre-drag failure message'
    Assert-True ((Count-Of $script:Drop 'the window there is 0x') -eq 2) `
        ('both failures should name the owning window, found ' +
         (Count-Of $script:Drop 'the window there is 0x'))
    Assert-True ((Count-Of $script:Drop 'owned by pid') -eq 2) `
        ('both failures should name the owning pid, found ' +
         (Count-Of $script:Drop 'owned by pid'))
    Assert-Has $script:Drop 'the drag left the preview:' 'the post-drag failure message'
    Assert-Has $script:Drop 'GetWindowThreadProcessId(blocker, out var blockerOwner);' `
        'the pre-drag failure'
    Assert-Has $script:Drop 'GetWindowThreadProcessId(left, out var leftOwner);' `
        'the post-drag failure'
    Report-Ok 'both-window-order-failures-name-the-owner' 'window handle and pid in each message'
} catch {
    Report-Bad 'both-window-order-failures-name-the-owner' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 5 - the helper window keeps the band the press point needs
#
# The app is raised into the normal band by its own focus request; the helper
# stays topmost so the press lands on it while the canvas underneath is the
# app's. Losing Topmost here would move the failure to the press-point check.
# ---------------------------------------------------------------------------
try {
    Assert-True ((Count-Of $script:Drop 'Topmost = true,') -eq 1) `
        ('the helper window is expected to be created topmost once, found ' +
         (Count-Of $script:Drop 'Topmost = true,'))
    Assert-Has $script:Drop "if (under != helperHandle)" 'the drop mode'
    Assert-Has $script:Drop 'under the press point' 'the press-point failure message'
    Report-Ok 'helper-keeps-the-topmost-press-band' 'topmost helper, press point asserted'
} catch {
    Report-Bad 'helper-keeps-the-topmost-press-band' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 6 - the project mode removes its own destination before typing it
#
# Build-windows.ps1 passes a fixed name, so an earlier run's project is usually
# there. The delete must happen before the name is committed (that is what makes
# the dialog offer the replace prompt) and it must cover only that destination.
# ---------------------------------------------------------------------------
try {
    Assert-Has $script:Project 'if (File.Exists(project))' 'the project mode'
    Assert-Has $script:Project 'File.Delete(project);' 'the project mode'
    $deleteAt = Get-Position $script:Project 'File.Delete(project);' 'the project mode'
    $typeAt = Get-Position $script:Project 'SetFileName(saveDialog, project)' 'the project mode'
    Assert-True ($deleteAt -lt $typeAt) 'the stale project is removed after the name is typed'
    Assert-True ((Count-Of $script:Project 'File.Delete(') -eq 1) `
        ('only the project destination should be deleted, found ' +
         (Count-Of $script:Project 'File.Delete('))
    Report-Ok 'project-mode-is-hermetic-onto-its-fixed-name' ('delete at ' + $deleteAt +
        ', name typed at ' + $typeAt)
} catch {
    Report-Bad 'project-mode-is-hermetic-onto-its-fixed-name' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 7 - the instrumentation used to attribute these defects is not shipped.
#
# The raise comparison was measured by adding RAISEPROBE lines and a temporary
# maximise/topmost path to RunDrop. They made every mode's output unreadable and
# left the app maximized for later modes, so they belong in evidence, not here.
# ---------------------------------------------------------------------------
try {
    foreach ($needle in @('RAISEPROBE', 'OwnsCanvas', 'probedRect', 'CanvasOf',
                          'SetWindowVisualState(WindowVisualState.Minimized)', 'PROBE ')) {
        Assert-HasNot $script:Source $needle 'the UI harness'
    }
    Report-Ok 'no-raise-instrumentation-left-in-harness' 'probe needles all absent'
} catch {
    Report-Bad 'no-raise-instrumentation-left-in-harness' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Summary
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host ('   passed: ' + $script:Passed + '   failed: ' + $script:Failed)
if ($script:Failed -gt 0) {
    foreach ($line in $script:FailureDetails) { Write-Host ('   - ' + $line) }
    Write-Host 'UI HOST STATE ROBUSTNESS TEST: FAIL'
    exit 1
}
Write-Host 'UI HOST STATE ROBUSTNESS TEST: PASS'
exit 0
