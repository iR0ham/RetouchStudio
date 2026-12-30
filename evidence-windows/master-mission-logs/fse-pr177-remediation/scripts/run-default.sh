#!/usr/bin/env bash
# PR #177 remediation — default (no-weights) AI suite run.
# Usage: run-default.sh <log-name>          e.g. run-default.sh ai-default-run1.log
# The apphost executable is used deliberately: `dotnet <dll>` changes ProcessPath
# to dotnet.exe and breaks the model-store child-process lease assertions.
set -u
WT="C:/Users/roham/Documents/Projects/Retouch studio/dev-windows/wt-ai-inpaint"
LOGS="$WT/evidence-windows/master-mission-logs/fse-pr177-remediation"
BIN="$WT/Windows/RetouchStudio.AI.Tests/bin/Release/net10.0"
LOG="$LOGS/${1:-ai-default-run1.log}"

for v in $(env | sed -n 's/^\(RETOUCH[A-Z_]*\)=.*/\1/p'); do unset "$v"; done
export RETOUCH_TESTS_ROOT="$WT"
export RETOUCH_AI_WORKER="$WT/build/windows/ai/RetouchStudio.AI.Worker.exe"
{
  echo "# PR #177 remediation — default suite run"
  echo "# date: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  echo "# cmd: ./RetouchStudio.AI.Tests.exe (cwd=$BIN)"
  echo "# env: RETOUCH_TESTS_ROOT=$RETOUCH_TESTS_ROOT"
  echo "# env: RETOUCH_AI_WORKER=$RETOUCH_AI_WORKER"
  echo "# ambient RETOUCH* variables unset before the run; no weight env set"
} > "$LOG"
cd "$BIN" || { echo "cd failed"; exit 99; }
"./RetouchStudio.AI.Tests.exe" >> "$LOG" 2>&1
rc=$?
# The summary goes to the console, never into the log: the log stays exactly what
# the harness printed, so one failing label means exactly one FAIL line.
{
  echo "EXIT=$rc"
  echo "OK=$(grep -c '^  OK ' "$LOG")"
  echo "FAIL=$(grep -c '^  FAIL ' "$LOG")"
  echo "SKIP=$(grep -c '^  SKIP ' "$LOG")"
  grep -E 'RUNTIME TESTS|STORE CHECKS' "$LOG"
  grep '^  FAIL ' "$LOG" || echo "(no FAIL lines)"
}
