# Builds the Windows host end to end on a native Windows machine: the StudioCore
# C ABI as studioscore_core.dll, a self-contained x64 publish of the WPF app,
# the headless host tests against the real DLL and Windows Imaging Component,
# a GUI liveness check that the published exe opens a window, the same check
# from the extracted release zip, and, when WiX Toolset v3 is installed, an MSI
# that is silently installed, started from Program Files, upgraded in place by a
# higher version and uninstalled again.
#
#   pwsh -File Tools/build-windows.ps1
#   pwsh -File Tools/build-windows.ps1 -SkipGuiSmoke     # no interactive desktop
#   pwsh -File Tools/build-windows.ps1 -SkipUiSmoke      # no UI automation
#   pwsh -File Tools/build-windows.ps1 -SkipPackage      # no zip or MSI artifact
#   pwsh -File Tools/build-windows.ps1 -PackageVersion 1.2.3
#   pwsh -File Tools/build-windows.ps1 -RequireMsi        # CI: no silent skip
#
# -PackageVersion stamps the published assembly and names the zip and the MSI.
# It defaults to the Version in Windows/Directory.Build.props, and a release
# passes the tag version.
#
# Requires a Swift toolchain for Windows (swiftc.exe plus its clang.exe and lld)
# and the .NET 10 SDK, both on PATH. The MSI needs WiX Toolset v3, which the CI
# image has; without it the installer step is skipped and everything else runs.
# Intel and AMD machines run the same x64 build; there is no vendor-specific
# artifact.

