# Focused regression test for the common-dialog default-button selection in
# Windows/RetouchStudio.UiTests/Program.cs (defect C9).
#
# Why this file exists
# --------------------
# PressDefaultButton used to find the dialog's default control with
#     AndCondition(ControlType == Button, AutomationId == "1")
# and then press it with a hard InvokePattern cast. Measured on Windows
# 10.0.26300 (the host this migration is being finished on), the UI Automation
# provider for the common item dialog exposes its default push button as
# ControlType.Pane while the Win32 child is still class 'Button' with control
# id 1, and that Pane carries no control pattern at all. Both halves of the old
# code were therefore wrong here: the lookup could not find the button, and the
# press could not have clicked it. The same dialog shown by a process that is
# not this app reproduces it, so the exposure belongs to the OS provider, not to
# RetouchStudio (evidence-windows/eng-ui-01-probe-dialog.log,
# eng-ui-03-osdialog-probe.log).
#
# Dropping the ControlType filter alone is NOT a fix: the items of the dialog's
# folder pane use their list index as AutomationId, so '1' also matches a
# ListItem named after whatever folder is first in the user's sidebar, and that
# ListItem does support InvokePattern. A lookup keyed only on the id would
# silently act on a folder row. ClassName is the discriminator that separates
# the button from those decoys.
#
# What this suite guards
# ----------------------
#   * the selection predicate accepts the shapes that are really the default
#     button, on both the classic provider and the Pane-typed one
#   * it rejects the folder-pane ListItem decoy, the non-default button
#     (control id 2 = Cancel), a disabled button and an element with no class
#   * a mutant that drops the class guard DOES accept the decoy, so the
#     rejecting cases above have teeth and cannot pass vacuously
#   * PressDefaultButton consults the predicate and presses through the helper
#     that falls back to BM_CLICK, so a pattern-less button is still pressed
#   * BM_CLICK is the documented 0x00F5, not a typo that would no-op the press
#   * the three dialog presses that were name-lookup plus raw cast (the batch
#     photo picker and the two folder pickers) now use the same selection and the
#     same pattern-less press, because they are the same control and can be
#     exposed the same way
#   * the extracted predicate stays inside the C# subset Windows PowerShell 5.1
#     can compile, because this suite compiles it verbatim
#   * no temporary diagnostic code (the probe used to attribute the defect) is
#     left in the harness
#
# Requirements
# ------------
# Windows PowerShell 5.1 or later. Nothing is launched: the predicate is pure,
# so every case here runs offline and deterministically. The behavioural proof
# is the UI Automation step of Tools/build-windows.ps1 itself.
#
# Usage
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools/test-ui-dialog-default-button.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools/test-ui-dialog-default-button.ps1 `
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

# The $Window characters immediately before / after one occurrence of $Anchor.
# A call site is pinned by what sits next to its error message, so a site that
# is moved or reworded fails loudly instead of being skipped.
function Get-BeforeAnchor {
    param([string] $Text, [int] $At, [int] $Window)
    $start = [math]::Max(0, $At - $Window)
    return $Text.Substring($start, $At - $start)
}

function Get-AfterAnchor {
    param([string] $Text, [int] $At, [int] $Window)
    $from = $At
    $span = [math]::Min($Window, $Text.Length - $from)
    return $Text.Substring($from, $span)
}

# ---------------------------------------------------------------------------
# Load the harness source. Line endings are normalised to \n so the extraction
# helpers behave the same on a checkout made with or without autocrlf.
# ---------------------------------------------------------------------------
$script:Source = $null
try {
    Assert-True (Test-Path -LiteralPath $ProgramCsPath) ("Program.cs not found: " + $ProgramCsPath)
    $script:Source = (Get-Content -LiteralPath $ProgramCsPath -Raw) -replace "`r`n", "`n"
    $signatureCount = Count-Of $script:Source `
        'private static void PressDefaultButton(AutomationElement dialog, params string[] names)'
    Assert-True ($signatureCount -eq 1) `
        ('expected exactly one PressDefaultButton definition, found ' + $signatureCount)
    Report-Ok 'harness-source-loaded' ('chars=' + $script:Source.Length + ' path=' + $ProgramCsPath)
} catch {
    Report-Bad 'harness-source-loaded' $_.Exception.Message
}
if ($script:Source -is [string] -and $script:Source.Length -eq 0) { $script:Source = $null }
if ($null -eq $script:Source) {
    Write-Host ''
    Write-Host ('UI DIALOG DEFAULT BUTTON TEST: FAIL (' + $script:Failed + ' cases)')
    exit 1
}

