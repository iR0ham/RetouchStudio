# Focused regression test for the Swift runtime directory resolution step in
# Tools/build-windows.ps1 (defect C7).
#
# Why this file exists
# --------------------
# `swiftc -print-target-info` on Swift 6.4.2 for Windows emits the SINGULAR key
# `paths.runtimeResourcePath`. The build step used to read the PLURAL
# `paths.runtimeResourcePaths`, which that toolchain does not emit. Indexing a
# missing property yields $null, and @($null) is a one-element array holding
# $null, so the runtime resource directory was silently dropped: it never reached
# the `--source` list, and the surviving library paths kept the "named no
# existing runtime directory" guard satisfied, so nothing failed loudly.
#
# What this suite guards
# ----------------------
#   * the resolver accepts the singular key Swift 6.4.2 actually emits
#   * it still accepts the plural array form, so a toolchain that pluralises or
#     renames the key cannot silently drop the directory again
#   * a target-info shape naming none of the recognised keys is refused rather
#     than guessed
#   * a named runtime resource directory that does not exist is fatal
#   * a named library path that does not exist is reported, never silent
#
# Requirements
# ------------
# Windows PowerShell 5.1 (Desktop). This host has no pwsh 7. The suite needs
# `swiftc` on PATH for the real-toolchain case, which is the same precondition
# Tools/build-windows.ps1 already enforces for itself.
#
# Usage
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools/test-build-windows-runtime-dirs.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File Tools/test-build-windows-runtime-dirs.ps1 `
#       -BuildScriptPath <path to another copy of build-windows.ps1>
#
# Exit code 0 = every case passed. Exit code 1 = at least one case failed.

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

# ---------------------------------------------------------------------------
# Fixtures. The singular-only shape below is the key set measured from
# `swiftc -print-target-info` on this host (Swift 6.4.2+Asserts,
# x86_64-unknown-windows-msvc, exit 0). Directory values are placeholders so the
# shape cases never touch the filesystem; the cases that need a real directory
# use $ExistingDir.
# ---------------------------------------------------------------------------
$ExistingDir = $ScriptRoot
$TempRoot = [System.IO.Path]::GetTempPath()
$AbsentDir = Join-Path $TempRoot ('rs-c7-absent-' + [Guid]::NewGuid().ToString('N'))

function New-TargetInfo {
    param([hashtable] $Paths)
    return [pscustomobject]@{ paths = [pscustomobject] $Paths }
}

# ---------------------------------------------------------------------------
# Case 1 - the build script still parses under Windows PowerShell 5.1.
# ---------------------------------------------------------------------------
try {
    Assert-True (Test-Path -LiteralPath $BuildScriptPath) ("build script not found: " + $BuildScriptPath)
    $tokens = $null
    $parseErrors = $null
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
# Case 2 - extract the resolver verbatim and pin the extraction.
#
# The extraction is pinned the way Tools/test-release-gate.sh pins its awk
# extraction of a workflow step body: a renamed, moved or truncated function
# must fail loudly here rather than yield an empty body that still prints a
# green verdict.
# ---------------------------------------------------------------------------
$script:ResolverText = $null
try {
    $scriptText = Get-Content -LiteralPath $BuildScriptPath -Raw
    Assert-True ($scriptText.Contains('$sourceArgs = @(Resolve-SwiftRuntimeSourceArgs -TargetInfo $targetInfo)')) `
        'the build step no longer calls Resolve-SwiftRuntimeSourceArgs; the resolver was renamed or the call site moved'
    # The pre-fix expression must be gone. Contains() is a literal match, so the
    # $ and parentheses are not treated as regex.
    Assert-True (-not $scriptText.Contains('$runtimeDirs = @($targetInfo.paths.runtimeLibraryPaths) +')) `
        'the pre-fix $runtimeDirs expression is still present in the build step'
    Assert-True (-not $scriptText.Contains('@($targetInfo.paths.runtimeResourcePaths)')) `
        'the build step still reads the plural key with @($targetInfo.paths.runtimeResourcePaths)'

    $ast = [System.Management.Automation.Language.Parser]::ParseFile(
        $BuildScriptPath, [ref]$tokens, [ref]$parseErrors)
    $candidates = @($ast.FindAll(
        { param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) |
        Where-Object { $_.Name -eq 'Resolve-SwiftRuntimeSourceArgs' })
    Assert-True ($candidates.Count -eq 1) `
        ('expected exactly one Resolve-SwiftRuntimeSourceArgs definition, found ' + $candidates.Count)

    $script:ResolverText = $candidates[0].Extent.Text
    Assert-True ($script:ResolverText.Length -ge 400) `
        ('extracted resolver is only ' + $script:ResolverText.Length + ' characters; extraction looks truncated')
    foreach ($needle in @('runtimeLibraryPaths', 'runtimeResourcePath', 'runtimeResourcePaths', 'throw', 'Write-Warning')) {
        Assert-True ($script:ResolverText.Contains($needle)) ("extracted resolver does not mention '" + $needle + "'")
    }

    Invoke-Expression $script:ResolverText
    $definedResolver = Get-Command Resolve-SwiftRuntimeSourceArgs -ErrorAction SilentlyContinue
    Assert-True ($null -ne $definedResolver) 'the extracted resolver text did not define a callable function'
    Report-Ok 'resolver-is-extractable-and-pinned' ('chars=' + $script:ResolverText.Length)
} catch {
    Report-Bad 'resolver-is-extractable-and-pinned' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Resolver invocation helpers. The resolver emits Write-Warning for a library
# path the toolchain does not ship, so the success stream and the warning stream
# are separated explicitly rather than mixed.
# ---------------------------------------------------------------------------
function Invoke-ResolverCapturing {
    param($TargetInfo)
    $global:C7Result = $null
    $global:C7Warnings = @()
    $null = & {
        $global:C7Result = @(Resolve-SwiftRuntimeSourceArgs -TargetInfo $TargetInfo)
    } 3>&1 | ForEach-Object { $global:C7Warnings += $_ }
}

function Invoke-ResolverThrowing {
    param($TargetInfo)
    $global:C7Thrown = $null
    $global:C7Result = $null
    try {
        $null = & {
            $global:C7Result = @(Resolve-SwiftRuntimeSourceArgs -TargetInfo $TargetInfo)
        } 3>$null
    } catch {
        $global:C7Thrown = $_.Exception.Message
    }
}

function ConvertTo-SourceDirs {
    param([array] $SourceArgs)
    $dirs = @()
    for ($i = 0; $i -lt $SourceArgs.Count; $i++) {
        if ($SourceArgs[$i] -eq '--source') { $dirs += $SourceArgs[$i + 1] }
    }
    return $dirs
}

# ---------------------------------------------------------------------------
# Case 3 - the defect itself. One fixture, two expressions: the pre-fix
# plural-only expression drops the resource directory, the resolver keeps it.
# This is the case that makes the suite sensitive to C7 rather than merely
# sensitive to "a function exists".
# ---------------------------------------------------------------------------
try {
    $legacyInfo = New-TargetInfo @{
        runtimeLibraryPaths       = @('C:\swift\toolchain\usr\bin', 'C:\swift\runtimes\usr\bin')
        runtimeLibraryImportPaths = @('C:\swift\toolchain\usr\lib\swift\windows')
        runtimeResourcePath       = 'C:\swift\toolchain\usr\lib\swift'
    }

    # Verbatim reproduction of the pre-fix expression at build-windows.ps1:247-248
    # as it stood at the base commit.
    $legacyRuntimeDirs = @($legacyInfo.paths.runtimeLibraryPaths) +
        @($legacyInfo.paths.runtimeResourcePaths)
    $legacyNonNull = @($legacyRuntimeDirs | Where-Object { $_ })
    $legacyKeptResource = @($legacyNonNull | Where-Object { $_ -eq $legacyInfo.paths.runtimeResourcePath })
    Assert-True ($legacyRuntimeDirs.Count -eq 3) `
        ('expected the pre-fix expression to yield 3 elements, got ' + $legacyRuntimeDirs.Count)
    Assert-True ($legacyNonNull.Count -eq 2) `
        ('expected @($null) to contribute one null element, leaving 2 truthy, got ' + $legacyNonNull.Count)
    Assert-True ($legacyKeptResource.Count -eq 0) `
        'the pre-fix expression unexpectedly kept the resource directory; the defect fixture is wrong'

    # Same fixture through the resolver. The resource directory IS named here, so
    # it must either resolve or fail loudly - it must never be dropped. The
    # placeholder paths do not exist, so the loud path is what this asserts.
    Invoke-ResolverThrowing -TargetInfo $legacyInfo
    Assert-True ($global:C7Thrown -like '*missing runtime directory*') `
        ('expected a fatal error for the absent resource directory, got: ' + $global:C7Thrown)
    Report-Ok 'pre-fix-expression-drops-the-resource-directory' `
        ('legacyElements=' + $legacyRuntimeDirs.Count + ' legacyTruthy=' + $legacyNonNull.Count +
         ' legacyKeptResource=' + $legacyKeptResource.Count + ' resolver=' + $global:C7Thrown)
} catch {
    Report-Bad 'pre-fix-expression-drops-the-resource-directory' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 4 - the real compiler on this machine. `swiftc -print-target-info` works
# even though compiling still fails without the MSVC toolset, so the authoritative
# key names can be measured today.
# ---------------------------------------------------------------------------
try {
    $swiftcCommand = Get-Command swiftc -ErrorAction SilentlyContinue
    Assert-True ($swiftcCommand -ne $null) 'swiftc is not on PATH; this suite measures the real toolchain'

    $targetInfoText = & swiftc -print-target-info
    $swiftcExit = $LASTEXITCODE
    Assert-True ($swiftcExit -eq 0) ('swiftc -print-target-info exited ' + $swiftcExit)

    $realInfo = $targetInfoText | ConvertFrom-Json
    $singular = $realInfo.paths.runtimeResourcePath
    $plural = $realInfo.paths.runtimeResourcePaths
    Write-Host ("       swiftc emits runtimeResourcePath (singular) = " + ($singular -ne $null))
    Write-Host ("       swiftc emits runtimeResourcePaths (plural)  = " + ($plural -ne $null))
    Write-Host ("       runtimeResourcePath = " + $singular)

    Invoke-ResolverCapturing -TargetInfo $realInfo
    $realSourceDirs = @(ConvertTo-SourceDirs -SourceArgs $global:C7Result)
    Assert-True ($realSourceDirs.Count -gt 0) 'resolver returned no --source directories for the real toolchain'
    Assert-True ($realSourceDirs -contains $singular) `
        'the real toolchain runtime resource directory did not reach the --source list; C7 is not fixed'
    foreach ($warning in $global:C7Warnings) {
        Write-Host ("       warning: " + $warning)
    }
    Report-Ok 'real-toolchain-resolves-the-resource-directory' `
        ('sourceDirs=' + $realSourceDirs.Count + ' swiftcExit=' + $swiftcExit)
} catch {
    Report-Bad 'real-toolchain-resolves-the-resource-directory' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 5 - a future toolchain that emits only the plural array form.
# ---------------------------------------------------------------------------
try {
    $pluralInfo = New-TargetInfo @{
        runtimeLibraryPaths  = @($ExistingDir)
        runtimeResourcePaths = @($TempRoot)
    }
    Invoke-ResolverCapturing -TargetInfo $pluralInfo
    $pluralDirs = @(ConvertTo-SourceDirs -SourceArgs $global:C7Result)
    Assert-True ($pluralDirs -contains $TempRoot) `
        'the plural runtimeResourcePaths form was not resolved; a renamed key would silently drop the directory again'
    Assert-True ($pluralDirs -contains $ExistingDir) 'the library paths were not preserved'
    Report-Ok 'plural-only-shape-also-resolves' ('sourceDirs=' + $pluralDirs.Count)
} catch {
    Report-Bad 'plural-only-shape-also-resolves' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 6 - both spellings present at once are unioned, not one preferred.
# ---------------------------------------------------------------------------
try {
    $bothInfo = New-TargetInfo @{
        runtimeLibraryPaths  = @($ExistingDir)
        runtimeResourcePath  = $TempRoot
        runtimeResourcePaths = @($ExistingDir)
    }
    Invoke-ResolverCapturing -TargetInfo $bothInfo
    $bothDirs = @(ConvertTo-SourceDirs -SourceArgs $global:C7Result)
    Assert-True ($bothDirs -contains $TempRoot) 'the singular resource directory was not unioned in'
    Assert-True ($bothDirs -contains $ExistingDir) 'the library and plural directories were not unioned in'
    Assert-True ($bothDirs.Count -eq 3) `
        ('expected 3 --source entries from library + singular + plural, got ' + $bothDirs.Count)
    Report-Ok 'both-spellings-are-unioned' ('sourceDirs=' + $bothDirs.Count)
} catch {
    Report-Bad 'both-spellings-are-unioned' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 7 - a shape naming none of the recognised keys is refused, not guessed.
# ---------------------------------------------------------------------------
try {
    $unknownInfo = New-TargetInfo @{
        runtimeLibraryImportPaths = @($ExistingDir)
    }
    Invoke-ResolverThrowing -TargetInfo $unknownInfo
    Assert-True ($global:C7Thrown -like '*refusing to guess an unknown target-info shape*') `
        ('expected an unknown-shape refusal, got: ' + $global:C7Thrown)
    Report-Ok 'unknown-shape-is-refused' 'import paths alone are not a runtime location'
} catch {
    Report-Bad 'unknown-shape-is-refused' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 8 - a named runtime resource directory that does not exist is fatal,
# under either spelling.
# ---------------------------------------------------------------------------
try {
    $missingSingular = New-TargetInfo @{
        runtimeLibraryPaths = @($ExistingDir)
        runtimeResourcePath = $AbsentDir
    }
    Invoke-ResolverThrowing -TargetInfo $missingSingular
    Assert-True ($global:C7Thrown -like '*missing runtime directory*') `
        ('expected a fatal error for the absent singular resource directory, got: ' + $global:C7Thrown)
    Assert-True ($global:C7Thrown.Contains($AbsentDir)) 'the fatal error does not name the absent directory'

    $missingPlural = New-TargetInfo @{
        runtimeLibraryPaths  = @($ExistingDir)
        runtimeResourcePaths = @($AbsentDir)
    }
    Invoke-ResolverThrowing -TargetInfo $missingPlural
    Assert-True ($global:C7Thrown -like '*missing runtime directory*') `
        ('expected a fatal error for the absent plural resource directory, got: ' + $global:C7Thrown)

    Report-Ok 'missing-runtime-resource-directory-is-fatal' `
        'singular and plural spellings both stop the build; the directory cannot vanish quietly'
} catch {
    Report-Bad 'missing-runtime-resource-directory-is-fatal' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 9 - a named library path the toolchain does not ship is reported and
# skipped. This preserves the layouts that already work: the local 6.4.2+Asserts
# toolchain names usr\lib\swift\windows under runtimeLibraryPaths and that
# directory is absent, which must not stop the build.
# ---------------------------------------------------------------------------
try {
    $absentLibraryInfo = New-TargetInfo @{
        runtimeLibraryPaths = @($AbsentDir, $ExistingDir)
        runtimeResourcePath = $TempRoot
    }
    Invoke-ResolverCapturing -TargetInfo $absentLibraryInfo
    $libraryDirs = @(ConvertTo-SourceDirs -SourceArgs $global:C7Result)
    Assert-True ($libraryDirs -contains $ExistingDir) 'the existing library path was dropped'
    Assert-True ($libraryDirs -contains $TempRoot) 'the resource directory was dropped'
    Assert-True ($global:C7Warnings.Count -ge 1) `
        'the absent library directory was skipped silently; a skipped directory must be reported'
    $reported = $false
    foreach ($warning in $global:C7Warnings) {
        if ($warning.ToString().Contains($AbsentDir)) { $reported = $true }
    }
    Assert-True $reported 'the warning does not name the absent library directory'
    Report-Ok 'absent-library-directory-is-reported-not-fatal' ('warnings=' + $global:C7Warnings.Count)
} catch {
    Report-Bad 'absent-library-directory-is-reported-not-fatal' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 10 - nothing at all resolves is fatal, preserving the original guard.
# ---------------------------------------------------------------------------
try {
    $nothingInfo = New-TargetInfo @{
        runtimeLibraryPaths = @($AbsentDir)
    }
    Invoke-ResolverThrowing -TargetInfo $nothingInfo
    Assert-True ($global:C7Thrown -like '*named no existing runtime directory*') `
        ('expected the empty-selection guard, got: ' + $global:C7Thrown)
    Report-Ok 'no-existing-directory-is-fatal' 'the original guard still fires'
} catch {
    Report-Bad 'no-existing-directory-is-fatal' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Case 11 - a recognised key holding something that is not a path is refused.
# ---------------------------------------------------------------------------
try {
    $garbageInfo = New-TargetInfo @{
        runtimeLibraryPaths = @($ExistingDir)
        runtimeResourcePath = 42
    }
    Invoke-ResolverThrowing -TargetInfo $garbageInfo
    Assert-True ($global:C7Thrown -like '*not a non-empty path*') `
        ('expected a non-path refusal, got: ' + $global:C7Thrown)
    Report-Ok 'non-string-element-is-refused' 'a coerced number is not a directory'
} catch {
    Report-Bad 'non-string-element-is-refused' $_.Exception.Message
}

# ---------------------------------------------------------------------------
# Verdict.
# ---------------------------------------------------------------------------
Write-Host ''
Write-Host ('cases: ' + ($script:Passed + $script:Failed) + '  ok: ' + $script:Passed + '  bad: ' + $script:Failed)
Write-Host ('build script: ' + $BuildScriptPath)
if ($script:Failed -gt 0) {
    Write-Host 'WINDOWS RUNTIME DIR TESTS: FAIL'
    exit 1
}
Write-Host 'WINDOWS RUNTIME DIR TESTS: PASS'
exit 0