param(
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$SkipGuiSmoke,
    [switch]$SkipUiSmoke,
    [switch]$SkipPublish,
    [switch]$SkipPackage,
    [switch]$RequireMsi, [switch]$AllowUiHoldModes,
    # One version for the whole build: the published assembly, the zip name and
    # the MSI. A release passes the tag version; otherwise it is the shared
    # Windows version, so the binary and the artifacts cannot disagree.
    [string]$PackageVersion = ([xml](Get-Content `
        (Join-Path $PSScriptRoot '../Windows/Directory.Build.props'))).Project.PropertyGroup.Version
)

$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

# Cycle 2 (owner order 2026-12-16): -AllowUiHoldModes owns the nine export-touching
# UI smoke modes — golden, project, batch, crop, batchcancel, errors, drop,
# exportcancel and exportclose. They are HELD. Step 6b runs only the six authorized
# modes by default, so neither CI nor a plain local build ever opens the product's
# export dialogs. The switch is the single explicit opt-in: it invokes the nine
# modes and sets the matching RETOUCHSTUDIO_UI_ALLOW_HOLD token that the GUI harness
# gates a direct HOLD call on. No workflow file passes it.

# R18-I-FIX6: every post-proof cleanup wait below is a NAMED, BOUNDED budget.
# The upgrade MSI teardown raced a lingering file handle on the runner (run
# 47140303120), so waits poll with explicit deadlines instead of bare sleeps,
# and the final failure is always a naming throw, never a silent continue.
# The bounded-deletion design then measured its own ceiling: the handle on
# the 124 MB package was still held after 60 s at run 47157851247, and still
# held after 345.3 s and 20 removal attempts at run 47162348018. The
# upgrade-proof package now builds into the runner temp instead, so no in-job
# deletion ever waits on that handle again; only the smoke-exit budget
# remains from that design.
$guiSmokeExitWaitSeconds   = 10    # smoke app: exit window after Stop-Process -Force

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $root

function Step([string]$Message) {
    Write-Host "-> $Message"
}

function Assert-ExitCode([string]$What) {
    if ($LASTEXITCODE -ne 0) {
        throw "$What failed ($LASTEXITCODE)"
    }
}

# --- BEGIN Resolve-SwiftLinkOutputArg (the regression test extracts this block by its markers) ---
function Resolve-SwiftLinkOutputArg {
<#
    .Synopsis
    Turns a linker output path into the argument form swiftc can be given safely.
    .Description
    Swift 6.4.2's Windows driver quotes the linker's /OUT: value a second time
    when the path needs quoting at all. Captured with `swiftc -emit-library
    -static -v`, the child command line reads
        "/OUT:\"C:\me\Retouch studio\build\windows\native\StudioCore.lib\""
    and link.exe then fails with
        LINK : fatal error LNK1104: cannot open file '"C:\...StudioCore.lib"'
    - the name it tried to open literally begins and ends with a quote character.
    Measured on this toolchain: the static (/LIB) link is the only one affected.
    -emit-library on its own passes the same spaced paths through intact, and a
    spaced input .lib or spaced source file is consumed without trouble, so this
    is about the output argument alone.
    A path that needs no quoting is never re-quoted, so the same file is reached
    safely by naming it relative to the working directory. This script sets that
    to the repository root before its first step, so build/windows/native/...
    describes every linker output it produces. The returned form keeps forward
    slashes because that is the spelling the rest of this script already uses
    under $root.
    CI cannot see this defect: the hosted runner path (D:\a\...) has no space,
    while a real user checkout such as "C:\...\Retouch studio" does, so a
    space-free path is returned untouched and only the spaced case changes.
    A spaced path outside $WorkingDirectory is refused rather than guessed at:
    passing the absolute form through would reproduce the LNK1104 this exists to
    prevent, and inventing a different base directory would move an artifact.
#>
    param(
        [Parameter(Mandatory = $true)][string]$OutputPath,
        [Parameter(Mandatory = $true)][string]$WorkingDirectory
    )
    if ($OutputPath -notmatch '\s') { return $OutputPath }
    $full = [System.IO.Path]::GetFullPath($OutputPath)
    $base = [System.IO.Path]::GetFullPath($WorkingDirectory).TrimEnd('\') + '\'
    if (-not $full.StartsWith($base, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw ('the linker output ' + $full + ' needs quoting but is not under the working directory ' +
            $base + '; refusing to hand a spaced absolute path to swiftc')
    }
    return $full.Substring($base.Length).Replace('\', '/')
}
# --- END Resolve-SwiftLinkOutputArg ---

function Resolve-SwiftRuntimeSourceArgs {
    param([Parameter(Mandatory = $true)] $TargetInfo)

    # Swift names its redistributable runtime locations under `paths` in
    # `swiftc -print-target-info`. Swift 6.4.2 emits the SINGULAR key
    # `runtimeResourcePath`. This step used to read the PLURAL `runtimeResourcePaths`,
    # which that toolchain does not emit: indexing a missing property yields $null and
    # @($null) is a one-element array holding $null, so the resource directory was
    # dropped without a word while the surviving library paths kept the "named no
    # existing runtime directory" guard satisfied. Both spellings are accepted so a
    # toolchain that pluralises or renames the key cannot silently drop it again, and
    # a shape that names neither is refused rather than guessed.
    $paths = $TargetInfo.paths
    if ($null -eq $paths) {
        throw 'swiftc -print-target-info reported no paths object'
    }

    $recognised = @(
        @{ Key = 'runtimeLibraryPaths';  Value = $paths.runtimeLibraryPaths },
        @{ Key = 'runtimeResourcePath';  Value = $paths.runtimeResourcePath },
        @{ Key = 'runtimeResourcePaths'; Value = $paths.runtimeResourcePaths }
    )

    $named = @()
    $found = $false
    foreach ($entry in $recognised) {
        if ($null -eq $entry.Value) { continue }
        $found = $true
        foreach ($directory in @($entry.Value)) {
            if (($directory -isnot [string]) -or ([string]::IsNullOrWhiteSpace($directory))) {
                throw ("swiftc -print-target-info key '" + $entry.Key +
                    "' holds a value that is not a non-empty path")
            }
            $named += [pscustomobject]@{ Key = $entry.Key; Directory = $directory }
        }
    }

    if (-not $found) {
        throw ('swiftc -print-target-info named none of runtimeLibraryPaths, runtimeResourcePath or ' +
            'runtimeResourcePaths; refusing to guess an unknown target-info shape')
    }

    $sourceArgs = @()
    foreach ($entry in $named) {
        if (Test-Path -LiteralPath $entry.Directory) {
            $sourceArgs += @('--source', $entry.Directory)
            continue
        }
        # An absent runtime directory is never silent. The resource directory is what
        # this step exists to ship, so its absence means a broken toolchain and stops
        # the build. A library path is layout a toolchain may legitimately not ship,
        # so it is reported and skipped instead of failing the build.
        if ($entry.Key -ne 'runtimeLibraryPaths') {
            throw ('swiftc -print-target-info named a missing runtime directory: ' + $entry.Directory)
        }
        Write-Warning ('skipping runtime directory named by swiftc -print-target-info but absent: ' +
            $entry.Directory)
    }

    if ($sourceArgs.Count -eq 0) {
        throw 'swiftc -print-target-info named no existing runtime directory'
    }
    # Returned unrolled so the caller's @(...) reassembles a flat
    # '--source', <dir>, '--source', <dir> list that splats correctly.
    return $sourceArgs
}

if (-not (Get-Command swiftc -ErrorAction SilentlyContinue)) {
    throw 'swiftc is not on PATH; install a Swift toolchain for Windows'
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'dotnet is not on PATH; install the .NET SDK'
}

# Every packaging decision below - which DLLs travel, which names must never
# ship, which notices are mandatory, what the zip and the MSI must contain -
# lives in Tools/windows-payload-rules.json and is executed by
# Tools/windows-payload.py. The reason is verifiability: the same rule table and
# the same engine run on the macOS development machine and on the Windows legs, so
# a rule cannot be exercised only by shipping a bad artifact and auditing it later.
# That sentence was aspirational until this round: Tools/test-windows-payload.py,
# the suite that decides whether a rule-table edit is safe, was named in no
# workflow, so the engine ran on every Windows leg while its tests ran on whoever
# remembered to run them. It is now executed as a step of this script, below
# where the interpreter is resolved, so the suite and the engine get the same
# python. The interpreter is resolved here and required, not probed and skipped.
$payloadRules = Join-Path $PSScriptRoot 'windows-payload-rules.json'
$payloadTool = Join-Path $PSScriptRoot 'windows-payload.py'
$payloadSuite = Join-Path $PSScriptRoot 'test-windows-payload.py'
# The apphost CodeView clear is part of the packaging path, not an optional repair, so its tool is
# required here exactly like the rule engine: a checkout that lost the file must stop the leg rather
# than publish a payload whose disclosures were left in and never re-checked.
$stripTool = Join-Path $PSScriptRoot 'strip-apphost-codeview.py'
$python = $null
foreach ($candidate in @('python', 'python3', 'py')) {
    if (Get-Command $candidate -ErrorAction SilentlyContinue) {
        $python = $candidate
        break
    }
}
if (-not $python) {
    throw 'no Python 3 interpreter is on PATH; the Windows packaging rules cannot run'
}
foreach ($required in @($payloadRules, $payloadTool, $payloadSuite, $stripTool)) {
    if (-not (Test-Path $required -PathType Leaf)) {
        throw "packaging input $required is missing from this checkout"
    }
}
# The version floor comes from --version rather than from running a snippet:
# quoting a one-liner for a native command depends on
# $PSNativeCommandArgumentPassing, whose legacy value strips the quotes so the
# probe would fail for the wrong reason. A Python that prints nothing usable on
# stdout (a 2.x interpreter, or the py launcher with no runtime installed) fails
# the match below and stops the build.
$pythonVersion = [string](& $python --version)
if ($pythonVersion -notmatch '(\d+)\.(\d+)') {
    throw "cannot read a version from '$python --version': '$pythonVersion'"
}
if ([int]$matches[1] -lt 3 -or
        ([int]$matches[1] -eq 3 -and [int]$matches[2] -lt 9)) {
    throw "$python reports $pythonVersion; Tools/windows-payload.py needs Python 3.9 or newer"
}
Write-Host "   packaging rules run under $python ($pythonVersion)"

# The rule engine is only as trustworthy as the suite that tests it, and until this round that suite
# ran nowhere automatically: Tools/test-windows-payload.py appeared in no workflow, so its unit cases
# were a local habit rather than a gate, while the engine they cover decided every Windows payload.
# It is invoked from inside this script, rather than as its own workflow step, because this script is
# already what the windows-app job runs (:560) and because the interpreter has just been resolved and
# version-checked above -- the suite and the engine therefore get the same python, with no second
# PATH probe and no setup-python on a job that has none. A non-zero exit stops the leg twice over:
# the explicit verdict line, then the throw that ci.yml's log assertion can see.
Step 'testing the packaging rule engine'
# The suite's own output is captured and echoed rather than discarded, because a verdict line this
# script prints about itself only proves the script got here. Replace the call below with a stub and
# $LASTEXITCODE still holds the python version probe's zero, so a bare `Write-Host '...: PASS'` would
# satisfy the ci.yml needle for a suite that never ran. Requiring the unittest runner's own summary
# line first means the call cannot be removed, replaced, or have its output swallowed without this
# leg going red. The marker is the runner's format, not a test count, so adding a case here never
# pins a number a later round has to re-measure.
$payloadSuiteOut = @(& $python $payloadSuite 2>&1)
foreach ($line in $payloadSuiteOut) { Write-Host "   $line" }
if ($LASTEXITCODE -ne 0) {
    Write-Host "WINDOWS PAYLOAD RULE TESTS: FAIL ($payloadSuite exited $LASTEXITCODE)"
    throw "Tools/test-windows-payload.py exited $LASTEXITCODE; the packaging rules are untested, so the payload decision is unverified"
}
# The marker is unittest's own English trailer, which python does not localise, so a
# hand-written line elsewhere in the captured output cannot satisfy it and a suite that
# printed no summary cannot print PASS either: the guard fails closed, which is the
# direction this round is about. The recorded consequence is that a future runner which
# swapped unittest for another framework would go red here rather than pass quietly, and
# the change then belongs in this needle -- never in relaxing it to accept an absence.
if (@($payloadSuiteOut -match '^Ran [0-9]+ tests').Count -eq 0) {
    Write-Host 'WINDOWS PAYLOAD RULE TESTS: FAIL (exited 0 with no unittest summary line)'
    throw "$payloadSuite exited 0 without a 'Ran N tests' line, so a suite which ran cannot be told apart from a call which never happened"
}
Write-Host 'WINDOWS PAYLOAD RULE TESTS: PASS'

# Git for Windows ships a coreutils link.exe in usr\bin, and the hosted runner
# PATH can reach it before MSVC's linker. Put the real VC tools directory first.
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
            Write-Host "   using the MSVC linker at $($linker.FullName)"
        }
    }
}

$nativeDir = Join-Path $root 'build/windows/native'
$appDir = Join-Path $root 'build/windows/app'
$aiTestDir = Join-Path $root 'build/windows/ai'
$cacheDir = Join-Path $root 'build/windows/swift-cache'
# Declared with the other build directories rather than inside the packaging
# step: the payload manifest and the packaging proof are written here even when
# -SkipGuiSmoke keeps the packaging step itself off, and an artifact directory
# that only exists in one branch of the script is how an empty -OutputDir
# happened.
$distDir = Join-Path $root 'build/windows/dist'
New-Item -ItemType Directory -Force -Path $nativeDir, $cacheDir, $distDir | Out-Null

# 1. StudioCore as a static library, the same module the macOS app and the
#    Windows core job compile.
Step 'building StudioCore'
$coreSources = @(Get-ChildItem Sources/StudioCore -Filter *.swift |
    ForEach-Object { $_.FullName })
# The output argument is the one thing here that cannot simply be an absolute
# path: Swift 6.4.2 double-quotes the linker's /OUT: value for any path that
# needs quoting, so a checkout under a directory containing a space made
# link.exe try to open a file whose name includes literal quote characters and
# die with LNK1104. Resolve-SwiftLinkOutputArg returns the working-directory
# relative spelling of the same file (and the absolute path untouched when it
# holds no space); the file is still asserted to exist below, because a
# relative argument is only as good as the working directory this script set.
$coreLib = Join-Path $nativeDir 'StudioCore.lib'
& swiftc -O -module-name StudioCore -module-cache-path $cacheDir `
    -emit-module -emit-module-path (Join-Path $nativeDir 'StudioCore.swiftmodule') `
    -emit-library -static -o (Resolve-SwiftLinkOutputArg -OutputPath $coreLib -WorkingDirectory $root) `
    $coreSources
Assert-ExitCode 'StudioCore compilation'
if (-not (Test-Path -LiteralPath $coreLib)) {
    throw ('StudioCore compilation exited 0 but ' + $coreLib +
        ' is not on disk; the linker wrote its output somewhere else')
}

# 2. The C ABI as a DLL. The .def file is the export surface: without it the
#    host links and then fails at the first P/Invoke.
Step 'building studioscore_core.dll'
$abiSources = @(Get-ChildItem Sources/StudioCoreABI -Filter *.swift |
    ForEach-Object { $_.FullName })
$dll = Join-Path $nativeDir 'studioscore_core.dll'
$def = Join-Path $root 'Windows/native/studioscore_core.def'
& swiftc -O -module-name StudioCoreABI -module-cache-path $cacheDir `
    -I $nativeDir `
    -emit-library -o $dll `
    -Xlinker "/DEF:$def" `
    $abiSources (Join-Path $nativeDir 'StudioCore.lib')
Assert-ExitCode 'StudioCoreABI DLL link'

$expectedExports = @(
    'sc_core_abi_version', 'sc_core_bytes_release', 'sc_project_read',
    'sc_project_write', 'sc_render_plan', 'sc_history_create',
    'sc_history_destroy', 'sc_history_commit', 'sc_history_undo',
    'sc_history_redo', 'sc_history_flags', 'sc_history_mark_clean',
    'sc_history_is_dirty')
$dumpbin = Get-Command dumpbin -ErrorAction SilentlyContinue
if ($dumpbin) {
    Step 'checking the DLL export table'
    $exports = & dumpbin /exports $dll | Out-String
    foreach ($symbol in $expectedExports) {
        if ($exports -notmatch "(?m)^\s+\d+\s+[0-9A-Fa-f]+\s+[0-9A-Fa-f]+\s+$symbol\s*$") {
            throw "studioscore_core.dll does not export $symbol"
        }
    }
    Write-Host "   all $($expectedExports.Count) exports present"
} else {
    Write-Host '   note: dumpbin is not on PATH; the host tests prove the exports'
}

# 3. The Swift runtime the DLL needs. A machine without the toolchain installed
#    must still run the app, so the runtime DLLs are copied next to the exe.
#
#    The set is computed, not globbed. tools/windows-payload.py starts from the
#    seed names in the rule table, walks the real PE import and delay-import
#    tables of every module it decides to keep, and stops with a failure if any
#    import cannot be satisfied from the toolchain directories. A broad
#    `Get-ChildItem -Filter *.dll` cannot do that: it copies whatever the
#    directory happens to hold, which is how 99 SwiftPM / Swift Build / compiler
#    modules and 12 import libraries and debug symbols reached a 755-file,
#    499,257,409-byte artifact. Writing nothing on an unresolved import is the
#    point - a glob "fixes" that case by shipping the whole toolchain.
Step 'collecting the Swift runtime by rule and import closure'
$targetInfo = & swiftc -print-target-info | ConvertFrom-Json
Assert-ExitCode 'swiftc -print-target-info'
# Only ship Swift's redistributable runtime locations. The directory containing
# swiftc.exe is the compiler toolchain (LLVM, LLDB, SourceKit, SwiftSyntax,
# build-system and indexing tools), not an application runtime directory.
$sourceArgs = @(Resolve-SwiftRuntimeSourceArgs -TargetInfo $targetInfo)
$selectionReport = Join-Path $distDir 'swift-runtime-selection.json'
$selectionProvenance = Join-Path $distDir 'swift-runtime-provenance.tsv'
& $python $payloadTool select --rules $payloadRules --dest $nativeDir `
    --root studioscore_core.dll --overwrite `
    --provenance $selectionProvenance --report $selectionReport @sourceArgs
Assert-ExitCode 'Swift runtime selection'
$selection = Get-Content $selectionReport -Raw | ConvertFrom-Json
Write-Host "   $(@($selection.copied).Count) modules selected, $($selection.copiedBytes) bytes"
if (@($selection.leftOut).Count -gt 0) {
    Write-Host ("   left out {0} toolchain modules ({1:N1} MiB) that no payload import needs" -f
        @($selection.leftOut).Count, ($selection.leftOutBytes / 1MB))
}
# Every one of these names is refused by the rule table, so the check below is a
# second gate rather than the only one. They are kept here because their absence
# is the requirement: if the toolchain ever stops shipping them, nothing breaks.
$toolchainOnlyDlls = @(
    'liblldb.dll', 'sourcekitdInProc.dll', '_InternalSwiftScan.dll',
    'libclang.dll', 'LTO.dll', 'libIndexStore.dll',
    '_InternalSwiftStaticMirror.dll'
)
$payloadRuleTable = Get-Content $payloadRules -Raw | ConvertFrom-Json
$refusedLower = @($payloadRuleTable.refusedNames | ForEach-Object { $_.ToLowerInvariant() })
foreach ($name in $toolchainOnlyDlls) {
    if ($refusedLower -notcontains $name.ToLowerInvariant()) {
        throw "$name is no longer refused by $payloadRules, so the deny table drifted from this script"
    }
}
Write-Host "   the rule table still refuses all $($toolchainOnlyDlls.Count) documented toolchain names"

# 4. The pinned runtime package is verified before anything consumes it, so a
#    cache or feed substitution cannot silently change the shipped CPU provider.
Step 'restoring and verifying the pinned ONNX Runtime package'
& dotnet restore (Join-Path $root 'Windows/RetouchStudio.AI/RetouchStudio.AI.csproj')
Assert-ExitCode 'ONNX Runtime restore'
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } `
    else { Join-Path $env:USERPROFILE '.nuget/packages' }
$nupkg = Join-Path $nugetRoot `
    'microsoft.ml.onnxruntime/1.32.0/microsoft.ml.onnxruntime.1.32.0.nupkg'
if (-not (Test-Path $nupkg)) {
    throw "the pinned ONNX Runtime package is missing at $nupkg"
}
$package = Get-Item $nupkg
$packageHash = (Get-FileHash $nupkg -Algorithm SHA256).Hash.ToLowerInvariant()
if ($package.Length -ne 184391411 -or
    $packageHash -ne 'a9150bc2992cbbb6722070da9910e1ffa989a8bfc67bdd5bb8e745ca755641db') {
    throw "ONNX Runtime package differs: $($package.Length) bytes, SHA-256 $packageHash"
}
Write-Host '   ONNX Runtime 1.32.0 matches the recorded size and SHA-256'

# The worker the tests launch is a framework-dependent publish of the real
# project. The app gets its own self-contained publish under AI/ below.
#
# This publish deliberately keeps its debug symbols: $aiTestDir is a scratch directory that never
# reaches a zip, an MSI or a user's machine, and the symbols are what turn a worker crash on the
# Windows leg into a stack with line numbers. The two publishes below are the ones that ship, and
# they are the ones the rule table's `denyExtensions` applies to.
#
# Because this publish keeps symbols, nothing that ships may be built while its outputs are still
# lying around: the clean which opens step 4b is what stops the shipping publishes reusing them.
Step 'publishing the AI worker for the runtime tests'
& dotnet publish (Join-Path $root 'Windows/RetouchStudio.AI.Worker/RetouchStudio.AI.Worker.csproj') `
    -c $Configuration -r win-x64 --self-contained false -o $aiTestDir
Assert-ExitCode 'AI worker publish'
$env:RETOUCH_AI_WORKER = Join-Path $aiTestDir 'RetouchStudio.AI.Worker.exe'

# The rule tool prints one verdict line and writes the full report; until now this script showed the
# report only when a check FAILED, so a green leg carried no numbers at all and a reader of the log
# could not tell "0 blocking findings" from "the scan never opened a file". This printer restates the
# summary fields of the report the verdict was computed from -- read from that file, never recomputed
# here -- so every payload that passes leaves its counts in the log. It refuses rather than printing
# nothing: a report that stopped being written, or lost a field, cannot pass quietly.
function Show-PayloadSummary([string]$ReportPath, [string]$Label) {
    if (-not (Test-Path $ReportPath -PathType Leaf)) {
        throw "the payload check wrote no report at $ReportPath, so its counts cannot be shown"
    }
    $fields = @('blocking', 'bytes', 'digestCoverage', 'files', 'modules', 'reported', 'verdict')  # key and entry are one change: Docs/CI_GATES.md
    $lines = @(Get-Content $ReportPath | Where-Object {
        $_ -match '^  "([A-Za-z_]+)":' -and $fields -contains $Matches[1] })
    if ($lines.Count -ne $fields.Count) {
        throw "the payload report $ReportPath holds $($lines.Count) of the $($fields.Count) summary fields this script promises to show"
    }
    Write-Host "   payload report ($Label):"
    foreach ($line in $lines) { Write-Host ('     ' + $line.Trim()) }
}

# Issue #157 closed the other way round: a notice the build copies from a committed repo file is
# hashed BEFORE the copy, not only promised in prose after it. This loop used to check existence,
# emptiness and byte count and then PRINT the digest it kept in its own `upstream` string without
# ever comparing it, so a length-neutral rewrite of a licence text shipped with a green log and a
# confident sentence. The expected digest comes from the rule table the payload check consumes
# (Tools/windows-payload-rules.json notices), not from a second literal here, so the copy step and
# R2 cannot drift to different truths; the table's literal copy in `upstream` is still required to
# agree by Tools/test-windows-payload.py, so the report line cannot lie either. A missing pin, an
# ambiguous one or a mismatch throws before a single byte is written into the payload.
function Assert-RulePinnedSource([string]$Leaf, [string]$Source) {
    $entries = @($payloadRuleTable.notices | Where-Object { $_.path -eq $Leaf })
    if ($entries.Count -ne 1) {
        throw "the rule table $payloadRules names $($entries.Count) notices with path '$Leaf', not exactly one, so this copy step has no single digest to verify against"
    }
    $pinned = [string]$entries[0].sha256
    if (-not $pinned) {
        throw "the rule table $payloadRules pins no sha256 for payload leaf '$Leaf', so copying '$Source' would ship a byte-for-byte promise nothing checks"
    }
    if ($pinned -notmatch '^[0-9a-fA-F]{64}$') {
        throw "$payloadRules pins '$pinned' as the sha256 for payload leaf '$Leaf', which is not 64 hexadecimal characters, so no comparison against it could prove anything"
    }
    # -ErrorAction Stop is written here rather than inherited: the script does set
    # $ErrorActionPreference = 'Stop' at the top, but a gate whose teeth depend on a
    # host-wide preference is a gate a caller can relax. A digest the tool could not
    # produce is its own failure, and it must not arrive as an empty string that
    # compares unequal to the pin and then gets reported as a byte mismatch.
    $actual = [string](Get-FileHash -Path $Source -Algorithm SHA256 -ErrorAction Stop).Hash
    if (-not $actual) {
        throw "Get-FileHash produced no digest for '$Source', so the byte-for-byte promise for payload leaf '$Leaf' is unattested; refusing to copy a licence text the hash tool could not measure"
    }
    $actual = $actual.ToLowerInvariant()
    if ($actual -ne $pinned.ToLowerInvariant()) {
        throw "'$Source' hashes to $actual, but $payloadRules pins $pinned for payload leaf '$Leaf'; refusing to copy a licence text whose bytes are not the bytes the table promises"
    }
    return $actual
}

# 4b. A self-contained publish, so the folder runs from a zip with no installed
#     .NET runtime.
if (-not $SkipPublish) {
    # -p:DebugType=none is only an instruction to a compile step that MSBuild may decide to skip, so
    # the intermediates the earlier publishes produced are removed first. Deleting the configuration
    # subfolder rather than the whole obj directory keeps `project.assets.json` and the generated
    # NuGet props intact, so nothing has to re-resolve the ONNX Runtime package this script verified
    # above; deleting bin as well matters because a project reference is satisfied from the referenced
    # project's output folder, which is where the symbol-bearing DLL actually sat.
    #
    # The glob is limited to the managed project directories, and only the current configuration is
    # touched. Windows/native and Windows/installer are deliberately outside it: the Swift DLL this run
    # built lives under build/, and the WiX step below owns its own outputs.
    Step 'clearing the managed intermediates the shipping publishes consume'
    $staleIntermediates = @(foreach ($project in Get-ChildItem (Join-Path $root 'Windows') -Directory -Filter 'RetouchStudio.*') {
        foreach ($leaf in @('bin', 'obj')) {
            $intermediate = Join-Path (Join-Path $project.FullName $leaf) $Configuration
            if (Test-Path $intermediate) { $intermediate }
        }
    })
    foreach ($intermediate in $staleIntermediates) { Remove-Item $intermediate -Recurse -Force }
    # Fail closed, in the same shape as the prune guard below: a directory which refuses to go would
    # leave this run publishing from the very intermediates it just promised to discard, and a warm
    # obj is silent -- the payload check is the only thing that would ever notice. Finding nothing to
    # delete is not a failure: an untouched tree is already cold, which is the state this step wants.
    $cleanSurvivors = @($staleIntermediates | Where-Object { Test-Path $_ })
    if ($cleanSurvivors.Count -ne 0) {
        throw "managed intermediate(s) survived the clean: $($cleanSurvivors -join ', ')"
    }
    Write-Host "   removed $($staleIntermediates.Count) managed $Configuration intermediate(s) before publishing"

    Step 'publishing the WPF host (win-x64, self-contained)'
    # The assembly takes the same version as the zip and the MSI. Without this
    # the binary keeps Directory.Build.props' Version while the artifacts are
    # named from the tag, so a release would ship a mislabelled executable.
    #
    # DebugType/DebugSymbols are set here, and not only pruned below, because `dotnet publish` emits
    # a .pdb beside every assembly it produces by default: the payload the round-18 review audited
    # carried four root .pdb files and two under AI/. Suppressing emission at the publish is the
    # difference between "the shipped tree never contains debug symbols" and "some later step deletes
    # them if it runs", and the prune below is there to catch what suppression cannot reach.
    #
    # The clean immediately above exists because those two flags alone did not work, and the reason is
    # worth keeping. Run 47038400556 reported five first-party `D:\a\` blocks; the bytes of its own
    # artifact (build-windows-app-publish, sha-256 3dc1839d4eb3fae9...) say they were two different
    # defects and only three of them belong to this script:
    #   RetouchStudio.AI.dll and AI/RetouchStudio.AI.dll, both at file offset 0x18540 with the same
    #   debug-directory GUID b838ea91..., carry the CodeView record `D:\a\RetouchStudio\RetouchStudio\
    #   Windows\RetouchStudio.AI\obj\Release\net10.0\RetouchStudio.AI.pdb`, and AI/RetouchStudio.AI.
    #   Worker.dll at 0x2444 carries the same kind of record for `obj\Release\net10.0\win-x64\`.
    # An assembly's debug directory is written by the compile that produced it, and both obj paths
    # above belong to the AI-worker test publish above: it deliberately keeps symbols, and DebugType
    # is not an input to MSBuild's up-to-date check, so the shipping publish reused the symbol-bearing
    # binary instead of recompiling it. The flags were real and the step they configure never ran.
    # The same artifact proves the flags themselves are correct: RetouchStudio.dll,
    # RetouchStudio.Core.dll and RetouchStudio.Imaging.dll were compiled cold by this publish, at the
    # same command line and including the project references, and none of the three carries a record.
    #
    # PathMap, ContinuousIntegrationBuild and Deterministic do not reach this at all: they rewrite the
    # source paths recorded inside a PDB, and the finding is the PDB path in the debug directory of an
    # assembly whose compile was skipped.
    & dotnet publish (Join-Path $root 'Windows/RetouchStudio.App/RetouchStudio.App.csproj') `
        -c $Configuration -r win-x64 --self-contained true -o $appDir `
        -p:Version=$PackageVersion -p:DebugType=none -p:DebugSymbols=false
    Assert-ExitCode 'dotnet publish'

    Step 'publishing the AI worker and its native payload into the app'
    $appAiDir = Join-Path $appDir 'AI'
    & dotnet publish (Join-Path $root 'Windows/RetouchStudio.AI.Worker/RetouchStudio.AI.Worker.csproj') `
        -c $Configuration -r win-x64 --self-contained true -o $appAiDir `
        -p:Version=$PackageVersion -p:DebugType=none -p:DebugSymbols=false
    Assert-ExitCode 'AI worker app publish'

    # The package's licence and third-party notices travel beside the native
    # payload they cover, and they are required. This loop used to be guarded by
    # `if (Test-Path $source)`, so a package layout that stopped shipping them
    # produced a payload with no notice and a green build. Each notice must now
    # exist, be non-empty, survive the copy with the same byte count, and then
    # satisfy the rule table's size floor and content markers in the check below.
    foreach ($notice in @('LICENSE', 'ThirdPartyNotices.txt')) {
        $source = Join-Path (Split-Path $nupkg -Parent) $notice
        if (-not (Test-Path $source -PathType Leaf)) {
            throw "the ONNX Runtime package ships no $notice (looked in $(Split-Path $nupkg -Parent))"
        }
        $sourceLength = (Get-Item $source).Length
        if ($sourceLength -eq 0) {
            throw "the ONNX Runtime package's $notice is empty"
        }
        Copy-Item $source (Join-Path $appAiDir $notice) -Force
        $landed = Join-Path $appAiDir $notice
        if (-not (Test-Path $landed -PathType Leaf)) {
            throw "$notice was not copied into $appAiDir"
        }
        if ((Get-Item $landed).Length -ne $sourceLength) {
            throw "$notice changed size during the copy: $sourceLength to $((Get-Item $landed).Length)"
        }
        Write-Host "   $notice ($sourceLength bytes) travels with the native payload"
    }

    # The app's own licence and the runtime attribution index ride in the payload
    # root. Both sources are committed repo files, so no licence text is authored
    # at build time, and they must land before 'verifying the payload against the
    # packaging rules': Tools/windows-payload.py has no allow-list, so a file that
    # is not inside the payload here can never be checked, and heat later harvests
    # exactly these bytes into the MSI. The rule table names both paths with a
    # size floor, content markers and the sha256 of the committed bytes it expects
    # (Tools/windows-payload-rules.json notices), and this loop verifies that digest
    # before the copy, so a repo file whose bytes moved cannot reach the payload.
    foreach ($licence in @(
            @{ source = (Join-Path $root 'LICENSE');                         leaf = 'LICENSE.txt';
               origin = 'the committed repo file LICENSE (the app owns this MIT text) sha256 741c5b70861579af5830f059f088d87ac9645de4e441b274e58c62a7784aefcd'},
            @{ source = (Join-Path $root 'Windows/THIRD_PARTY_NOTICES.txt'); leaf = 'NOTICES.txt';
               origin = 'the committed repo file Windows/THIRD_PARTY_NOTICES.txt (the attribution index) sha256 f3fe9c67f7eb5718d18c2ead2525413938c3f881f599c4efbbd1e4351d135bd0'})) {
        $licenceSource = $licence.source
        if (-not (Test-Path $licenceSource -PathType Leaf)) {
            throw "the licence source '$licenceSource' is missing; the payload cannot ship an unattributed build"
        }
        $licenceLength = (Get-Item $licenceSource).Length
        if ($licenceLength -eq 0) {
            throw "the licence source '$licenceSource' is empty"
        }
        $licenceDigest = Assert-RulePinnedSource $licence.leaf $licenceSource
        Copy-Item $licenceSource (Join-Path $appDir $licence.leaf) -Force -ErrorAction Stop
        $landedLicence = Join-Path $appDir $licence.leaf
        if (-not (Test-Path $landedLicence -PathType Leaf)) {
            throw "the licence file '$($licence.leaf)' did not land in the payload root"
        }
        if ((Get-Item $landedLicence).Length -ne $licenceLength) {
            throw "$($licence.leaf) changed size during the copy: $licenceLength to $((Get-Item $landedLicence).Length)"
        }
        Write-Host "   licence file $($licence.leaf): ($licenceLength bytes) verified against the rule table pin $licenceDigest, then copied byte for byte from '$licenceSource' ($($licence.origin))"
    }

    # The Swift runtime and the self-contained .NET/WPF runtime are redistributed
    # inside this package, so the attribution design the macOS bundle already
    # follows applies to them too: a redistributed component ships its own licence
    # text and the index points at it. Both texts are vendored in the repository
    # under Windows/notices/ -- fetched from their pinned upstream tags and
    # SHA-256 verified when they landed -- because the runner cannot supply them:
    # the .NET runtime packages carry only a licence expression with no licence
    # file, and the Windows runner evidence shows no Swift licence file in any
    # path the build touches. Copy the vendored bytes; never author, paraphrase
    # or fetch licence text at build time. The same proof ladder as the two loops
    # above applies -- the file must exist, be non-empty, hash to the sha256 the rule
    # table pins for it (checked before the copy, so an unchecked byte-for-byte
    # promise never enters the payload) and land with the same byte count -- and the
    # rule table then holds all four paths to size floors and content markers in the
    # check below. A runner toolchain that does carry a
    # licence file is only probed and reported, never read as a source, so an
    # absent or relocated runner file can never redden this leg: a declared gap
    # is a repository decision, not something a build invents to stay green.
    $vendoredNotices = @(
        @{ source = (Join-Path $root 'Windows/notices/dotnet-LICENSE.txt');
           leaf = 'dotnet-LICENSE.txt';
           upstream = 'dotnet/runtime v10.0.15 LICENSE.TXT sha256 cfc21f5e8bd655ae997eec916138b707b1d290b83272c02a95c9f821b8c87310' },
        @{ source = (Join-Path $root 'Windows/notices/dotnet-ThirdPartyNotices.txt');
           leaf = 'dotnet-ThirdPartyNotices.txt';
           upstream = 'dotnet/runtime v10.0.15 THIRD-PARTY-NOTICES.TXT sha256 66f1d4e44973185519bb4aa8a9718eb22fc7af2cc532e3ae9cfc4c127ee7fc54' },
        @{ source = (Join-Path $root 'Windows/notices/swift-LICENSE.txt');
           leaf = 'swift-LICENSE.txt';
           upstream = 'swiftlang/swift swift-6.4.2-RELEASE LICENSE.txt sha256 770af8291f708538d8ff885a0bbc4e045cd700531741c4f99528d435c14d7f55' },
        @{ source = (Join-Path $root 'Windows/notices/foundation-LICENSE.txt');
           leaf = 'foundation-LICENSE.txt';
           upstream = 'swiftlang/swift-corelibs-foundation swift-6.4.2-RELEASE LICENSE sha256 0ca84095d1de77cad1a866ebbad28f8db98a0826c6055d92b0608c5baa1643e2' })
    foreach ($notice in $vendoredNotices) {
        if (-not (Test-Path $notice.source -PathType Leaf)) {
            throw "the vendored licence source '$($notice.source)' is missing; the payload cannot ship an unattributed build"
        }
        $noticeLength = (Get-Item $notice.source).Length
        if ($noticeLength -eq 0) {
            throw "the vendored licence source '$($notice.source)' is empty"
        }
        $noticeDigest = Assert-RulePinnedSource $notice.leaf $notice.source
        Copy-Item $notice.source (Join-Path $appDir $notice.leaf) -Force -ErrorAction Stop
        $landedNotice = Join-Path $appDir $notice.leaf
        if (-not (Test-Path $landedNotice -PathType Leaf)) {
            throw "$($notice.leaf) did not land in the payload root"
        }
        if ((Get-Item $landedNotice).Length -ne $noticeLength) {
            throw "$($notice.leaf) changed size during the copy: $noticeLength to $((Get-Item $landedNotice).Length)"
        }
        Write-Host "   licence text $($notice.leaf): ($noticeLength bytes) verified against the rule table pin $noticeDigest, then copied byte for byte from the vendored Windows/notices/$($notice.leaf) (upstream $($notice.upstream))"
    }
    foreach ($probe in @(
            @{ name = 'dotnet install'; path = Join-Path (Split-Path (Get-Command dotnet).Source -Parent) 'LICENSE.txt' },
            @{ name = 'swift toolchain'; path = Join-Path (Split-Path (Get-Command swiftc).Source -Parent) 'LICENSE.txt' })) {
        if (Test-Path $probe.path -PathType Leaf) {
            Write-Host "   notice probe: the $($probe.name) carries a licence file at '$($probe.path)' (report only; the vendored copy is the shipped source)"
        } else {
            Write-Host "   notice probe: no licence file beside the $($probe.name) at '$($probe.path)' (report only; the vendored copy is the shipped source)"
        }
    }

    # Copy exactly what the closure selected, not whatever the native directory
    # accumulated. StudioCore.lib, the .swiftmodule and any object file the link
    # step left behind stay out of the app.
    foreach ($entry in @($selection.copied)) {
        Copy-Item (Join-Path $nativeDir $entry.name) $appDir -Force
        if (-not (Test-Path (Join-Path $appDir $entry.name) -PathType Leaf)) {
            throw "$($entry.name) did not reach the app payload"
        }
    }
    Write-Host "   $(@($selection.copied).Count) runtime modules copied from the selection"

    # 4c-codeview. Clear the Microsoft template's CodeView disclosure out of the two shipping
    # apphosts. `dotnet publish` renames the runtime pack's prebuilt `apphost.exe`; that template
    # was linked on Microsoft's own CI and its IMAGE_DEBUG_TYPE_CODEVIEW record names
    # D:\a\_work\1\s\src\runtime\...\apphost.pdb at file offset 0x21644 in both files. No MSBuild
    # property reaches those bytes -- DebugType/DebugSymbols below act on the compile of our
    # assembly, not on a launcher that was already linked -- so the only honest options were to
    # stop shipping an apphost (breaks the double-click entry point), to reclassify our own
    # filename as third-party (a detector change to make the gate pass), or to remove the
    # disclosure. This is the third. The tool is confined to the two named paths, writes only a
    # disclosing CodeView record and that record's own directory entry, keeps the file byte count
    # identical, and refuses non-zero on anything it cannot verify, so a payload with the
    # disclosure left in still fails the check below rather than passing a weaker one.
    Step 'clearing the apphost CodeView disclosures'
    # The needles come from --rules, not from the command line: a pattern ending in a backslash is
    # mangled by $PSNativeCommandArgumentPassing's legacy value, and reading them from the table
    # keeps one source of truth for what counts as a disclosure.
    $stripTargets = @((Join-Path $appDir 'RetouchStudio.exe'),
                     (Join-Path $appAiDir 'RetouchStudio.AI.Worker.exe'))
    $stripArgs = @($stripTool, '--rules', $payloadRules)
    foreach ($target in $stripTargets) { $stripArgs += @('--target', $target) }
    $stripOut = @(& $python @stripArgs 2>&1)
    foreach ($line in $stripOut) { Write-Host "   $line" }
    if ($LASTEXITCODE -ne 0) {
        Write-Host "APPHOST CODEVIEW STRIP: FAIL ($stripTool exited $LASTEXITCODE)"
        throw "Tools/strip-apphost-codeview.py exited $LASTEXITCODE; the apphost disclosures are unresolved and the payload would ship a build path"
    }
    # The tool's own verdict line, not just its exit code, because a call replaced by a stub exits 0.
    if (@($stripOut -match '^APPHOST CODEVIEW STRIP: PASS$').Count -eq 0) {
        Write-Host 'APPHOST CODEVIEW STRIP: FAIL (exited 0 with no verdict line)'
        throw "$stripTool exited 0 without printing its verdict, so a strip which ran cannot be told apart from a call which never happened"
    }
    foreach ($target in $stripTargets) {
        if (-not (Test-Path $target -PathType Leaf)) {
            throw "the apphost $target is missing from the payload after the CodeView clear"
        }
    }

    # 4c-pre. Prune the build artifacts a publish and a native package produce but a runnable payload
    # never needs. This is where a static-import library arrives even with symbol emission switched
    # off above: the ONNX Runtime package ships onnxruntime.lib, onnxruntime_providers_azure.lib and
    # onnxruntime_providers_shared.lib beside the DLLs the import closure needs, and the payload the
    # round-18 review audited carried six .lib files totalling 43,852,960 bytes and six .pdb files
    # totalling 188,340 bytes. All twelve are denied by Tools/windows-payload-rules.json:205-208 at
    # block severity, so the honest reading is that the new gate refuses the old artifact -- which is
    # the correct verdict for a payload, and a guaranteed red Windows leg for a build script that had
    # no way to produce anything else. Pruning here, then proving the prune, is the fix; the rule
    # check below stays the decider, because a prune that silently missed a file is exactly the
    # failure this round exists to close. Only the symbol and object family is pruned: .met, .cs,
    # .wxs, .jsx and .stat are left to refuse loudly, because a Swift module metadata file or a
    # C# source file in a shipped payload is a leak to investigate, not housekeeping to hide.
    $artifactExtensions = @($payloadRuleTable.buildArtifacts.pruneExtensions)
    if ($artifactExtensions.Count -eq 0) {
        throw "$payloadRules carries no buildArtifacts.pruneExtensions, so the payload has no defined build-artifact prune"
    }
    # The prune list comes from the rule table, and it is only allowed to name extensions the table
    # already denies. Without this check the list could grow to an extension the check accepts, which
    # would delete a file that should have been shipped and turn the gate into a cover-up.
    foreach ($extension in $artifactExtensions) {
        if ($extension -notin $payloadRuleTable.denyExtensions.PSObject.Properties.Name) {
            throw "buildArtifacts.pruneExtensions names $extension, which denyExtensions does not deny: pruning it would remove a file the rule check would have accepted"
        }
    }
    $prunable = @(Get-ChildItem $appDir -File -Recurse |
        Where-Object { $_.Extension -in $artifactExtensions })
    if ($prunable.Count -gt 0) {
        $prunedBytes = ($prunable | Measure-Object -Property Length -Sum).Sum
        foreach ($artifact in $prunable) {
            Write-Host ("   pruning {0} ({1:N0} bytes, {2})" -f
                $artifact.FullName.Substring($appDir.Length + 1), $artifact.Length, $artifact.Extension)
            Remove-Item $artifact.FullName -Force
        }
        Write-Host ("   {0} build artifacts pruned from the app payload ({1:N0} bytes)" -f
            $prunable.Count, $prunedBytes)
    }
    $survivors = @(Get-ChildItem $appDir -File -Recurse |
        Where-Object { $_.Extension -in $artifactExtensions })
    if ($survivors.Count -ne 0) {
        throw "$($survivors.Count) build artifact(s) survived the prune: " +
            (($survivors | ForEach-Object { $_.Name }) -join ', ')
    }
    Write-Host '   no static-import library or debug symbol remains in the app payload'
    # The sentence above is prose a reader parses; this line is the machine-checkable verdict the
    # Windows App assert step needles. It is emitted only after the survivor guard has refused a
    # non-empty list, so a prune loop that was deleted, commented out or short-circuited prints
    # nothing and turns the leg red -- the same fail-closed shape `WINDOWS PAYLOAD CHECK:` has from
    # Tools/windows-payload.py.
    Write-Host 'WINDOWS PAYLOAD PRUNE: PASS'

    # 4c. The assembled payload is verified against the rule table before it is
    # packaged: required files, notice bytes, denied extensions, refused names,
    # directory layout, the executables allow-list, module architecture, the
    # import closure and the packaged version identity. This replaces a scan that
    # looked only at the root of $appDir and only for seven names.
    Step 'verifying the payload against the packaging rules'
    $payloadManifest = Join-Path $distDir 'windows-payload-manifest.tsv'
    $payloadReport = Join-Path $distDir 'windows-payload-report.json'
    & $python $payloadTool check --rules $payloadRules --payload $appDir `
        --version $PackageVersion --manifest-out $payloadManifest `
        --report-out $payloadReport
    if ($LASTEXITCODE -ne 0) {
        Get-Content $payloadReport -Raw | Write-Host
        throw "the payload violates the packaging rules (exit $LASTEXITCODE); see $payloadReport"
    }
    Show-PayloadSummary $payloadReport 'app'

    # The rule gate above is what makes this sentence true, so it is reported from the site that is
    # decided by the gate rather than from a hand-written file loop: 'AI/RetouchStudio.AI.Worker.exe',
    # 'AI/RetouchStudio.AI.dll' and 'AI/onnxruntime.dll' are entries 11, 12 and 15 of the required
    # list in Tools/windows-payload-rules.json (:231-235), and a payload missing any of them exits
    # non-zero above. Round 18 review found the sentence itself had been dropped when the old
    # three-file Test-Path loop was replaced by the rule check, while ci.yml's unchanged
    # "Assert every Windows verdict was reported" needle still demanded it -- a guaranteed red
    # Windows App leg on a green build, not a cosmetic log line. The other four needles in that loop
    # were audited in the same pass and all four are still emitted (two from this script, two from
    # Windows/RetouchStudio.AI.Tests/Program.cs, unchanged from the base head).
    Write-Host '   AI worker, protocol library and ORT CPU payload present'

    $appBytes = (Get-ChildItem $appDir -File -Recurse | Measure-Object -Property Length -Sum).Sum
    Write-Host ("   app payload: {0:N1} MiB" -f ($appBytes / 1MB))
    Write-Host "   app published to $appDir"
}

# 5. The headless checks run against the same DLL the app loads.
if (-not $SkipTests) {
    Step 'running the Windows host tests'
    $env:PATH = $nativeDir + ';' + $env:PATH
    & dotnet run --project (Join-Path $root 'Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj') `
        -c $Configuration
    Assert-ExitCode 'host tests'

    # A real worker process, a real named pipe and a real Job Object: this is
    # the evidence that the C# runtime speaks protocol 2, not just that it
    # compiles. The same executable then runs the W5-2 model-store matrix
    # (loopback server, real child locks and crash boundaries).
    Step 'running the AI runtime and model-store tests'
    $env:RETOUCH_TESTS_ROOT = $root
    & dotnet run --project (Join-Path $root 'Windows/RetouchStudio.AI.Tests/RetouchStudio.AI.Tests.csproj') `
        -c $Configuration
    Assert-ExitCode 'AI runtime tests'
}


# 6. A real window from the published exe is the only proof that the GUI, the
#    XAML and the native core all start together. A hosted runner session does
#    not always report MainWindowHandle, so the window writes a marker from its
#    Loaded handler; a window handle is still reported when the session has one.
function Invoke-GuiSmoke([string]$Exe, [string]$Label) {
    if (-not (Test-Path $Exe)) {
        throw "$Exe was not published"
    }
    $temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [System.IO.Path]::GetTempPath() }
    $marker = Join-Path $temp 'retouchstudio-smoke.txt'
    $stdout = Join-Path $temp 'retouchstudio-smoke.out'
    $stderr = Join-Path $temp 'retouchstudio-smoke.err'
    Remove-Item $marker, $stdout, $stderr -ErrorAction SilentlyContinue
    # A modal error dialog would itself be a window, so the failure path prints
    # to stderr instead of showing one during the smoke run.
    $env:RETOUCHSTUDIO_NO_DIALOG = '1'
    $env:RETOUCHSTUDIO_SMOKE = $marker
    # The clock runs from process start to the window's Loaded marker, so the
    # line reports a real start-up time on this runner. It is recorded, not
    # gated: a hosted runner's first window is too noisy for a budget.
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process -FilePath $Exe -PassThru `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $title = $null
    $exitCode = $null
    $handle = 0
    $loadedMs = -1
    for ($attempt = 0; $attempt -lt 300; $attempt++) {
        Start-Sleep -Milliseconds 100
        $process.Refresh()
        if ($process.HasExited) {
            $exitCode = $process.ExitCode
            break
        }
        $handle = $process.MainWindowHandle
        if (Test-Path $marker) {
            $title = (Get-Content $marker -Raw).Trim()
            $loadedMs = $watch.ElapsedMilliseconds
            break
        }
    }
    if (-not $process.HasExited) {
        Stop-Process -Id $process.Id -Force
        # Stop-Process -Force is asynchronous: the kernel may still be tearing
        # the process down when the next line runs. Poll the known pid until
        # it is really gone (or the named budget passes) so a smoke run cannot
        # leave a handle behind for later cleanup to trip over. An already
        # exited process returns from HasExited without a single sleep.
        $exitDeadline = (Get-Date).AddSeconds($script:guiSmokeExitWaitSeconds)
        $process.Refresh()
        while (-not $process.HasExited) {
            if ((Get-Date) -ge $exitDeadline) {
                Write-Host "   smoke: pid $($process.Id) had not exited after ${script:guiSmokeExitWaitSeconds}s of Stop-Process"
                break
            }
            Start-Sleep -Milliseconds 200
            $process.Refresh()
        }
    }
    Remove-Item Env:RETOUCHSTUDIO_NO_DIALOG, Env:RETOUCHSTUDIO_SMOKE -ErrorAction SilentlyContinue
    if ($null -eq $title) {
        $errors = if (Test-Path $stderr) { (Get-Content $stderr -Raw).Trim() } else { '' }
        if ($null -ne $exitCode) {
            throw "the app exited with $exitCode before loading a window. stderr: $errors"
        }
        throw "the app ran but its window never loaded (handle $handle). stderr: $errors"
    }
    Write-Host "   the $Label app loaded its window in $loadedMs ms: '$title' (native handle $handle)"
}

if (-not $SkipGuiSmoke -and -not $SkipPublish) {
    Step 'smoke-running the published app'
    Invoke-GuiSmoke (Join-Path $appDir 'RetouchStudio.exe') 'published'
}

# 6b. A window proves the app starts; it does not prove a click reaches the
#     renderer. An automation client drives the published exe through its own
#     Open and Export dialogs, moves the Exposure slider and decodes the file
#     it wrote. An isolated recovery folder keeps a stale copy off the screen.
if (-not $SkipUiSmoke -and -not $SkipGuiSmoke -and -not $SkipPublish) {
    Step 'driving the published app through Windows UI Automation'
    $uiTemp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [System.IO.Path]::GetTempPath() }
    $uiOutput = Join-Path $uiTemp 'retouchstudio-ui-export.jpg'
    $uiProject = Join-Path $root 'Windows/RetouchStudio.UiTests/RetouchStudio.UiTests.csproj'
    $uiApp = Join-Path $appDir 'RetouchStudio.exe'
    $uiPhoto = Join-Path $root 'Tests/Corpus/Fixtures/F01_portrait_srgb_8.png'
    # Cycle 2 default allowlist. The six authorized modes run ungated below, in the
    # same order and with the same labels they always had; each of the nine HOLD
    # modes runs only inside an `if ($AllowUiHoldModes)` region, so without the
    # switch its harness process is never started at all — not skipped after the
    # fact — and no export can be written. The opt-in token is set for the child
    # processes inside the opt-in region only, mirroring the refusal in
    # Windows/RetouchStudio.UiTests/Program.cs; a stale inherited value is cleared
    # first, and the token is removed again at the end of this step.
    $uiAuthorizedModes = @('recovery', 'recoveryno', 'guard', 'compare', 'zoom', 'workspace')
    $uiHoldModes = @('golden', 'project', 'batch', 'crop', 'batchcancel', 'errors', 'drop', 'exportcancel', 'exportclose')
    if ($AllowUiHoldModes) {
        $env:RETOUCHSTUDIO_UI_ALLOW_HOLD = '1'
        Write-Host 'UI SMOKE: -AllowUiHoldModes passed; the nine HOLD modes are opted in'
    } else {
        Remove-Item Env:RETOUCHSTUDIO_UI_ALLOW_HOLD -ErrorAction SilentlyContinue
        Write-Host "UI SMOKE: the nine HOLD modes ($($uiHoldModes -join ', ')) are NOT invoked; only the six authorized modes run ($($uiAuthorizedModes -join ', ')). Pass -AllowUiHoldModes to opt in."
    }
    if ($AllowUiHoldModes) {
        & dotnet run --project $uiProject -c $Configuration -- $uiApp $uiPhoto $uiOutput
        Assert-ExitCode 'UI host tests'
    } else {
        Write-Host "UI SMOKE: HOLD mode 'golden' skipped (not invoked)"
    }

    # The launch prompt for an unsaved copy is a message box no headless test
    # can answer, so a copy is seeded and the prompt is driven the same way.
    $uiRecoveryOutput = Join-Path $uiTemp 'retouchstudio-ui-recovery.jpg'
    & dotnet run --project $uiProject -c $Configuration -- `
        $uiApp $uiPhoto $uiRecoveryOutput recovery
    Assert-ExitCode 'UI recovery tests'

    # The other answer: "No" must drop that copy and leave the next launch quiet.
    $uiDeclineOutput = Join-Path $uiTemp 'retouchstudio-ui-recovery-no.jpg'
    & dotnet run --project $uiProject -c $Configuration -- `
        $uiApp $uiPhoto $uiDeclineOutput recoveryno
    Assert-ExitCode 'UI recovery decline tests'

    # Export must name the edits this host cannot render; "No" writes nothing.
    $uiGuardOutput = Join-Path $uiTemp 'retouchstudio-ui-guard.jpg'
    & dotnet run --project $uiProject -c $Configuration -- `
        $uiApp $uiPhoto $uiGuardOutput guard
    Assert-ExitCode 'UI guard tests'

    # Save Project carries the edit through its dialog; Undo must reach history.
    $uiProjectOutput = Join-Path $uiTemp 'retouchstudio-ui-project.jpg'
    if ($AllowUiHoldModes) {
        & dotnet run --project $uiProject -c $Configuration -- `
            $uiApp $uiPhoto $uiProjectOutput project
        Assert-ExitCode 'UI project tests'
    } else {
        Write-Host "UI SMOKE: HOLD mode 'project' skipped (not invoked)"
    }

    # Batch export runs from the UI: photo picker, folder picker, written file.
    $uiBatchOutput = Join-Path $uiTemp 'retouchstudio-ui-batch.jpg'
    if ($AllowUiHoldModes) {
        & dotnet run --project $uiProject -c $Configuration -- `
            $uiApp $uiPhoto $uiBatchOutput batch
        Assert-ExitCode 'UI batch tests'
    } else {
        Write-Host "UI SMOKE: HOLD mode 'batch' skipped (not invoked)"
    }

    # A crop is drawn by a pointer gesture, which no UIA pattern can express:
    # the corner handle is dragged with real mouse input and the exported
    # frame must equal the size the overlay shows.
    $uiCropOutput = Join-Path $uiTemp 'retouchstudio-ui-crop.jpg'
    if ($AllowUiHoldModes) {
        & dotnet run --project $uiProject -c $Configuration -- `
            $uiApp $uiPhoto $uiCropOutput crop
        Assert-ExitCode 'UI crop tests'
    } else {
        Write-Host "UI SMOKE: HOLD mode 'crop' skipped (not invoked)"
    }

    # The compare divider is dragged the same way; the Thumb's own rectangle is
    # the evidence, because the split line and badges are not in the UIA tree.
    $uiCompareOutput = Join-Path $uiTemp 'retouchstudio-ui-compare.jpg'
    & dotnet run --project $uiProject -c $Configuration -- `
        $uiApp $uiPhoto $uiCompareOutput compare
    Assert-ExitCode 'UI compare tests'

    # Zoom and pan are pointer gestures too: the dock's label reports the zoom,
    # and a screen hash proves the drag moved the photo and Fit restored it.
    $uiZoomOutput = Join-Path $uiTemp 'retouchstudio-ui-zoom.jpg'
    & dotnet run --project $uiProject -c $Configuration -- `
        $uiApp $uiPhoto $uiZoomOutput zoom
    Assert-ExitCode 'UI zoom tests'

    # A running batch is stopped by its own button; the status line names how
    # many photos landed, and the folder must hold exactly that many.
    $uiCancelOutput = Join-Path $uiTemp 'retouchstudio-ui-batch-cancel.jpg'
    if ($AllowUiHoldModes) {
        & dotnet run --project $uiProject -c $Configuration -- `
            $uiApp $uiPhoto $uiCancelOutput batchcancel
        Assert-ExitCode 'UI batch cancel tests'
    } else {
        Write-Host "UI SMOKE: HOLD mode 'batchcancel' skipped (not invoked)"
    }

    # A corrupt photo and a locked destination must each end in a message the
    # person reads, and the failed export must leave the locked file alone.
    $uiErrorOutput = Join-Path $uiTemp 'retouchstudio-ui-errors.jpg'
    if ($AllowUiHoldModes) {
        & dotnet run --project $uiProject -c $Configuration -- `
            $uiApp $uiPhoto $uiErrorOutput errors
        Assert-ExitCode 'UI error tests'
    } else {
        Write-Host "UI SMOKE: HOLD mode 'errors' skipped (not invoked)"
    }

    # Drop-to-open is an OLE drop no UIA pattern can express: a helper drag
    # source drops the photo on the preview. The opened title and the exported
    # file prove the drop reached the same open path the dialogs use.
    $uiDropOutput = Join-Path $uiTemp 'retouchstudio-ui-drop.jpg'
    if ($AllowUiHoldModes) {
        & dotnet run --project $uiProject -c $Configuration -- `
            $uiApp $uiPhoto $uiDropOutput drop
        Assert-ExitCode 'UI drop tests'
    } else {
        Write-Host "UI SMOKE: HOLD mode 'drop' skipped (not invoked)"
    }

    # The single-export Cancel button is clicked while a 24-megapixel 16-bit
    # PNG is still being encoded: nothing may land at the destination and the
    # temp sibling must be gone. The output name is a placeholder; the mode
    # switches it to .png where the export's 16-bit path lives.
    $uiExportCancelOutput = Join-Path $uiTemp 'retouchstudio-ui-export-cancel.jpg'
    if ($AllowUiHoldModes) {
        & dotnet run --project $uiProject -c $Configuration -- `
            $uiApp $uiPhoto $uiExportCancelOutput exportcancel
        Assert-ExitCode 'UI export cancel tests'
    } else {
        Write-Host "UI SMOKE: HOLD mode 'exportcancel' skipped (not invoked)"
    }

    # Closing the window mid-export must cancel the work and let it unwind
    # before the process exits, with the same whole-or-absent destination.
    $uiExportCloseOutput = Join-Path $uiTemp 'retouchstudio-ui-export-close.jpg'
    if ($AllowUiHoldModes) {
        & dotnet run --project $uiProject -c $Configuration -- `
            $uiApp $uiPhoto $uiExportCloseOutput exportclose
        Assert-ExitCode 'UI export close tests'
    } else {
        Write-Host "UI SMOKE: HOLD mode 'exportclose' skipped (not invoked)"
    }

    # Slice S1 drives the shell a person actually uses: the menu bar built from
    # EditorCommandCatalog, its enabled state before and after a document opens,
    # the gestures printed beside the rows, Open Recent through Clear Menu, the
    # tool rail's navigation, and a corrupt open raised as a card inside the
    # window rather than as a dialog in front of it. The output name only locates
    # the corrupt fixture this mode writes beside it; no export is produced.
    $uiWorkspaceOutput = Join-Path $uiTemp 'retouchstudio-ui-workspace.jpg'
    & dotnet run --project $uiProject -c $Configuration -- `
        $uiApp $uiPhoto $uiWorkspaceOutput workspace
    Assert-ExitCode 'UI workspace navigation tests'
    # The opt-in token belongs to this step only; nothing downstream inherits it.
    Remove-Item Env:RETOUCHSTUDIO_UI_ALLOW_HOLD -ErrorAction SilentlyContinue
}

# 7. The zip is what a release would ship, so the artifact itself is extracted
#    and started, not just the publish folder it was made from. Its membership is
#    also compared file by file against the payload the rule check just passed,
#    because Compress-Archive takes `app\*` and can therefore add or lose a file
#    without changing any other verdict.
if (-not $SkipPackage -and -not $SkipGuiSmoke -and -not $SkipPublish) {
    Step 'packaging the published app'
    & (Join-Path $root 'Tools/package-windows.ps1') `
        -AppDir $appDir -Version $PackageVersion -OutputDir $distDir
    Assert-ExitCode 'packaging'

    $zipName = "RetouchStudio-$PackageVersion-windows-x64.zip"
    $zip = Join-Path $distDir $zipName
    $manifest = "$zip.sha256"
    if (-not (Test-Path $zip -PathType Leaf)) { throw "$zip was not written" }
    if (-not (Test-Path $manifest -PathType Leaf)) { throw "$manifest was not written" }
    $recorded = (Get-Content $manifest -Raw).Trim()
    $hash = (Get-FileHash -Path $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($recorded -ne "$hash  $zipName") {
        throw "the zip manifest does not match the zip: '$recorded'"
    }
    $size = (Get-Item $zip).Length
    Write-Host "   $zipName ($size bytes), sha256 $hash"

    Step 'comparing the zip members with the verified payload'
    & $python $payloadTool check --rules $payloadRules --payload $appDir `
        --version $PackageVersion --zip $zip `
        --report-out (Join-Path $distDir 'windows-payload-report-zip.json')
    if ($LASTEXITCODE -ne 0) {
        Get-Content (Join-Path $distDir 'windows-payload-report-zip.json') -Raw | Write-Host
        throw "the zip does not carry exactly the verified payload (exit $LASTEXITCODE)"
    }
    Show-PayloadSummary (Join-Path $distDir 'windows-payload-report-zip.json') 'zip'

    Step 'smoke-running the packaged zip'
    $temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [System.IO.Path]::GetTempPath() }
    $extracted = Join-Path $temp 'retouchstudio-packaged'
    Remove-Item $extracted -Recurse -Force -ErrorAction SilentlyContinue
    Expand-Archive -Path $zip -DestinationPath $extracted
    Invoke-GuiSmoke (Join-Path $extracted 'RetouchStudio.exe') 'packaged'
}

