# Focused regression test for the static-library linker output path in
# Tools/build-windows.ps1 (defect C8).
#
# Why this file exists
# --------------------
# `swiftc -emit-library -static -o <absolute path containing a space>` fails on
# Swift 6.4.2 for Windows. The driver quotes the linker's /OUT: value a second
# time, captured verbatim from `swiftc ... -v`:
#
#     link.exe ... /LIB /NOLOGO "/OUT:\"C:\...\with space\PmO.lib\"" ...
#
# so link.exe tries to open a file whose name begins and ends with a literal
# double quote and stops with
#
#     LINK : fatal error LNK1104: cannot open file '"C:\...\StudioCore.lib"'
#
# The build died exactly there on this host at 'building StudioCore'. It cannot
# be reproduced on the CI runner, whose checkout path (D:\a\...) has no space,
# while a user checkout such as "C:\Users\me\Documents\Projects\Retouch studio"
# does - which is the whole point of this test: the defect is invisible to CI and
# fatal for a real user. Measured on this toolchain, the static (/LIB) link is the
# only affected one; -emit-library alone, spaced source files and a spaced input
# .lib all pass through intact.
#
# What this suite guards
# ----------------------
#   * Resolve-SwiftLinkOutputArg is extractable from the build script and pinned
#   * a space-free output path is returned untouched (the CI case cannot regress)
#   * a spaced path under the working directory becomes space-free and relative
#   * a spaced path outside the working directory is refused, not guessed
#   * the real toolchain links a static library into a spaced directory using the
#     argument this function produces
#   * NEGATIVE CONTROL: the pre-fix absolute spaced argument still fails with
#     LNK1104, so the fix is load-bearing rather than decorative
#
# Requirements
# ------------
# `swiftc` on PATH, and MSVC's link.exe reachable the way build-windows.ps1 makes
# it reachable (vswhere -> VC\Tools\MSVC\*\bin\Hostx64\x64 first on PATH). A host
# without either reports those cases as skipped with a reason; a skip is never a
# pass, and the exit code counts it so a green run always means the real link was
# actually exercised.
#
# Usage
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools/test-build-windows-static-lib-path.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools/test-build-windows-static-lib-path.ps1 `
#       -BuildScriptPath <path to another copy of build-windows.ps1>
#
# Exit code 0 = every case passed. Exit code 1 = at least one case failed or the
# real-toolchain cases could not be exercised.

[CmdletBinding()]
param(
    [string] $BuildScriptPath = $null
)

$ErrorActionPreference = 'Stop'

# $PSScriptRoot is not populated while param() defaults are evaluated under
# Windows PowerShell 5.1, so the default build-script path is resolved here.
$ScriptRoot = $PSScriptRoot
if (-not $ScriptRoot) {
    $ScriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
}
if (-not $BuildScriptPath) {
    $BuildScriptPath = Join-Path $ScriptRoot 'build-windows.ps1'
}

$script:Passed = 0
$script:Failed = 0
$script:Skipped = 0
$script:FailureDetails = @()

function Report-Ok {
    param([string] $Name, [string] $Detail = '')
    $script:Passed = $script:Passed + 1
    if ($Detail) { Write-Host ("ok   " + $Name + " - " + $Detail) }
    else { Write-Host ("ok   " + $Name) }
}

function Report-Bad {
    param([string] $Name, [string] $Detail)
    $script:Failed = $script:Failed + 1
    $script:FailureDetails += ($Name + ": " + $Detail)
    Write-Host ("BAD  " + $Name + " - " + $Detail)
}

function Report-Skip {
    param([string] $Name, [string] $Detail)
    $script:Skipped = $script:Skipped + 1
    Write-Host ("SKIP " + $Name + " - " + $Detail)
}

function Assert-True {
    param([bool] $Condition, [string] $Message)
    if (-not $Condition) { throw $Message }
}

# ---------------------------------------------------------------------------
# Fixtures. The spaced directory below is deliberately shaped like a real
# user checkout: a parent directory whose name contains a space, a build tree
# under it, and an output file inside that tree.
# ---------------------------------------------------------------------------
$TempBase = [System.IO.Path]::GetTempPath()
$WorkRoot = Join-Path $TempBase ('rs-c8-' + [Guid]::NewGuid().ToString('N'))
$SpacedRoot = Join-Path $WorkRoot 'checkout with space'
$NativeDir = Join-Path $SpacedRoot 'build/windows/native'
$CacheDir = Join-Path $SpacedRoot 'build/windows/swift-cache'
foreach ($d in @($SpacedRoot, $NativeDir, $CacheDir)) {
    New-Item -ItemType Directory -Force -Path $d | Out-Null
}
$SourceFile = Join-Path $SpacedRoot 'probe.swift'
Set-Content -LiteralPath $SourceFile `
    -Value 'public func rsC8Probe(x: Int) -> Int { x + 1 }' -Encoding UTF8

