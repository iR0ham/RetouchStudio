#!/usr/bin/env bash
# PR #177 remediation — Windows host suite (Windows/RetouchStudio.Tests).
#
# This worktree has no Swift toolchain output, so the native engine is staged
# read-only from the sibling worktree that built it (wt-f7-stability). The DLLs go
# into the test's own output directory rather than onto PATH: the .NET loader
# probes the application base directory, which works identically under Git Bash
# and cmd, whereas a POSIX PATH edited with ';' separators silently does nothing.
# Everything staged here is deleted again at the end (and re-checked), so no
# native binary is left behind or committed.
set -u
WT="C:/Users/roham/Documents/Projects/Retouch studio/dev-windows/wt-ai-inpaint"
SRC="C:/Users/roham/Documents/Projects/Retouch studio/dev-windows/wt-f7-stability/build/windows/native"
LOGS="$WT/evidence-windows/master-mission-logs/fse-pr177-remediation"
LOG="$LOGS/${1:-host-run.log}"
BIN="$WT/Windows/RetouchStudio.Tests/bin/Release/net10.0-windows10.0.19041.0"

for v in $(env | sed -n 's/^\(RETOUCH[A-Z_]*\)=.*/\1/p'); do unset "$v"; done
export RETOUCH_TESTS_ROOT="$WT"
export RETOUCH_AI_WORKER="$WT/build/windows/ai/RetouchStudio.AI.Worker.exe"

cd "$WT" || { echo "cd failed"; exit 99; }
dotnet build Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Release \
  > /tmp/pr177-host-build.log 2>&1
build_rc=$?
tail -n 4 /tmp/pr177-host-build.log
[ "$build_rc" -eq 0 ] || { echo "host build failed"; exit 98; }

mkdir -p "$BIN"
staged=""
for f in "$SRC"/*.dll; do
  cp -f "$f" "$BIN/" && chmod a-w "$BIN/$(basename "$f")" && staged="$staged $(basename "$f")"
done
count=$(echo $staged | wc -w)

{
  echo "# PR #177 remediation — Windows host suite"
  echo "# date: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  echo "# build: dotnet build Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Release"
  echo "# cmd: ./RetouchStudio.Tests.exe (cwd=$BIN)"
  echo "# env: RETOUCH_TESTS_ROOT=$RETOUCH_TESTS_ROOT"
  echo "# env: RETOUCH_AI_WORKER=$RETOUCH_AI_WORKER"
  echo "# native staging: $count dlls copied read-only from $SRC into the test output dir"
  echo "# studioscore_core.dll sha256: $(sha256sum "$BIN/studioscore_core.dll" | cut -d' ' -f1)"
} > "$LOG"

cd "$BIN" || { echo "cd to bin failed"; exit 99; }
./RetouchStudio.Tests.exe >> "$LOG" 2>&1
rc=$?

# Remove every staged copy, then prove nothing native is left in the output dir.
for n in $staged; do chmod u+w "$BIN/$n" 2>/dev/null; rm -f "$BIN/$n"; done
left=$(ls "$BIN"/*.dll 2>/dev/null | grep -c -i -e 'swift' -e 'studioscore' -e 'Foundation' -e 'dispatch' -e 'BlocksRuntime')

{
  echo "EXIT=$rc"
  echo "OK=$(grep -c '^  ok ' "$LOG")"
  echo "FAIL=$(grep -c '^  x ' "$LOG")"
  grep -E 'WINDOWS HOST TESTS' "$LOG" | tail -n 2
  grep '^  x ' "$LOG" || echo "(no failure lines)"
  echo "# staged dlls removed: $count, native dlls still in output dir: $left"
}