# 8. The MSI is the artifact a user runs, so it is not merely built: it is
#    installed silently, the installed copy is started from Program Files, and
#    it is uninstalled again. A second package with a higher version is then
#    installed over the first, because that is the state a user is in when the
#    next version ships. WiX v3 is not on every developer machine, so the MSI is
#    skipped when the toolset is absent; the CI image has it and proves the
#    whole path.
function Find-Wix([string]$requested) {
    $candidates = @($requested, $env:WIX,
        (Join-Path ${env:ProgramFiles(x86)} 'WiX Toolset v3.14'),
        (Join-Path $env:ProgramFiles 'WiX Toolset v3.14'),
        (Join-Path ${env:ProgramFiles(x86)} 'WiX Toolset v3.11'),
        (Join-Path $env:ProgramFiles 'WiX Toolset v3.11'))
    foreach ($candidate in $candidates) {
        if (-not $candidate) { continue }
        if (Test-Path (Join-Path $candidate 'bin\candle.exe')) { return (Resolve-Path $candidate).Path }
    }
    return $null
}

function Get-InstalledProducts {
    $uninstall = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
    @(Get-ItemProperty $uninstall -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -eq 'Retouch Studio' })
}

function Get-InstallPaths {
    $dir = Join-Path $env:ProgramFiles 'Retouch Studio'
    [pscustomobject]@{
        Dir      = $dir
        Exe      = Join-Path $dir 'RetouchStudio.exe'
        Shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Retouch Studio\Retouch Studio.lnk'
    }
}