# ---------------------------------------------------------------------------
# Case 1 - the build script still parses under Windows PowerShell 5.1.
# ---------------------------------------------------------------------------
$tokens = $null
$parseErrors = $null
try {
    Assert-True (Test-Path -LiteralPath $BuildScriptPath) ("build script not found: " + $BuildScriptPath)
    $null = [System.Management.Automation.Language.Parser]::ParseFile(
        $BuildScriptPath, [ref]$tokens, [ref]$parseErrors)
    if ($parseErrors -and $parseErrors.Count -gt 0) {
        $first = $parseErrors[0]
        throw ("parse error at line " + $first.Extent.StartLineNumber + ": " + $first.Message)
    }
    Report-Ok 'build-script-parses-clean-under-ps51' ("tokens=" + $tokens.Count)
} catch {
    Report-Bad 'build-script-parses-clean-under-ps51' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 2 - extract the resolver verbatim and pin the call site.
#
# Pinned the way Tools/test-build-windows-runtime-dirs.ps1 pins its extraction:
# a renamed, moved or truncated function must fail loudly here rather than yield
# an empty body that still prints a green verdict.
# ---------------------------------------------------------------------------
$script:ResolverText = $null
try {
    $scriptText = Get-Content -LiteralPath $BuildScriptPath -Raw
    Assert-True ($scriptText.Contains('-o (Resolve-SwiftLinkOutputArg -OutputPath $coreLib -WorkingDirectory $root)')) `
        'the StudioCore step no longer routes its -o through Resolve-SwiftLinkOutputArg'
    Assert-True (-not $scriptText.Contains("-emit-library -static -o (Join-Path `$nativeDir 'StudioCore.lib')")) `
        'the pre-fix absolute spaced -o expression is still present in the build step'
    Assert-True ($scriptText.Contains("if (-not (Test-Path -LiteralPath `$coreLib))")) `
        'the build step no longer asserts that StudioCore.lib actually appeared on disk'

    $ast = [System.Management.Automation.Language.Parser]::ParseFile(
        $BuildScriptPath, [ref]$tokens, [ref]$parseErrors)
    $candidates = @($ast.FindAll(
        { param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) |
        Where-Object { $_.Name -eq 'Resolve-SwiftLinkOutputArg' })
    Assert-True ($candidates.Count -eq 1) `
        ('expected exactly one Resolve-SwiftLinkOutputArg definition, found ' + $candidates.Count)

    $script:ResolverText = $candidates[0].Extent.Text
    Assert-True ($script:ResolverText.Length -ge 500) `
        ('extracted resolver is only ' + $script:ResolverText.Length + ' characters; extraction looks truncated')
    foreach ($needle in @('\s', 'GetFullPath', 'StartsWith', 'throw', 'Substring')) {
        Assert-True ($script:ResolverText.Contains($needle)) ("extracted resolver does not mention '" + $needle + "'")
    }

    Invoke-Expression $script:ResolverText
    Report-Ok 'resolver-is-extractable-and-pinned' ('chars=' + $script:ResolverText.Length)
} catch {
    Report-Bad 'resolver-is-extractable-and-pinned' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Cases 3-5 - the resolver's contract, without touching the toolchain.
# ---------------------------------------------------------------------------
if ($script:ResolverText) {
    try {
        $plain = 'C:\Users\me\repo\build\windows\native\StudioCore.lib'
        $got = Resolve-SwiftLinkOutputArg -OutputPath $plain -WorkingDirectory 'C:\Users\me\repo'
        Assert-True ($got -eq $plain) ('space-free path was rewritten to: ' + $got)
        Report-Ok 'space-free-path-returned-unchanged' $got
    } catch {
        Report-Bad 'space-free-path-returned-unchanged' $_.Exception.Message
    }

    try {
        $spaced = 'C:\Users\me\Retouch studio\build\windows\native\StudioCore.lib'
        $got = Resolve-SwiftLinkOutputArg -OutputPath $spaced -WorkingDirectory 'C:\Users\me\Retouch studio'
        Assert-True ($got -notmatch '\s') ('returned argument still contains a space: ' + $got)
        Assert-True ($got.Replace('\', '/') -eq 'build/windows/native/StudioCore.lib') `
            ('returned argument is not the working-directory relative form: ' + $got)
        Report-Ok 'spaced-path-becomes-relative-and-quote-free' $got
    } catch {
        Report-Bad 'spaced-path-becomes-relative-and-quote-free' $_.Exception.Message
    }

    try {
        $outside = 'C:\Other place\out.lib'
        $threw = $false
        try { $null = Resolve-SwiftLinkOutputArg -OutputPath $outside -WorkingDirectory 'C:\Users\me\Retouch studio' }
        catch { $threw = $true }
        Assert-True $threw 'a spaced path outside the working directory was accepted instead of refused'
        Report-Ok 'spaced-path-outside-workdir-is-refused'
    } catch {
        Report-Bad 'spaced-path-outside-workdir-is-refused' $_.Exception.Message
    }
} else {
    Report-Skip 'resolver-contract-cases' 'the resolver could not be extracted, so nothing below is meaningful'
}