# ---------------------------------------------------------------------------
# Case 1 - the attribution probe must not survive into the harness.
#
# The defect was diagnosed by instrumenting PressDefaultButton with a UIA tree
# dump. That code reads the whole dialog subtree and prints; keeping it in the
# shipped harness would slow every mode and bury the real output.
# ---------------------------------------------------------------------------
try {
    foreach ($needle in @('ProbeDialog', 'RET_STUDIO_UI_PROBE', 'TRACE press route=',
                          'BmGetState', 'EnumChildWindows', 'PROBE ')) {
        Assert-HasNot $script:Source $needle 'the UI harness'
    }
    Report-Ok 'no-diagnostic-code-left-in-harness' 'probe, trace and temp P/Invoke needles all absent'
} catch {
    Report-Bad 'no-diagnostic-code-left-in-harness' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 2 - the selection predicate is present, extractable and pinned.
#
# The anchors are comments in Program.cs. A renamed, moved or truncated
# predicate must fail loudly here instead of yielding an empty body that still
# prints a green verdict.
# ---------------------------------------------------------------------------
$script:PredicateText = $null
$script:PredicateMethod = $null
try {
    $begin = '// begin-default-button-selection'
    $endMarker = '// end-default-button-selection'
    Assert-True ((Count-Of $script:Source $begin) -eq 1) 'the begin anchor is not unique'
    Assert-True ((Count-Of $script:Source $endMarker) -eq 1) 'the end anchor is not unique'
    $from = $script:Source.IndexOf($begin)
    $to = $script:Source.IndexOf($endMarker, $from)
    Assert-True ($to -gt $from) 'the end anchor precedes the begin anchor'
    $script:PredicateText = $script:Source.Substring($from, $to - $from)
    Assert-True ($script:PredicateText.Length -ge 300) `
        ('extracted predicate is only ' + $script:PredicateText.Length + ' characters; extraction looks truncated')
    Assert-Has $script:PredicateText 'private static bool IsDefaultPushButton(string automationId, string className,' `
        'the extracted predicate'
    foreach ($needle in @('"1"', '"Button"', 'isEnabled')) {
        Assert-Has $script:PredicateText $needle 'the extracted predicate'
    }
    $script:PredicateMethod = Get-CsharpMember $script:PredicateText `
        'private static bool IsDefaultPushButton'
    Assert-True ($null -ne $script:PredicateMethod) 'the predicate method itself could not be extracted'
    # Behaviour, not layout: the three clauses the decision is made of. A file-level
    # mutant that drops the class clause is caught by the rejecting case below rather
    # than by a literal here, which is the point of the predicate being pure.
    foreach ($clause in @('automationId == "1"', 'className == "Button"', 'isEnabled')) {
        Assert-Has $script:PredicateMethod $clause 'the predicate body'
    }
    Report-Ok 'predicate-is-extractable-and-pinned' ('chars=' + $script:PredicateText.Length)
} catch {
    Report-Bad 'predicate-is-extractable-and-pinned' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 3 - the predicate stays inside the C# subset PowerShell 5.1 can compile.
#
# This suite feeds the extracted text to Add-Type using the in-box compiler,
# which predates C# 7. Patterns the harness uses elsewhere (is null, tuples)
# would make this test fail for a reason that has nothing to do with the defect,
# so the restriction is enforced rather than remembered.
# ---------------------------------------------------------------------------
try {
    Assert-True ($null -ne $script:PredicateMethod) 'no predicate method body to inspect'
    foreach ($needle in @('is null', 'is not null', 'record ', 'ValueTuple', 'switch {')) {
        Assert-HasNot $script:PredicateMethod $needle 'the predicate body'
    }
    Report-Ok 'predicate-is-ps51-compilable-style' 'no C# 7+ syntax in the extracted method'
} catch {
    Report-Bad 'predicate-is-ps51-compilable-style' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Compile helpers.
#
# The extracted member is `private static`; the wrapper class is what makes it
# callable from script. The rewrite is mechanical and does not touch the body,
# and the assertion below is what guarantees a silent no-op rewrite cannot turn
# the whole suite green.
# ---------------------------------------------------------------------------
function Compile-Predicate {
    param([string] $ClassName, [string] $Body)
    $member = $Body -replace 'private static bool IsDefaultPushButton',
                             'public static bool IsDefaultPushButton'
    Assert-True ($member.Contains('public static bool IsDefaultPushButton')) `
        'the visibility rewrite did not apply; the compiled type would expose nothing'
    $wrapped = "using System;`npublic static class " + $ClassName + " {`n" + $member + "`n}`n"
    $null = Add-Type -TypeDefinition $wrapped -Language CSharp -Verbose:$false
}

# ---------------------------------------------------------------------------
# Cases 4 and 5 - the shapes, both of which were measured, not imagined.
#
# 'classic default button'   is what the common dialog exposes on CI's
#                            Windows Server 2025 runner (and what Cancel looks
#                            like on this host).
# 'pane default button'      is the same control id 1, class 'Button', on
#                            Windows 10.0.26300, which UIA types as Pane.
# 'folder pane ListItem'     is the first row of the dialog's navigation pane;
#                            its AutomationId is its index, so '1' matches it,
#                            and it supports InvokePattern. Its name depends on
#                            the user's folders, which is why a fix must not
#                            depend on the id alone.
# ---------------------------------------------------------------------------
$acceptCases = @(
    @{ name = 'classic default button'; id = '1'; class = 'Button'; enabled = $true },
    @{ name = 'pane-typed default button'; id = '1'; class = 'Button'; enabled = $true }
)
$rejectCases = @(
    @{ name = 'folder pane list item'; id = '1'; class = 'UIItem'; enabled = $true },
    @{ name = 'cancel button (control id 2)'; id = '2'; class = 'Button'; enabled = $true },
    @{ name = 'help button (named id)'; id = 'HelpButton'; class = 'Button'; enabled = $true },
    @{ name = 'disabled default button'; id = '1'; class = 'Button'; enabled = $false },
    @{ name = 'classless element'; id = '1'; class = ''; enabled = $true },
    @{ name = 'file-name editor'; id = '1001'; class = 'Edit'; enabled = $true }
)
$script:Compiled = $false
try {
    Assert-True ($null -ne $script:PredicateText) 'no predicate text to compile'
    $null = Compile-Predicate -ClassName 'DefaultButtonProbe' -Body $script:PredicateText
    $script:Compiled = $true
    # The two accepted shapes are the same inputs on purpose: ControlType is the only
    # thing that differs between the classic provider and the Pane-typed one, and the
    # predicate deliberately does not take it. That is also asserted structurally, on
    # the method text, because the explanatory comment above it names ControlType.
    Assert-HasNot $script:PredicateMethod 'ControlType' 'the predicate body'
    $acceptDetail = @()
    foreach ($case in $acceptCases) {
        $verdict = [DefaultButtonProbe]::IsDefaultPushButton($case.id, $case.class, $case.enabled)
        Assert-True ($verdict -eq $true) ("expected acceptance for '" + $case.name + "'")
        $acceptDetail += $case.name
    }
    Report-Ok 'predicate-accepts-real-default-buttons' ($acceptDetail -join ' + ')
} catch {
    Report-Bad 'predicate-accepts-real-default-buttons' $_.Exception.Message
}

try {
    Assert-True ($script:Compiled) 'the predicate is not compiled'
    $rejected = @()
    foreach ($case in $rejectCases) {
        $verdict = [DefaultButtonProbe]::IsDefaultPushButton($case.id, $case.class, $case.enabled)
        Assert-True ($verdict -eq $false) ("expected rejection for '" + $case.name + "'")
        $rejected += $case.name
    }
    Report-Ok 'predicate-rejects-id-collisions-and-non-defaults' ($rejected -join ', ')
} catch {
    Report-Bad 'predicate-rejects-id-collisions-and-non-defaults' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 6 - sensitivity: the mutant that trusts the id alone must accept a decoy.
#
# Without this case, a predicate that simply returned $true for everything would
# pass cases 4 and 5 in part and the rejecting case would be unproven. The
# mutation is asserted to have applied before it is judged.
# ---------------------------------------------------------------------------
try {
    $needle = 'className == "Button" && '
    Assert-Has $script:PredicateText $needle 'the extracted predicate'
    $mutant = $script:PredicateText.Replace($needle, '')
    Assert-True ($mutant -ne $script:PredicateText) 'the class guard could not be removed; mutation is a no-op'
    $null = Compile-Predicate -ClassName 'DefaultButtonMutant' -Body $mutant
    $decoy = [DefaultButtonMutant]::IsDefaultPushButton('1', 'UIItem', $true)
    Assert-True ($decoy -eq $true) `
        'the id-only mutant still rejected the ListItem, so the rejecting case proves nothing'
    $cancel = [DefaultButtonMutant]::IsDefaultPushButton('2', 'Button', $true)
    Assert-True ($cancel -eq $false) 'the mutant accepted control id 2, which is not the default'
    Report-Ok 'mutant-trusting-id-alone-accepts-the-listitem-decoy' 'class guard is load-bearing'
} catch {
    Report-Bad 'mutant-trusting-id-alone-accepts-the-listitem-decoy' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 7 - PressDefaultButton consults the predicate and the pattern-less press.
#
# The old ControlType conjunction is the defect; if it returns, the id lookup is
# blind again on a Pane-typed provider.
# ---------------------------------------------------------------------------
try {
    $press = Get-CsharpMember $script:Source `
        'private static void PressDefaultButton(AutomationElement dialog, params string[] names)'
    Assert-True ($null -ne $press) 'PressDefaultButton could not be extracted'
    Assert-True ($press.Length -ge 400) ('extracted PressDefaultButton is only ' + $press.Length + ' characters')
    Assert-Has $press 'FindDefaultButton(dialog)' 'PressDefaultButton'
    Assert-Has $press 'PressButton(button)' 'PressDefaultButton'
    Assert-Has $press 'button = FindButton(dialog, name)' 'PressDefaultButton'
    Assert-Has $press "the dialog has no '" 'PressDefaultButton'
    Assert-HasNot $press 'ControlType.Button' 'PressDefaultButton'
    Assert-HasNot $press 'Invoke(button)' 'PressDefaultButton'
    Report-Ok 'press-default-button-selects-by-id-and-class' ('chars=' + $press.Length)
} catch {
    Report-Bad 'press-default-button-selects-by-id-and-class' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 8 - the press helper still has both routes and still fails loudly.
#
# Invoke alone cannot press a pattern-less Pane; BM_CLICK alone would be wrong
# for a provider that offers InvokePattern; no route at all must throw rather
# than report success on a button that was never clicked.
# ---------------------------------------------------------------------------
try {
    $helper = Get-CsharpMember $script:Source 'private static void PressButton(AutomationElement button)'
    Assert-True ($null -ne $helper) 'PressButton could not be extracted'
    Assert-Has $helper 'TryGetCurrentPattern(InvokePattern.Pattern' 'PressButton'
    Assert-Has $helper 'invoke.Invoke()' 'PressButton'
    Assert-Has $helper 'NativeWindowHandle' 'PressButton'
    Assert-Has $helper 'handle == IntPtr.Zero' 'PressButton'
    Assert-Has $helper 'SendMessageW(handle, BmClick, IntPtr.Zero, IntPtr.Zero)' 'PressButton'
    Assert-Has $helper 'exposes no InvokePattern and has no window handle' 'PressButton'
    Report-Ok 'press-button-has-invoke-and-bm-click-routes' ('chars=' + $helper.Length)
} catch {
    Report-Bad 'press-button-has-invoke-and-bm-click-routes' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 9 - BM_CLICK is the documented value.
#
# A typo in the message number sends some other message, which usually does
# nothing: the dialog would stay open and the failure would surface as a timeout
# far from its cause.
# ---------------------------------------------------------------------------
try {
    $match = [regex]::Match($script:Source, 'private const uint BmClick = 0x([0-9A-Fa-f]+);')
    Assert-True ($match.Success) 'no BmClick constant found in the harness'
    $value = [Convert]::ToInt32($match.Groups[1].Value, 16)
    Assert-True ($value -eq 245) ('BmClick is 0x' + $match.Groups[1].Value + ' (' + $value +
        '), BM_CLICK is 0x00F5 (245)')
    Report-Ok 'bm-click-constant-is-correct' '0x00F5 = 245'
} catch {
    Report-Bad 'bm-click-constant-is-correct' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 10 - every dialog press goes through the id-and-class selection.
#
# Three sites used to look a common-dialog button up by NAME and press it with the
# raw InvokePattern cast (the multi-photo picker and the two folder pickers). On a
# Pane-typed provider the name lookup is exactly as blind as the old default-button
# lookup was, and the cast cannot press the button either, so each of them must try
# the id-and-class selection first and press through the pattern-less fallback.
# Anchoring on the message each site throws keeps this honest if a site is deleted
# or reworded; the selection sits before the message and the press after it.
# ---------------------------------------------------------------------------
try {
    $sites = @(
        @{ anchor = 'the photo picker has no Open button'; before = 700; after = 200 },
        @{ anchor = 'the folder picker has no Select Folder button'; before = 700; after = 200 }
    )
    $checked = @()
    foreach ($site in $sites) {
        $cursor = 0
        $hits = 0
        while ($true) {
            $found = $script:Source.IndexOf($site.anchor, $cursor)
            if ($found -lt 0) { break }
            $label = 'dialog press site ' + $site.anchor + ' #' + ($hits + 1)
            $head = Get-BeforeAnchor $script:Source $found $site.before
            $tail = Get-AfterAnchor $script:Source $found $site.after
            Assert-Has $head 'FindDefaultButton(' ($label + ' selection')
            Assert-Has $tail 'PressButton(' ($label + ' press')
            Assert-HasNot $tail 'Invoke(' ($label + ' still casts to InvokePattern')
            $hits = $hits + 1
            $cursor = $found + $site.anchor.Length
        }
        Assert-True ($hits -gt 0) ('dialog press site "' + $site.anchor + '" is gone')
        $checked += ($site.anchor + ' x' + $hits)
    }
    Assert-True ((Count-Of $script:Source 'the folder picker has no Select Folder button') -eq 2) `
        'both folder picker press sites are expected (batch and folder modes)'
    Report-Ok 'all-dialog-press-sites-use-id-and-class-selection' ($checked -join '; ')
} catch {
    Report-Bad 'all-dialog-press-sites-use-id-and-class-selection' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Summary
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host ('   passed: ' + $script:Passed + '   failed: ' + $script:Failed)
if ($script:Failed -gt 0) {
    foreach ($line in $script:FailureDetails) { Write-Host ('   - ' + $line) }
    Write-Host 'UI DIALOG DEFAULT BUTTON TEST: FAIL'
    exit 1
}
Write-Host 'UI DIALOG DEFAULT BUTTON TEST: PASS'
exit 0