function Assert-CleanInstall {
    $paths = Get-InstallPaths
    if (Test-Path $paths.Dir) {
        throw "$($paths.Dir) already exists; the installer proof needs a clean state"
    }
    if (@(Get-InstalledProducts).Count -ne 0) {
        throw 'Retouch Studio is already registered in Programs and Features'
    }
}

function Install-Msi([string]$Msi, [string]$ExpectedVersion) {
    $paths = Get-InstallPaths
    $temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [System.IO.Path]::GetTempPath() }
    $log = Join-Path $temp ("retouchstudio-msi-" + [guid]::NewGuid().ToString('N') + ".log")
    $msiexec = Join-Path $env:WINDIR 'System32\msiexec.exe'
    $install = Start-Process $msiexec -PassThru -Wait -ArgumentList @(
        '/i', "`"$Msi`"", '/qn', '/norestart', '/l*v', "`"$log`"")
    if ($install.ExitCode -notin 0, 3010, 1641) {
        throw "msiexec /i $Msi exited with $($install.ExitCode); see $log"
    }
    if (-not (Test-Path $paths.Exe -PathType Leaf)) {
        throw "the MSI did not install $($paths.Exe); see $log"
    }
    if (-not (Test-Path $paths.Shortcut -PathType Leaf)) {
        throw "the MSI did not create $($paths.Shortcut); see $log"
    }
    $products = @(Get-InstalledProducts)
    if ($products.Count -ne 1) {
        throw "expected one Retouch Studio entry in Programs and Features, found $($products.Count); see $log"
    }
    if ($products[0].DisplayVersion -ne $ExpectedVersion) {
        throw "the installed product reports '$($products[0].DisplayVersion)', not '$ExpectedVersion'; see $log"
    }
    Write-Host "   installed $($paths.Exe) as $($products[0].DisplayVersion)"
}