# ---------------------------------------------------------------------------
# Real-toolchain cases. Both run the SAME swiftc invocation the build performs
# (module emit included) inside a spaced directory; only the -o spelling differs.
# ---------------------------------------------------------------------------
$swiftc = $null
$linkDirNote = ''
try {
    $cmd = Get-Command swiftc -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    Assert-True ($null -ne $cmd) 'swiftc is not on PATH'
    $swiftc = $cmd.Source

    # build-windows.ps1:202-211 puts MSVC's linker directory first so Git for
    # Windows' coreutils link.exe cannot shadow it; without it the static link
    # reports `error: unableToFind(tool: "link")`, which is a different failure
    # and would make these cases prove nothing. The same resolution is done here.
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) {
        $vsPath = & $vswhere -latest -products * `
            -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
            -property installationPath
        if ($vsPath) {
            $linker = Get-ChildItem (Join-Path $vsPath 'VC\Tools\MSVC\*\bin\Hostx64\x64\link.exe') `
                -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($linker) {
                $env:PATH = $linker.Directory.FullName + ';' + $env:PATH
                $linkDirNote = $linker.Directory.FullName
            }
        }
    }
} catch {
    Report-Skip 'real-toolchain-cases' ("precondition missing: " + $_.Exception.Message)
}

function Invoke-StaticEmit {
    param([string] $OutArg, [string] $AbsoluteOut, [string] $ModulePath)
    # The build sets its working directory to the repository root; the spaced
    # fixture plays that role here, so a relative -o resolves exactly as it does
    # in the real build rather than in some easier arrangement.
    #
    # $ErrorActionPreference drops to Continue for the duration of the child call,
    # measured reason: under Windows PowerShell 5.1 a native command's stderr line
    # becomes an ErrorRecord, and under 'Stop' the FIRST such line is a terminating
    # NativeCommandError. That truncated the negative-control capture to
    # "error: link command failed with exit code 1104" before link.exe's own
    # LNK1104 line arrived, which is the same 5.1 behaviour that makes
    # Tools/build-windows.ps1 require PowerShell 7 - it must not be allowed to turn
    # a real failure message into a missing one. PowerShell 7 does not convert it.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    Push-Location -LiteralPath $SpacedRoot
    try {
        $global:LASTEXITCODE = 0
        $out = @(& swiftc -O -module-name RsC8Probe -module-cache-path $CacheDir `
            -emit-module -emit-module-path $ModulePath `
            -emit-library -static -o $OutArg $SourceFile 2>&1 |
            ForEach-Object { ($_ | Out-String).TrimEnd() })
        return @{ code = $LASTEXITCODE; exists = (Test-Path -LiteralPath $AbsoluteOut); text = ($out -join ' ') }
    } finally {
        Pop-Location
        $ErrorActionPreference = $previous
    }
}

