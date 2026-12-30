#!/usr/bin/env bash
# PR #177 remediation — opt-in [J] real-inference capture with freshly
# downloaded, pre-verified MI-GAN weights.
#
# The provenance header is written INTO the log (not just the console) because
# the ledger evidence row cites this file: a reader must be able to see the
# exact bytes that were used, from where, and that the digest was checked before
# the runtime ever opened them. Weights and fixture live in disposable temp dirs
# and are deleted after the run; no weight, image or result is committed.
set -u
WT="C:/Users/roham/Documents/Projects/Retouch studio/dev-windows/wt-ai-inpaint"
LOGS="$WT/evidence-windows/master-mission-logs/fse-pr177-remediation"
BIN="$WT/Windows/RetouchStudio.AI.Tests/bin/Release/net10.0"
LOG="$LOGS/${1:-ai-inpaint-run.log}"
WEIGHTS='C:/Users/roham/AppData/Local/Temp/rs-pr177-remediation-weights'
FIXTURE='C:/Users/roham/AppData/Local/Temp/rs-pr177-remediation-fixture'
ART="$WEIGHTS/migan_pipeline_v2.onnx"
CATALOG="https://huggingface.co/andraniksargsyan/migan/resolve/main/migan_pipeline_v2.onnx"

for v in $(env | sed -n 's/^\(RETOUCH[A-Z_]*\)=.*/\1/p'); do unset "$v"; done
export RETOUCH_TESTS_ROOT="$WT"
export RETOUCH_AI_WORKER="$WT/build/windows/ai/RetouchStudio.AI.Worker.exe"
export RETOUCH_AI_INPAINT_INFERENCE_MODEL="$ART"
export RETOUCH_AI_INPAINT_INFERENCE_MODEL_SHA256="6f1f3530a1a2324b19752018ce756088b07973cda8d7d890034ace5c8a48c40b"
export RETOUCH_AI_INPAINT_INFERENCE_INPUT="$FIXTURE/image.png"
export RETOUCH_AI_INPAINT_INFERENCE_MASK="$FIXTURE/mask.png"

{
  echo "# PR #177 remediation — opt-in [J] capture"
  echo "# date: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  echo "# cmd: ./RetouchStudio.AI.Tests.exe (cwd=$BIN)"
  echo "# weights acquired from the catalog sourceUrl: $CATALOG"
  echo "# weights dir (disposable): $WEIGHTS"
  echo "# pre-use size/sha256: $(stat -c '%s' "$ART") $(sha256sum "$ART" | cut -d' ' -f1)"
  echo "# expected sha256 (Resources/model-catalog.json migan file entry): $RETOUCH_AI_INPAINT_INFERENCE_MODEL_SHA256"
  echo "# fixture record: $(tr '\t' ' ' < "$FIXTURE/fixture-record.txt" | tr '\n' ' ')"
} > "$LOG"

cd "$BIN" || { echo "cd failed"; exit 99; }
./RetouchStudio.AI.Tests.exe >> "$LOG" 2>&1
rc=$?
# Console only — the log stays exactly what the harness printed.
{
  echo "EXIT=$rc"
  echo "OK=$(grep -c '^  OK ' "$LOG")"
  echo "FAIL=$(grep -c '^  FAIL ' "$LOG")"
  echo "SKIP=$(grep -c '^  SKIP ' "$LOG")"
  grep -E 'RUNTIME TESTS|STORE CHECKS' "$LOG"
  grep '^  FAIL ' "$LOG" || echo "(no FAIL lines)"
}
grep -E '^\s+\[J\] (artifact|fixture|timing|run1) ' "$LOG"