function Uninstall-Msi([string]$Msi) {
    $paths = Get-InstallPaths
    $temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [System.IO.Path]::GetTempPath() }
    $log = Join-Path $temp ("retouchstudio-msi-uninstall-" + [guid]::NewGuid().ToString('N') + ".log")
    $msiexec = Join-Path $env:WINDIR 'System32\msiexec.exe'
    $uninstall = Start-Process $msiexec -PassThru -Wait -ArgumentList @(
        '/x', "`"$Msi`"", '/qn', '/norestart', '/l*v', "`"$log`"")
    if ($uninstall.ExitCode -notin 0, 3010, 1641) {
        throw "msiexec /x $Msi exited with $($uninstall.ExitCode); see $log"
    }
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        if (-not (Test-Path $paths.Dir)) { break }
        Start-Sleep -Seconds 1
    }
    if (Test-Path $paths.Dir) {
        throw "the uninstall left $($paths.Dir) behind; see $log"
    }
    if (Test-Path $paths.Shortcut) {
        throw "the uninstall left $($paths.Shortcut) behind; see $log"
    }
    if (@(Get-InstalledProducts).Count -ne 0) {
        throw "the uninstall left Retouch Studio in Programs and Features; see $log"
    }
    Write-Host '   uninstalled; the folder, the shortcut and the entry are gone'
}