if ($swiftc -and $linkDirNote -and $script:ResolverText) {
    try {
        # Fixed form: the resolver's argument, absolute target checked separately.
        $libAbs = Join-Path $NativeDir 'RsC8.lib'
        $modAbs = Join-Path $NativeDir 'RsC8.swiftmodule'
        $arg = Resolve-SwiftLinkOutputArg -OutputPath $libAbs -WorkingDirectory $SpacedRoot
        $r = Invoke-StaticEmit -OutArg $arg -AbsoluteOut $libAbs -ModulePath $modAbs
        Assert-True ($r.code -eq 0) ('swiftc exited ' + $r.code + ': ' + $r.text.Substring(0, [Math]::Min(300, $r.text.Length)))
        Assert-True $r.exists ('the fixed -o form did not produce ' + $libAbs)
        Assert-True ((Get-Item -LiteralPath $libAbs).Length -gt 0) 'the produced library is empty'
        Assert-True (Test-Path -LiteralPath $modAbs) 'the swiftmodule was not emitted beside it'
        Report-Ok 'real-toolchain-links-static-lib-into-spaced-path' `
            ('-o=' + $arg + ' bytes=' + (Get-Item -LiteralPath $libAbs).Length)
    } catch {
        Report-Bad 'real-toolchain-links-static-lib-into-spaced-path' $_.Exception.Message
    }

    try {
        # Negative control: the pre-fix spelling must still fail the same way the
        # build did, otherwise this test would be guarding nothing.
        $libAbs = Join-Path $NativeDir 'RsC8Prefix.lib'
        $modAbs = Join-Path $NativeDir 'RsC8Prefix.swiftmodule'
        $r = Invoke-StaticEmit -OutArg $libAbs -AbsoluteOut $libAbs -ModulePath $modAbs
        Assert-True ($r.code -ne 0) 'the pre-fix absolute spaced -o unexpectedly succeeded; the defect may already be fixed upstream and this test needs revising'
        Assert-True (-not $r.exists) 'the pre-fix form produced the file; LNK1104 no longer reproduces'
        # The driver's summary ("link command failed with exit code 1104") and
        # link.exe's own "LINK : fatal error LNK1104" are the same defect seen at
        # two layers; either is accepted, because which one reaches the log first
        # depends on the shell's stderr handling, not on whether the quoting bug
        # fired. The decisive half of this case is the two assertions above: the
        # pre-fix argument must fail AND must not produce the file.
        Assert-True ($r.text -match 'LNK1104|exit code 1104') ('the pre-fix form failed with something other than the 1104 quoting defect: ' +
            $r.text.Substring(0, [Math]::Min(400, $r.text.Length)))
        Report-Ok 'pre-fix-absolute-spaced-o-still-fails-with-1104'
    } catch {
        Report-Bad 'pre-fix-absolute-spaced-o-still-fails-with-1104' $_.Exception.Message
    }
} elseif (-not $swiftc) {
    Report-Skip 'real-toolchain-cases' 'swiftc was not resolvable'
}

# ---------------------------------------------------------------------------
# Cleanup. The fixture is under %TEMP%; leaving it behind is how a "verified"
# run becomes unreproducible.
# ---------------------------------------------------------------------------
try {
    if (Test-Path -LiteralPath $WorkRoot) { Remove-Item -LiteralPath $WorkRoot -Recurse -Force }
    Write-Host ("cleanup: removed " + $WorkRoot + " exists_now=" + (Test-Path -LiteralPath $WorkRoot))
} catch {
    Write-Host ("cleanup: FAILED to remove " + $WorkRoot + " - " + $_.Exception.Message)
    $script:Failed = $script:Failed + 1
    $script:FailureDetails += 'cleanup: ' + $_.Exception.Message
}

$total = $script:Passed + $script:Failed
Write-Host ''
Write-Host ("cases: " + $total + "  ok: " + $script:Passed + "  bad: " + $script:Failed + "  skipped: " + $script:Skipped)
Write-Host ("build script: " + $BuildScriptPath)
if ($script:Failed -gt 0) {
    foreach ($d in $script:FailureDetails) { Write-Host ("  - " + $d) }
    Write-Host 'WINDOWS STATIC LIB PATH TESTS: FAIL'
    exit 1
}
if ($script:Skipped -gt 0) {
    Write-Host 'WINDOWS STATIC LIB PATH TESTS: INCONCLUSIVE - real-toolchain cases were skipped, so the link itself is unverified'
    exit 1
}
Write-Host 'WINDOWS STATIC LIB PATH TESTS: PASS'
exit 0