function Get-MsiVersion([string]$Version) {
    if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)') {
        throw "Version '$Version' has no numeric major.minor.patch prefix"
    }
    "$($matches[1]).$($matches[2]).$($matches[3]).0"
}

function Get-NextPackageVersion([string]$Version) {
    if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)') {
        throw "Version '$Version' has no numeric major.minor.patch prefix"
    }
    $next = "$($matches[1]).$($matches[2]).$([int]$matches[3] + 1)"
    $next + $Version.Substring($matches[0].Length)
}

function Get-MsiFilePaths([string]$Msi, [string]$OutTsv) {
    # Write the MSI's own File table back out as relpath<TAB>bytes<TAB>FileKey,
    # with each row's path rebuilt from the MSI itself. File.FileName is a bare
    # "short|long" name -- the MSI Filename data type puts the 8.3 short name
    # first ("projec~1.txt|Project Status.txt") and never carries a directory
    # -- so the installed location has to come from the Component and Directory
    # tables, relative to INSTALLFOLDER, the directory heat was pointed at
    # (-dr, Tools/package-windows-msi.ps1). Without the reconstruction every
    # payload file in a subdirectory is compared against a generated 8.3 short
    # name it can never equal, which is exactly how the first runner execution
    # of this check failed with 1221 blocking rows. This is how the build
    # proves the installer carries exactly the payload that passed the rule
    # check: heat harvests whatever the folder holds, so a file that entered
    # the publish output also enters the package, and the File table read is
    # what catches that. Windows Installer is part of the operating system, so
    # no third-party library is needed. The objects are late-bound, which in
    # PowerShell means InvokeMember instead of method syntax.
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $installer.GetType().InvokeMember(
        'OpenDatabase', 'InvokeMethod', $null, $installer, @($Msi, 0))

    # Fetch every row of a view and release it before the next query.
    function Read-MsiRows($Database, [string]$Query) {
        $view = $Database.GetType().InvokeMember('OpenView', 'InvokeMethod',
            $null, $Database, @($Query))
        $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
        $records = [System.Collections.Generic.List[object]]::new()
        while ($true) {
            $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
            if ($null -eq $record) { break }
            $records.Add($record)
        }
        $null = $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
        return ,$records
    }
    function Get-MsiString($Record, [int]$Field) {
        return $Record.GetType().InvokeMember('StringData', 'GetProperty', $null, $Record, $Field)
    }
    function Get-LongFilename([string]$Value) {
        # "short|long": the payload-identifying name is the side after the pipe.
        $pipe = $Value.IndexOf('|')
        if ($pipe -ge 0) { return $Value.Substring($pipe + 1) }
        return $Value
    }
    function Get-TargetDirectoryName([string]$DefaultDir) {
        # DefaultDir is "[target-dir-name]:[source-dir-name]" (a bare name
        # serves both sides); the installed tree follows the target side.
        $colon = $DefaultDir.IndexOf(':')
        if ($colon -ge 0) { return (Get-LongFilename $DefaultDir.Substring(0, $colon)) }
        return (Get-LongFilename $DefaultDir)
    }

    function Format-MsiNameSample([string]$Value) {
        # The census lines below print raw table values, so they must never be
        # able to echo a filesystem path back into the runner log: a value with
        # a separator or a drive prefix is replaced wholesale.
        if ($Value -match '[\\/]') { return '<separator-redacted>' }
        if ($Value -match '^[A-Za-z]:') { return '<drive-prefix-redacted>' }
        if ($Value.Length -gt 60) { return $Value.Substring(0, 60) + '...' }
        return $Value
    }

    $componentDirectory = @{}
    foreach ($record in (Read-MsiRows $database 'SELECT `Component`.`Component`, `Component`.`Directory_` FROM `Component`')) {
        $componentDirectory[[string](Get-MsiString $record 1)] = [string](Get-MsiString $record 2)
    }
    $directoryParent = @{}
    $directoryName = @{}
    $defaultDirSamples = [System.Collections.Generic.List[string]]::new()
    foreach ($record in (Read-MsiRows $database 'SELECT `Directory`.`Directory`, `Directory`.`Directory_Parent`, `Directory`.`DefaultDir` FROM `Directory`')) {
        $id = [string](Get-MsiString $record 1)
        $parent = Get-MsiString $record 2
        if ($null -eq $parent) { $parent = '' }
        $directoryParent[$id] = [string]$parent
        $rawDefault = [string](Get-MsiString $record 3)
        if ($defaultDirSamples.Count -lt 5) { $defaultDirSamples.Add($rawDefault) }
        $directoryName[$id] = Get-TargetDirectoryName $rawDefault
    }
    if (-not $directoryName.ContainsKey('INSTALLFOLDER')) {
        # Every reconstructed path is relative to this row. Without it the
        # generator would silently place the whole payload somewhere unknown.
        throw 'the Directory table has no INSTALLFOLDER row; heat did not run with -dr INSTALLFOLDER'
    }

    # Walk a component's directory chain up to INSTALLFOLDER and join the long
    # target names below it. Anything that cannot be placed relative to
    # INSTALLFOLDER -- unknown component, undefined directory, parent cycle,
    # or a chain that leaves the installed tree -- aborts the build naming the
    # offending row, because guessing here would let a misplaced file pass as a
    # payload match or fail as an unrelated path diff.
    function Get-InstalledRelPath([string]$Key, [string]$Component, [string]$FileName) {
        if (-not $componentDirectory.ContainsKey($Component)) {
            throw "File '$Key' names component '$Component', which is not in the Component table"
        }
        $current = $componentDirectory[$Component]
        $segments = [System.Collections.Generic.List[string]]::new()
        $visited = [System.Collections.Generic.List[string]]::new()
        while ($current -and $current -ne 'INSTALLFOLDER') {
            if ($visited -contains $current) {
                throw "Directory table contains a '$current' parent cycle"
            }
            $visited.Add($current)
            if (-not $directoryName.ContainsKey($current)) {
                throw "File '$Key' names directory '$current', which is not defined in the Directory table"
            }
            $segments.Insert(0, $directoryName[$current])
            $current = $directoryParent[$current]
        }
        if ($current -ne 'INSTALLFOLDER') {
            $top = if ($segments.Count -gt 0) { $segments[0] } else { '(none)' }
            throw "File '$Key' installs under directory chain '$($segments -join '/')" +
                " (top '$top'), which does not reach INSTALLFOLDER"
        }
        $long = Get-LongFilename $FileName
        if ($segments.Count -gt 0) {
            return (($segments -join '/') + '/' + $long)
        }
        return $long
    }

    $rows = [System.Collections.Generic.List[string]]::new()
    $pipeRows = 0
    $aliasRows = 0
    $fileNameSamples = [System.Collections.Generic.List[string]]::new()
    foreach ($record in (Read-MsiRows $database 'SELECT `File`.`File`, `File`.`FileName`, `File`.`FileSize`, `File`.`Component_` FROM `File`')) {
        $key = Get-MsiString $record 1
        $name = Get-MsiString $record 2
        $size = Get-MsiString $record 3
        $component = Get-MsiString $record 4
        $text = [string]$name
        if ($text.Contains('|')) {
            $pipeRows = $pipeRows + 1
            $halves = $text.Split('|')
            if ($halves[0] -cne $halves[$halves.Count - 1]) { $aliasRows = $aliasRows + 1 }
        }
        if ($fileNameSamples.Count -lt 5) { $fileNameSamples.Add($text) }
        $rows.Add((Get-InstalledRelPath $key $component $name) + "`t" + $size + "`t" + $key)
    }
    if ($rows.Count -eq 0) {
        throw "$Msi has no File table rows; the installer is not a compressed payload"
    }
    [System.IO.File]::WriteAllText($OutTsv, ($rows -join "`n") + "`n",
        [System.Text.UTF8Encoding]::new($false))
    Write-Host "   recorded $($rows.Count) MSI file rows in $(Split-Path $OutTsv -Leaf)"
    # Bounded raw-column census: it shows, from the package itself, whether
    # WiX really wrote "short|long" File.FileName values and "short|long"
    # DefaultDir values, so a future format change is visible in the log
    # instead of only in a 1221-row comparison failure. Values are sanitized;
    # no absolute runner path is ever printed.
    Write-Host "   msi filename census: $($rows.Count) rows, $pipeRows hold a pipe, $aliasRows hold a distinct short alias"
    Write-Host ("   msi filename samples: " + (($fileNameSamples | ForEach-Object { Format-MsiNameSample $_ }) -join ', '))
    Write-Host ("   msi defaultdir samples: " + (($defaultDirSamples | ForEach-Object { Format-MsiNameSample $_ }) -join ', '))
    return $rows.Count
}

function Build-Msi([string]$Wix, [string]$Version, [string]$OutDir) {
    # The release package goes to dist (it is the upload surface); the
    # upgrade-proof package goes to a caller-supplied temp directory, so a
    # file Windows Installer may still hold after uninstall never enters the
    # published tree and never has to be deleted in-job. Default stays dist
    # for the release build.
    if (-not $OutDir) { $OutDir = $distDir }
    # heat, candle and light write their progress to stdout; Out-Host keeps that
    # in the log without mixing it into this function's return value.
    & (Join-Path $root 'Tools/package-windows-msi.ps1') `
        -AppDir $appDir -Version $Version -OutputDir $OutDir -WixDir $Wix | Out-Host
    Assert-ExitCode 'MSI packaging'
    $name = "RetouchStudio-$Version-windows-x64.msi"
    $path = Join-Path $OutDir $name
    $manifest = "$path.sha256"
    if (-not (Test-Path $path -PathType Leaf)) { throw "$path was not written" }
    if (-not (Test-Path $manifest -PathType Leaf)) { throw "$manifest was not written" }
    $recorded = (Get-Content $manifest -Raw).Trim()
    $hash = (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($recorded -ne "$hash  $name") {
        throw "the MSI manifest does not match the MSI: '$recorded'"
    }
    $size = (Get-Item $path).Length
    Write-Host "   $name ($size bytes), sha256 $hash"
    Get-MsiFilePaths $path "$path.paths.tsv" | Out-Null
    return $path
}

# End-state gate for the published tree. release.yml uploads
# build/windows/dist with the version-blind globs '*.msi' and '*.msi.sha256',
# so the only MSI-family files that may exist when this script finishes are
# the release package and its portable sidecar; when no release package was
# built, no MSI at all may remain. An upgrade-proof artifact, a stale version
# or a duplicate sidecar is listed by leaf name in the throw, never silently
# accepted. This is strictly stronger than the stray-MSI check it replaces.
# Companion diagnostics of the release package (census TSV, payload reports,
# wixpdb) are not part of the upload glob and stay untouched here.
#
# Self-witnessing (issue #156, remedy 4.2). Both lines this gate reports are
# printed from inside it, after the counts have been verified, and the sentinel
# below is raised on that same path and nowhere else. A caller can no longer
# announce a cleanup it did not check, and the final build verdict -- the line
# .github/workflows/ci.yml greps for -- is derived from this guard returning,
# so deleting a call site or hollowing out this body removes an asserted string
# instead of passing silently. -ReportCleanup is carried by the mid-script call
# site only, so the cleanup verdict still appears exactly once per run.
function Assert-ReleaseDistOnly([string]$ReleaseMsi, [switch]$ReportCleanup) {
    $leaf = if ($ReleaseMsi) { Split-Path $ReleaseMsi -Leaf } else { '' }
    $want = if ($leaf) { 1 } else { 0 }
    $msiCount = 0
    $sidecarCount = 0
    $extra = @()
    foreach ($file in @(Get-ChildItem $distDir -File -ErrorAction SilentlyContinue)) {
        if ($file.Name -like '*.msi') {
            if ($leaf -and $file.Name -eq $leaf) { $msiCount++ } else { $extra += $file.Name }
        }
        elseif ($file.Name -like '*.msi.sha256') {
            if ($leaf -and $file.Name -eq "$leaf.sha256") { $sidecarCount++ } else { $extra += $file.Name }
        }
    }
    if ($msiCount -ne $want -or $sidecarCount -ne $want -or $extra.Count -gt 0) {
        $required = if ($leaf) { "exactly '$leaf' and '$leaf.sha256'" } else { 'no MSI-family artifact at all' }
        $extraText = if ($extra.Count -gt 0) { ", extra: $($extra -join ', ')" } else { '' }
        throw "dist must hold $required when the build finishes; found $msiCount release MSI(s) and $sidecarCount sidecar(s)$extraText"
    }
    Write-Host "   dist end state: $(if ($leaf) { "'$leaf' plus its portable sidecar" } else { 'no MSI-family artifact' }), nothing else MSI-family"
    if ($ReportCleanup) { Write-Host 'WINDOWS MSI CLEANUP: PASS' }
    $script:ReleaseDistChecked = $true
}

if (-not $SkipPackage -and -not $SkipPublish) {
    $wix = Find-Wix ''
    if (-not $wix) {
        if ($RequireMsi) {
            throw 'WiX Toolset v3 was not found and -RequireMsi was passed'
        }
        Write-Host '   WiX Toolset v3 not found: the MSI installer is not built'
    }
    else {
        Step 'building the MSI installer'
        Write-Host "   WiX at $wix"
        $msi = Build-Msi $wix $PackageVersion
        if ($msi -isnot [string] -or -not (Test-Path $msi -PathType Leaf)) {
            throw "the MSI build did not return one file; it returned '$msi'"
        }

        # The package must contain exactly the verified payload: same paths, same
        # byte counts. Membership is read from the finished MSI, not from the
        # harvest input, so a stray file in the publish folder cannot survive into
        # the installer without failing here. The version rule is checked with the
        # primary version only; the upgrade package below carries the same
        # binaries, which is proved by membership rather than by version.
        Step 'comparing the MSI file table with the verified payload'
        & $python $payloadTool check --rules $payloadRules --payload $appDir `
            --version $PackageVersion --msi-paths "$msi.paths.tsv" `
            --report-out (Join-Path $distDir 'windows-payload-report-msi.json')
        if ($LASTEXITCODE -ne 0) {
            Get-Content (Join-Path $distDir 'windows-payload-report-msi.json') -Raw | Write-Host
            throw "the MSI does not carry exactly the verified payload (exit $LASTEXITCODE)"
        }
        Show-PayloadSummary (Join-Path $distDir 'windows-payload-report-msi.json') 'msi'

        if (-not $SkipGuiSmoke) {
            Step 'installing, starting and uninstalling the MSI'
            Assert-CleanInstall
            Install-Msi $msi (Get-MsiVersion $PackageVersion)
            Invoke-GuiSmoke ((Get-InstallPaths).Exe) 'installed'
            Uninstall-Msi $msi

            # An installed product is the state every user is in when the next
            # version ships, so the upgrade rule is proved, not just declared:
            # a second package built from the same folder replaces the first in
            # place, leaving one entry and the new version.
            Step 'upgrading an installed version'
            $upgradeVersion = Get-NextPackageVersion $PackageVersion
            # The proof package is built into the runner temp tree, not dist:
            # Windows Installer holds the source package of a just-uninstalled
            # product far longer than any in-job budget (345.3 s and still
            # locked at run 47162348018), so the file must never be something
            # this script has to delete or the upload may see. GitHub removes
            # the temp tree after the job.
            $temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [System.IO.Path]::GetTempPath() }
            $upgradeMsi = Build-Msi $wix $upgradeVersion (Join-Path $temp 'retouchstudio-upgrade-proof')
            if ($upgradeMsi -isnot [string] -or -not (Test-Path $upgradeMsi -PathType Leaf)) {
                throw "the upgrade MSI build did not return one file; it returned '$upgradeMsi'"
            }
            Install-Msi $msi (Get-MsiVersion $PackageVersion)
            Install-Msi $upgradeMsi (Get-MsiVersion $upgradeVersion)
            Invoke-GuiSmoke ((Get-InstallPaths).Exe) 'upgraded'
            Uninstall-Msi $upgradeMsi
            Write-Host "   upgraded in place from $(Get-MsiVersion $PackageVersion) to $(Get-MsiVersion $upgradeVersion)"

            # Teardown contract. The upgrade package exists only to prove the
            # rule, and run 47140303120 proved that a freshly uninstalled
            # package can stay held by Windows Installer long after msiexec /x
            # returns: 0.1 s of budget at 254a6985, a 60.2 s wait-then-throw
            # at 61245420, and STILL locked at 345.3 s after 20 removal
            # attempts at 31c53dc4 (run 47162348018). No in-job budget closes
            # that window, so this block deletes no package file at all: the
            # proof set was built into the runner temp above (Build-Msi
            # -OutDir) and is left to the runner's own after-job removal. The
            # msiexec/TiWorker waits and the bounded Remove-Item loop retire
            # with the deletion -- msiexec exits are already awaited
            # synchronously by Install-Msi/Uninstall-Msi with -PassThru -Wait,
            # and no run ever named TiWorker at the throw. What remains is the
            # outcome that always mattered, asserted positively and by leaf
            # name only: no upgrade artifact may sit in dist, and dist must
            # hold exactly the release package plus its portable sidecar of
            # the MSI-family upload glob.
            $proofLeaf = Split-Path $upgradeMsi -Leaf
            foreach ($ghost in @($proofLeaf,
                                 "$proofLeaf.sha256",
                                 "$proofLeaf.paths.tsv",
                                 [IO.Path]::ChangeExtension($proofLeaf, '.wixpdb'))) {
                if (Test-Path (Join-Path $distDir $ghost) -PathType Leaf) {
                    throw "the upgrade proof artifact '$ghost' is present in dist although the proof built to the temp tree"
                }
            }
            Assert-ReleaseDistOnly $msi -ReportCleanup
        }
    }
}

# Final gate before the PASS line: whatever path this run took, the upload
# surface must end in the release-only state. With no MSI built at all the
# same assertion demands an MSI-free dist, so a stale package can never ride
# the version-blind release.yml glob.
#
# The PASS line below is derived from that gate rather than printed beside it.
# The sentinel is disarmed here, so the mid-script call cannot satisfy it, and
# the guard raises it only after counting the dist tree and passing. A deleted
# call site, a hollowed-out body or a hoisted print therefore withholds a line
# .github/workflows/ci.yml already asserts instead of passing silently. The
# sentinel is keyed on the guard returning, not on a release MSI existing, so
# a run without -RequireMsi still reaches the verdict.
$script:ReleaseDistChecked = $false
Assert-ReleaseDistOnly $msi
if (-not $script:ReleaseDistChecked) {
    throw 'the release dist gate returned without verifying the end state, so the build verdict is withheld'
}
Write-Host 'WINDOWS APP BUILD: PASS'
