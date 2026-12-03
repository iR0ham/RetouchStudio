#!/bin/bash
# Regression fixtures for the release.yml publish gate: the step body named
# "Verify every checksum before publishing" is extracted VERBATIM from
# .github/workflows/release.yml (never retyped here) and executed against a
# fixture matrix, so this script always tests the shipped gate text.
#
#   Tools/test-release-gate.sh
#
# Every run must reach its expected outcome; the final verdict line is
# pinned literally in .github/workflows/ci.yml (Platform-neutral
# Conformance job, ubuntu-24.04 — deliberately the same runner family the
# release job uses, so the GNU `sha256sum` semantics the gate relies on are
# exercised where they will actually run). It must also pass on macOS bash
# 3.2 for local runs (portable syntax only; `sha256sum` resolved like
# Tools/test-make-dmg.sh does).
#
# Properties proven (17 runs):
#   P0 legitimacy  full four-artifact layout, macOS-only layout, and a legal
#                  record whose NAME CONTAINS SPACES all pass (no false
#                  refusals — a gate that blocks a real release is a defect);
#   P1 empty/corrupt manifests are refused (per-manifest >=1 generator-format
#                  record), in the glob-first AND glob-last manifest slot;
#   P2 a mixed manifest (one valid record + one garbage line) is refused
#                  (`sha256sum -c --strict`, measured non-redundant);
#   P3 a record naming a missing file is refused;
#   P4 an unlisted payload file is refused;
#   P5 a smuggled payload shipping its OWN self-authored *.sha256 is refused
#                  (uploaded-manifest allow-list);
#   P6 a dotfile payload is refused (dotglob sweep);
#   P7 a nested directory entry is refused with the accurate directory
#                  message, and a directory occupying a valid manifest NAME
#                  is refused as "not a regular file" (no tr noise);
#   P8 an uppercase-hex digest is refused (only lowercase is emitted by the
#                  generators; verifier tolerance is deliberately not relied
#                  on);
#   P9 a release missing a mandatory macOS architecture is refused
#                  (completeness), while a Windows-absent macOS release is
#                  NOT (windows-app is skipped until WINDOWS_APP_READY);
#   P10 a directory with payloads but no manifests at all is refused.
#   P11 a CRLF manifest is refused by the gate's own CR guard, before any
#                  verifier is reached, and asserted by message. The
#                  expectation therefore no longer depends on how a host's
#                  `sha256sum` treats a trailing CR (added 2026-11-28; the
#                  guard and the message assertion landed the same day).
#   P11a the refusal must actually stop the step (round 5, H1): the extracted
#                  body is required to carry `exit 1` on the line immediately
#                  after the refusal, and the CR case fails if any verifier
#                  diagnostic (`sha256sum:`, `FAILED`, `: OK`) reaches its
#                  output. Without these, a gate that only WARNS still passes,
#                  because the nonzero rc then comes from the verifier tripping
#                  over the CR-bearing file name — an accident, not the guard.
#   P11b the pinned message must be the WHOLE refusal sentence, read back out of the
#                  extracted body, so narrowing CR_GUARD_MESSAGE to a prefix of it is
#                  red as well as emptying it (round 5, H7).
#   P11c the CR fixture's expectation must BE that pinned constant: run_guard_case refuses
#                  a third argument that is missing, empty, or merely different, so the
#                  case cannot be redirected at a lookalike string the gate never prints
#                  (round 5, H2).
#   P11d the CR fixture's call site is read back out of this file by SHAPE -- the single line
#                  that starts at column 0 with `run_guard_case`/`run_case crlf-manifest-wrong-digest`
#                  -- and must assert the pinned constant plus the forbidden verifier diagnostics, so
#                  the guard case cannot be rewritten as a bare exit-code check without a named
#                  refusal (round 5, H3). The residual -- deleting this check together with the
#                  call site -- is registered in Docs/CI_GATES.md with its measured floor.
#
# Both ends of the P11 coupling are pinned (SEC-HYGIENE round 4, SHOULD-FIX-2,
# dated 2026-11-28): the extracted gate body must still carry the guard's own message,
# and the CR fixture must still assert it. Measured falsification before this change,
# at `dc13655` (log /private/tmp/rs-227-logs/r4-05-falsc.log): deleting ONLY the
# expected-message argument of the P11 case left the matrix printing
# `release gate fixtures: PASS (17 runs, 0 bad)` with rc 0 while the guard was still in
# the shipped gate, so the assertion could be severed without any check noticing.
# The run count is deliberately unchanged at 17, so the verdict literal and
# `.github/workflows/ci.yml` stay byte-identical with this commit.
#
# A negative control IS inherent here: the same fixtures under the plain
# `sha256sum -c` form passed with rc 0 (measured before the gate existed;
# see Docs/CI_GATES.md). If this script ever reports fewer runs than this
# header lists, or prints no verdict, the ci.yml grep fails the job.
# Since round 5 that shortfall is caught here as well (H5): the pre-verdict check
# compares the executed RUNS with the count advertised in the "Properties proven"
# line above, so a deleted fixture is a named FAIL from this script rather than
# only a missing literal in a downstream job. (Round 6, TASK #232: that comparison is now textual
# rather than numeric -- see the dated correction beside the verdict at the end of this file.)
set -euo pipefail
# Round 14 (TASK #263, AC-OPTIONS): the line above is a promise about the interpreter, and until now
# nothing checked whether the interpreter kept it. #265a rows B07/B08 deleted `set -euo pipefail` from
# this file in a throwaway copy with every witness re-signed, and the harness still exited 0 printing
# `release gate fixtures: PASS (17 runs, 0 bad)` -- so the recomputed tier reported PASS for a tree whose
# fail-fast semantics were gone. Reading the SOURCE of line 85 could not help, because line 85 is exactly
# what the mutation deletes, so this reads the running shell's own advertisement instead: SHELLOPTS is
# maintained by the interpreter, and the only way to satisfy the test is for errexit, nounset and
# pipefail to actually be in force here and now. It sits above SELF, above the first fixture and above
# every statement that depends on those options, and three census rows in the table below pin its shape,
# so removing it is a named refusal rather than a quieter script.
gate_opts_missing=''
for gate_opt in errexit nounset pipefail; do
  case ":${SHELLOPTS:-}:" in *":$gate_opt:"*) ;; *) gate_opts_missing="$gate_opts_missing $gate_opt" ;; esac
done
[ -z "$gate_opts_missing" ] \
  || { printf 'release gate shield live shell options: this script is running with SHELLOPTS=[%s] and is missing%s, so the set -euo pipefail documented on the line above it is not in force -- a failing command, an unset variable or an early-exiting pipe would be absorbed instead of aborting the run, and no verdict this script prints can be trusted\n' "${SHELLOPTS:-<unset>}" "$gate_opts_missing" >&2; exit 1; }
# Round 5 (H5): capture this script's own absolute path BEFORE changing directories,
# so the pre-verdict check can re-read its header. `dirname "$0"` plus `pwd` is used
# instead of BASH_SOURCE so the recipe stays valid on bash 3.2 with no extensions.
SELF="$(cd "$(dirname "$0")" && pwd)/$(basename "$0")"
cd "$(dirname "$0")/.."
ROOT="$PWD"
YML=".github/workflows/release.yml"
STEPNAME="Verify every checksum before publishing"

if command -v sha256sum >/dev/null 2>&1; then SHA256SUM="sha256sum"
elif [ -x /sbin/sha256sum ]; then SHA256SUM="/sbin/sha256sum"
else
  echo "release gate fixtures: FAIL (sha256sum not available on this host)" >&2
  exit 1
fi

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
# --- self-census of this harness (SEC-HYGIENE round 7, TASK #243, R7-6) -------------------------------
# Every check above is a claim about release.yml, and every claim is a line of text in THIS file. Nothing
# outside this file reads this file, so the shield is weakest at itself. The Test Engineer measured at
# 20695fe (drivers /private/tmp/rs-241-bin/mutate241.py, mutate241-new2.py, mutate241-n5b.py; rows
# n5-if-false-kill-both, n5-conterr-kill-both, n5-move-after-kill-order, n5-job-if-false-kill-ifpin, and
# the four single deletions cr_guard_exit, the call-site structural block, the run_guard_case message arm,
# the sha256sum -c --strict shape pin) that removing such a block leaves this script printing
# `release gate fixtures: PASS (17 runs, 0 bad)` with rc 0 and 0 stderr bytes: no surviving line notices
# that a line is gone. The YAML key allow-lists added in R7-1 do not help here either -- they live in this
# same file, and deleting them is the same attack.
#
# The table below turns "the mechanism exists" into data instead of habit: one comment row per mechanism,
# holding a literal fragment and the number of times it must occur in this file. The rows are COMMENTS,
# not a here-document -- an earlier draft of this block used a here-document, and deleting only its `cat
# line turned the data rows into shell syntax that made bash exit 0 with NO verdict printed at all (row
# c-kill-self-census-table, /private/tmp/rs-244-bat/logs/n5r.tsv): a silent observer, the exact failure
# mode the rest of this file is about. Rows are skipped while scanning, so the table cannot certify its
# own text. A fragment found zero times names a deleted or rewritten check; a fragment found more times
# than pinned names a decoy duplicate; a row total that differs from SELF_CENSUS_ROWS_PIN names an edited
# table. All three refuse by name and exit 1 before a single fixture runs. The pinned total is read by
# the scanner itself, so the table is checked against the value in this file rather than against a second
# copy that could drift.
#
# Two enforcers, because one cannot vouch for the other: the named-refusal block above prints every
# mismatch, and `self_certified` is set to yes ONLY when the scanner reported zero mismatches, which the
# pre-verdict guard below requires before any PASS can print. Delete the printing block and the green
# literal still cannot print (self_certified stays no); delete the pre-verdict guard and the printing
# block refuses, because the guard is itself a pinned fragment. Each survives an attack on the other.
#
# WHAT THIS DOES NOT DO, stated plainly because it is the part that matters: it cannot know that a
# mechanism SHOULD exist, and its own rows are inside the file it reads. Measured against this head
# (battery /private/tmp/rs-244-bat/logs/n5u.tsv, driver /private/tmp/rs-244-bin/ap-n5.py, 20 rows,
# 0 APPLY-FAIL): every single-block deletion above now refuses by NAME -- including the four round-6
# greens and the six round-7 blocks -- but one coordinated commit that deletes a pin block, its table
# rows, and the pinned total together still leaves this file internally consistent. The measured floor
# is 14 distinct edits across 2 files (row n5-kill-census-full: 1 workflow line, 3 harness spans of
# 189/10/8 lines, 8 orphaned table rows, the total and its own row) and that row is GREEN, printing the
# certified literal with the gate step disabled. So this census RAISES the deletion floor from the 3
# edits round 6 needed to 14 and makes every one-edit deletion loud; it does not close the class and no
# reading of it should be described as closing the class.
# Dated addendum, 2026-11-29 (SEC-HYGIENE round 8, items R8-1 and R8-6). The two sentences above
# described the round-7 file honestly for what round 7 pinned, and one of them was too broad in a
# way the PM measured. "every single-block deletion above now refuses by NAME" covered the check
# BLOCKS this file pins; it never covered the tally lines those blocks consume. Re-running the
# battery on c286c4d with its own instruments (/private/tmp/rs-245-pm, ledger section 25.91) gave
# seven rows in which deleting a cross-check CONDITION and the sentence it prints left this script
# printing the certified literal, exit 0, zero stderr bytes: the run-counter comparison, the
# three-way bad tally, the ok tally, the fixture-name census, the non-zero-bad gate, the header
# read-back, and all six together. Round 7 pinned the blocks that WRITE the markers and the
# counters and assumed the lines that READ them.
# Round 8 closes that specific hole in this file: every guard condition named above is now its own
# census row, so is each FAIL sentence it prints, and so is the green literal itself. Deleting a
# guard, inverting one, replacing its body with a no-op, or re-wording its refusal moves a counted
# fragment, and the census runs before any fixture -- so the run stops with a named missing
# fragment instead of with a verdict. The pinned total moves with the table in the same edit, which
# is why this file is regenerated from a generator rather than hand-patched.
# What round 8 does NOT close, in the same terms as the paragraph above: a coordinated commit that
# rewrites a guard AND its pinned fragment together is still internally consistent, and the
# comb-y03-ladder route -- four edits that keep the literal and report fifteen ok against two bad --
# is not reachable from inside this file. Round 8 raises the number of edits a bypass must survive;
# it does not change the class of bypass it can defeat, and no reading of it should be described as
# closing that class. Docs/CI_GATES.md carries the dated residual list and the minimum outside
# witness each item needs.
#
# A related measured property, because it looks like an escape hatch and is not: deleting the relay
# below (row c-kill-pin-enforcement) leaves a dangling `fi`, bash 3.2.57 reports a syntax error, and the
# script still exits 0 -- under `set -euo pipefail` with an EXIT trap, a parse failure is not a nonzero
# status (minimal repro: a 4-line script with that prelude and that trap, then a stray `fi`). That row
# therefore prints no verdict at all. It is caught one layer up, not here: ci.yml:121 pipes this script
# under pipefail and ci.yml:126 asserts the literal in $RUNNER_TEMP/conformance.log, so a run with no
# verdict fails that step. That is a reading of the frozen workflow, not observed runner behaviour.
#
# Closing the coordinated class needs a witness OUTSIDE this file -- the minimum is one ci.yml step that
# fails when `shasum -a 256 Tools/test-release-gate.sh` disagrees with a digest committed in ci.yml
# (equivalently a tracked Tools/test-release-gate.sha256 verified there with `sha256sum -c --strict`).
# ci.yml was byte-frozen in that round (blob ab5080d1aa3ccd47b1087faf63e00cb3ba485176), so R7-6 shipped as THIS
# census plus a BLOCKED item and is nowhere described as solving the deletion class. Recorded in
# Docs/CI_GATES.md dated 2026-11-29.
#
# R18-C, dated 2026-12-01, corrects the STATE this paragraph describes without rewriting the round-7 finding:
# the freeze is over and the minimum asked for above now exists. ci.yml's "Run the outer gate verifier" step
# hashes this script's bytes -- Tools/test-release-gate.sha256 is a member of the digest it compares against
# vars.GATE_VERIFIER_SHA256, which lives outside the tree -- so a deletion of a guard plus a re-signed sidecar
# is refused out-of-band, and the same step pins the anchor over eleven files. Measured on the tree this
# sentence was written in: ci.yml is 679 lines, blob 1c7add2afb0fb10d86cdab83c5d9dfdbd57d637f, sha256
# 3383630ad40af0913648c9f2187c9dff179696e6958b80367179335ea9ce6292. Two limits are NOT closed by that and are
# recorded rather than claimed: the coordinated-edit floor two paragraphs up still stands, and the anchor tier
# decides nothing in CI until the owner creates GATE_VERIFIER_SHA256 (R18 acceptance, handoff H5 -- measured
# read-only: the repository Variables list holds only WINDOWS_APP_READY, and a named GET of the variable is 404).
SELF_CENSUS_ROWS_PIN="270"
# @pin gate_key="$(awk	1
# @pin gate_sig="$(awk	1
# @pin pub_key="$(awk	1
# @pin pub_run_n="$(awk	1
# @pin JOB_IF_PIN="\${{ always()	1
# @pin job_if="$(awk	1
# @pin gate_hdr_n="$(awk	1
# @pin gate_hdr_at" -gt	1
# @pin first_code="$(awk	1
# @pin gate_span="$(awk	1
# @pin [ "$gate_span_loose" = 0 ]	1
# @pin grep -q 'set -euo pipefail' "$WORK/gate.sh"	1
# @pin grep -q 'sha256sum -c --strict' "$WORK/gate.sh"	1
# @pin grep -q 'is_uploaded_manifest' "$WORK/gate.sh"	1
# @pin CR_GUARD_MESSAGE='contains CR bytes; refusing'	1
# @pin cr_guard_status="$(awk	1
# @pin cr_guard_exit="$(awk	1
# @pin [ "$cr_guard_status" = ok ]	1
# @pin [ "$cr_guard_exit" = yes ]	1
# @pin cr_hits="$(awk	1
# @pin cr_call="$(awk	1
# @pin cr_sentence="$(grep -m1 -F	1
# @pin [ "$cr_sentence" = "$CR_GUARD_MESSAGE" ]	1
# @pin if [ "$msg" != "$CR_GUARD_MESSAGE" ]; then	1
# @pin *'"$CR_GUARD_MESSAGE"'*) ;;	1
# @pin doc_hdr_n="$(awk	1
# @pin struct_out="$(awk -v s="$job_hdr_at"	1
# @pin JOB_KEYS_PIN=	1
# @pin STEP_COUNT_PIN=	1
# @pin S2_RUN=	1
# @pin S3_WITH=	1
# @pin S5_ENV=	1
# @pin function cmpkeys	1
# @pin jsub[pkey] = kid	1
# @pin ssv[step, pkey] = kid	1
# @pin jval["if-folded"] != if_pin	1
# @pin function Q(t) { return "\047" t "\047" }	1
# @pin SELF="$(cd "$(dirname "$0")"	1
# @pin FIXTURE_NAMES="legit-full	1
# @pin BADMARK="$WORK/bad.lines"	1
# @pin bad_mark="$(wc -l < "$BADMARK"	1
# @pin bad_stream="$(awk '/^BAD /	1
# @pin ok_names="$(awk '/^ok  /	1
# @pin run_stream="$(awk '/^ok  / || /^BAD /	1
# @pin } > "$TALLY"	1
# @pin tally_bad() {	1
# @pin tally_ok() {	1
# @pin substr($1, 8)	1
# @pin if [ -n "$self_err" ]; then	1
# @pin self_certified=yes	1
# @pin [ "$self_certified" = yes ]	1
# @pin SELF_CENSUS_ROWS_PIN="270"	1
# @pin if [ "$RUNS" != "$run_stream" ]; then	1
# @pin if [ "$BAD" != "$bad_mark" ] || [ "$bad_mark" != "$bad_stream" ]; then	1
# @pin if [ "$ok_mark" != "$ok_stream" ]; then	1
# @pin if [ "$ok_names" != "$FIXTURE_NAMES" ]; then	1
# @pin if [ "$bad_mark" != 0 ]; then	1
# @pin if [ "$doc_hdr_n" != 1 ]; then	1
# @pin FAIL (run counter says	1
# @pin FAIL (bad tally disagrees	1
# @pin FAIL (ok tally disagrees	1
# @pin FAIL (fixture census is	1
# @pin FAIL (%s runs, %s bad)	1
# @pin FAIL (%s runs executed, header does not document	1
# @pin printf 'release gate fixtures: PASS (%s runs, %s bad)\n' "$RUNS" "$bad_mark"	1
# @pin wf_out="$(awk \	1
# @pin [ -n "$wf_out" ] \	1
# @pin $1 == "STATUS" { print $2 }	2
# @pin if [ "$(printf '%s\n' "$wf_out"	1
# @pin function werr(m) { printf "ERR\trelease.yml workflow census	1
# @pin if (ex != "" || la != "")	2
# @pin werr(lab " is [" g "] but the pinned value is	1
# @pin if (wset(tops, tops_pin	1
# @pin if (wset(trig, trig_pin	1
# @pin if (wset(ckey, conc_pin	1
# @pin if (wset(pushk, pushk_pin	1
# @pin if (wset(tagsv, tags_pin	1
# @pin if (wset(wfperm, perm_pin	1
# @pin if (wset(jobn, jobs_pin	1
# @pin if (wset(jk, jkeys_pin	1
# @pin if (wset(jobenv, jobenv_pin	1
# @pin if (wset(jobperm, jobperm_pin	1
# @pin if (wset(ifjobs, ifjobs_pin	1
# @pin if (wcnt(jifn["windows-app"] + 0	1
# @pin if (wcnt(jifv["windows-app"]	1
# @pin if (wcnt(ups, upsteps_pin	1
# @pin if (wset(artname, artname_pin	1
# @pin if (wset(upaths, upath_pin	1
# @pin if (wset(stepenv, stepenv_pin	1
# @pin if (wcnt(pubn + 0, pubn_pin	1
# @pin if (wcnt(coen + 0, coe_pin	1
# @pin if (wcnt(buildn + 0, build_pin	1
# @pin if (wcnt(defn + 0, def_pin	1
# @pin if (wset(gpat, mani_pin	1
# @pin if (wset(mshape, manish_pin	1
# @pin if (wset(pubjobs, pubjob_pin	1
# @pin if (MA[q] !~ /\.sha256$/	2
# @pin if (!whas(b ".sha256", upbase))	1
# @pin if (!whas(b ".sha256", gpat))	1
# @pin if (index(t, "is_uploaded_manifest() {"))	1
# @pin pub_body="$(awk -v h="$PUB_HDR"	1
# @pin   $0 == h { if (seen) exit; seen = 1; next }	1
# @pin   seen && !inr && /^        run: \|$/ { inr = 1; next }	1
# @pin pub_counts="$(printf	1
# @pin *'gh release create "$GITHUB_REF_NAME" artifacts/*'*) ;;	1
# @pin [ "$pub_title" = 1 ]	1
# @pin [ "$pub_notes" = 1 ]	1
# @pin [ "$pub_setpub" = 1 ]	1
# @pin [ "$pub_noteguard" = 1 ]	1
# @pin [ "$pub_exit1" = 1 ]	1
# @pin [ -z "$pub_missing" ] \	1
# @pin [ "$pub_first_code" = "set -euo pipefail" ]	1
# @pin pub_first_code="$(/usr/bin/awk	1
# @pin read gate_exit1 gate_exit0 <<<"$gate_exits"	1
# @pin [ "$gate_exit1" = "$GATE_EXIT1_PIN" ] \	1
# @pin [ "$gate_exit0" = "$GATE_EXIT0_PIN" ] \	1
# @pin run_class_slot() { # <name> <payload>...	1
# @pin run_class_slot extra-unlisted-payload	1
# @pin   RUNS=$((RUNS + 1))	3
# @pin     [ "$rc" != 0 ] || misses="$misses accepted-$p"	1
# @pin *"$p is recorded by no manifest"*	1
# @pin misses="$misses unnamed-$p"	1
# @pin tally_bad "BAD $name ($n payload class(es) run,$misses)"	1
# @pin tally_ok "ok  $name ($n payload class(es) each refused by name)"	1
# @pin if [ -n "$misses" ]; then	1
# @pin   exit 1	38
# @pin WF_TOPS_PIN="concurrency jobs name on permissions"	1
# @pin WF_TRIG_PIN="push workflow_dispatch"	1
# @pin WF_CONC_PIN="cancel-in-progress group"	1
# @pin WF_PUSHK_PIN="tags"	1
# @pin WF_TAGS_PIN="v*"	1
# @pin WF_PERM_PIN="contents=read"	1
# @pin WF_JOBS_PIN="macos-arm64 macos-x86_64 release windows-app windows-core"	1
# @pin WF_JOBKEYS_PIN="macos-arm64.name macos-arm64.runs-on macos-arm64.steps macos-arm64.timeout-minutes macos-x86_64.env macos-x86_64.name macos-x86_64.runs-on macos-x86_64.steps macos-x86_64.timeout-minutes release.if release.name release.needs release.permissions release.runs-on release.steps release.timeout-minutes windows-app.env windows-app.if windows-app.name windows-app.runs-on windows-app.steps windows-app.timeout-minutes windows-core.name windows-core.runs-on windows-core.steps windows-core.timeout-minutes"	1
# @pin WF_JOBENV_PIN="macos-x86_64.RETOUCH_SKIP_WORKER windows-app.RETOUCH_SKIP_WORKER"	1
# @pin WF_JOBPERM_PIN="release.contents=write"	1
# @pin WF_IFJOBS_PIN="release windows-app"	1
# @pin WF_WINAPP_IF_PIN="\${{ vars.WINDOWS_APP_READY == 'true' }}"	1
# @pin WF_UPSTEPS_PIN="4"	1
# @pin WF_ARTNAME_PIN="macos-arm64 macos-x86_64 windows-app-publish windows-x64"	1
# @pin WF_UPPATH_PIN="RetouchStudio-*-arm64.dmg RetouchStudio-*-arm64.dmg.sha256 RetouchStudio-*-x86_64.dmg RetouchStudio-*-x86_64.dmg.sha256 build/windows/app/** build/windows/dist/*.msi build/windows/dist/*.msi.sha256 build/windows/dist/*.zip build/windows/dist/*.zip.sha256"	1
# @pin WF_STEPENV_PIN="macos-arm64-s4.RETOUCH_ARCH macos-x86_64-s2.RETOUCH_ARCH release-s5.GH_TOKEN windows-core-s4.CC windows-core-s4.PYTHON"	1
# @pin WF_PUBJOB_PIN="release"	1
# @pin WF_PUBN_PIN="1"	1
# @pin WF_COE_PIN="0"	1
# @pin WF_BUILD_PIN="2"	1
# @pin WF_DEF_PIN="0"	1
# @pin WF_MANI_PIN="RetouchStudio-*-arm64.dmg.sha256 RetouchStudio-*-windows-x64.msi.sha256 RetouchStudio-*-windows-x64.zip.sha256 RetouchStudio-*-x86_64.dmg.sha256"	1
# @pin WF_MANISH_PIN="case=1 close=1 esac=1 return0=1 return1=1"	1
# @pin PUB_HDR="      - name: Publish"	1
# @pin GATE_EXIT1_PIN="8"	1
# @pin GATE_EXIT0_PIN="0"	1
# Dated note, 2026-11-29 (SEC-HYGIENE round 9, TASK #256, R9-1). The corpus rule below used to be
# `{ nf++; f[nf] = $0 }`: EVERY line that is not a `# @pin ` row was a witness, prose comments included.
# That made the table certify the presence of TEXT, not of CODE, and the Test Engineer's round-8 battery
# measured the cheapest route the difference opens (rows cr-m1-publishblock and cr-m1-publishblock+b-d27,
# /private/tmp/rs-246-bat/logs/r8-final.tsv: both rc 0, 17 ok, 0 BAD, certified literal): delete the whole
# Publish-body assertion block, then append inert `# census-witness: ...` sentences carrying the fragments
# those rows count. The rows were satisfied by prose while the checks they stand for were gone. Prose is
# now excluded from the corpus, so a witness must be a line the script can execute. The rule counts the
# same 151 wants it counted before (measured on this head with /private/tmp/rs-256-bin/r9-count.py
# --audit: 151 rows, corpus 1497 lines under the round-8 rule against 962 code lines, divergent rows 0),
# which is why no `want` and no total moves in this commit.
# @pin if (bad) { printf "STATUS\tbad\n"; exit 0 }	1
# @pin if (bad) { printf "STATUS\tbad\n"; exit }	1
# @pin printf "STATUS\tbad\n"	2
# @pin printf "STATUS\tok\n"	2
# @pin bad = 1	45
# @pin werr(	34
# @pin err("release	32
# @pin return 1	23
# @pin exit 1; }	32
# @pin tally_bad "BAD 	6
# @pin printf "ERR\trelease gate shield self-census: this file carries	1
# @pin printf "ERR\trelease gate shield self-census: this script must contain	1
# @pin if (!bad) printf "VERDICT\tok\n"	2
# @pin gate_exits="$(awk '	1
# @pin if (index($0, "exit 1")) e1++; if (index($0, "exit 0")) e0++	1
# @pin index($0, "--notes-file") { nf++ }	1
# @pin index($0, "exit 1") { x1++ }	1
# @pin read pub_title pub_notes pub_setpub pub_noteguard pub_exit1	1
# @pin [ "$(wc -l < "$WORK/gate.sh")" -ge 40 ]	1
# @pin grep -qF "$CR_GUARD_MESSAGE" "$WORK/gate.sh"	1
# @pin if [ "$rc" != 0 ]; then tally_bad "BAD $name: rc=$rc expected 0"	1
# @pin if [ "$rc" = 0 ]; then tally_bad "BAD $name: rc=0 expected nonzero"	1
# @pin /usr/bin/grep -v 'WITNESS-LOCAL[[:space:]]*$'	1
# @pin | /usr/bin/grep -cF --	6
# @pin [ "$XW_SEEN" = "$XW_EXPECT_PIN" ]	1
# @pin XW_EXPECT_PIN="1 1 1 1 1 1"	1
# @pin printf 'release gate shield census witness:	1
# Round 10 (TASK #256, M1) rows: each is a line the ci.yml inventory needs to be able to refuse with.
# Pinned in the same table as everything else, for the round-8 reason -- a guard condition and the
# sentence it prints are both data, and a block can be neutered from either end.
# @pin CI_INV_PIN="jobs=7	1
# @pin CI_ANCHOR_PIN="gate-run=118	1
# @pin if [ ! -f "$CIYML" ]; then	1
# @pin if [ -n "$ci_inv_err" ]; then	1
# @pin if [ "$ci_inv_seen" != "$CI_INV_PIN" ]; then	1
# @pin printf 'release gate shield ci inventory: the ci.yml step census reads	1
# @pin if [ "$ci_anchor_seen" != "$CI_ANCHOR_PIN" ]; then	1
# @pin printf 'release gate shield ci inventory: the release-gate wiring reads	1
# @pin if [ -z "$ci_gate_literal" ]; then	1
# @pin printf 'ANALYZE STEP INVENTORY: PASS	1
# @pin printf 'ci inventory: %s\n'	5
# @pin     if (runs && ass) cl = "BOTH"	1
# @pin if (index(t, "./Tools/test-release-gate.sh")) gatehit = 1	1
# @pin if (index(t, "grep -qxF")) {	1
# @pin print "ERR\tno step runs ./Tools/test-release-gate.sh	1
# @pin ci_gate_literal="$(printf '%s\n' "$ci_inv" | awk -F'\t' '$1 == "LITERAL"	1
# @pin gate_literal_now="$(printf 'release gate fixtures: PASS	1
# @pin if [ "$gate_literal_now" != "$ci_gate_literal" ]; then	1
# @pin /^        if: / { stif = substr($0, 13); next }	1
# @pin printf "PROPS\tpipefail=%s coe=%s gate-if=%s	1
# @pin if (rr && gatehit) { if (gl != "") print	1
# @pin if (rr && litv != "") { if (al != "") print	1
# Round 10 (TASK #256, M2/M3/M4) rows: the sidecar witnesses, the interpreter preflight and the contract
# invocation. Same reason as the M1 rows above -- every one of these lines is a place where a guard can be
# deleted, duplicated or made inert, and the census is the only thing standing between that edit and a PASS.
# @pin ROOT="$(cd "$(dirname "$SELF")/.." && pwd)"	1
# @pin SHA_BIN="$(command -v sha256sum 2>/dev/null || true)"	1
# @pin if [ ! -x "$SHA_BIN" ]; then	1
# @pin release gate shield sidecar mismatch: no sha256sum binary	1
# @pin for sc in Tools/test-release-gate.sha256	1
# @pin if [ ! -f "$ROOT/$sc" ]; then	1
# @pin ( cd "$ROOT" && "$SHA_BIN" -c --strict "$sc" )	1
# @pin if [ "$sc_rc" -ne 0 ]; then	1
# @pin for rs_cand in "${RS_PY_OVERRIDE:-}"	1
# @pin if "$rs_cand" -c 'import sys; sys.exit(0 if sys.version_info >= (3, 8) else 1)'	1
# @pin if [ -z "$RS_PY" ]; then	1
# @pin release gate shield ci contract: no Python 3.8+ interpreter	1
# @pin for rs_side in Tools/ci-contract.py Tools/release-contract.tsv; do	1
# @pin printf 'release gate shield toolchain: bash %s	1
# @pin "$RS_PY" "$ROOT/Tools/ci-contract.py" --root "$ROOT" --expect-literal	1
# @pin if [ "$rs_c_rc" -ne 0 ]; then	1
# @pin rs_c_sum="$(/usr/bin/grep '^CI CONTRACT: PASS'	1
# @pin if [ -z "$rs_c_sum" ]; then	1
# Round 10 (TASK #256, M3/M4) sidecar-shape rows: the probe measured that an empty manifest exits 0 under
# `sha256sum -c --strict`, so the shape test is a guard, not decoration, and needs the same protection.
# @pin Tools/test-release-gate.sha256) sc_target=Tools/test-release-gate.sh ;;	1
# @pin sc_lines="$(/usr/bin/wc -l < "$ROOT/$sc"	1
# @pin sc_named="$(/usr/bin/grep -c -F -- "$sc_target"	1
# @pin if [ "$sc_lines" != "1" ] || [ "$sc_named" != "1" ]; then	1
# @pin must carry exactly one digest line naming	1
# Round 10 (TASK #256, M3) workflow-identity rows: the second reader of "these are the reviewed workflows".
# @pin GIT_BIN="$(command -v git 2>/dev/null || true)"	1
# @pin if [ ! -x "$GIT_BIN" ]; then	1
# @pin for wf_pair in ".github/workflows/ci.yml:ci_blob"	1
# @pin wf_pin="$(/usr/bin/awk -F'\t' -v k="$wf_key"	1
# @pin if [ -z "$wf_pin" ] || [ -z "$wf_have" ] || [ "$wf_pin" != "$wf_have" ]; then	1
# @pin Tools/ci-workflow.sha256) sc_target=.github/workflows/ci.yml ;;	1
# Round 10 (TASK #256, M2) contract-summary rows: the reader's own shape is data too.
# @pin CI_CONTRACT_RULES_PIN="39 rules, 0 bad"	1
# @pin rs_c_tail="$(printf '%s\n' "$rs_c_sum"	1
# @pin if [ "$rs_c_tail" != "$CI_CONTRACT_RULES_PIN" ]; then	1
# Round 10 (TASK #256, M2) per-rule-name rows: a canned summary is the cheap bypass.
# @pin rs_req_n=0	1
# @pin for rs_req in ci-gate-step-exists ci-assert-step-exists	1
# @pin if ! /usr/bin/grep -qx "contract: $rs_req ok"	1
# @pin no "contract: %s ok" line was printed	1
# @pin rs_req_n=$((rs_req_n + 1))	1
# @pin rs_rule_lines="$(/usr/bin/grep -c '^contract: '	1
# @pin rs_want_lines="${CI_CONTRACT_RULES_PIN%% rules*}"	1
# @pin if [ "$rs_rule_lines" != "$rs_want_lines" ]; then	1
# @pin the summary claims %s rules but printed %s per-rule lines	1
# @pin printf 'release gate shield ci contract: %s per-rule lines reported	1
# Round 11 (TASK #247, item 2) interpreter-vacuity rows: the child harness that proves the empty-reader
# guard still refuses. Same reason as the round-10 rows above -- the spawn, each assertion and the sentence
# they print are all places where a guard can be deleted, inverted or made inert, and the census is the only
# thing between that edit and a PASS that reports the check as having run.
# @pin if [ "${1:-}" != "--interp-child" ]; then	1
# @pin /bin/cat > "$rs_iv_dir/python3" <<'RS_IV_STUB'	1
# @pin RS_PY_OVERRIDE= PATH="$rs_iv_dir:${PATH:-}" "${BASH:-/bin/bash}" "$SELF" --interp-child	1
# @pin if [ "$rs_iv_rc" = 0 ]; then	1
# @pin /usr/bin/grep -qF 'the contract test exited 0 without printing a CI CONTRACT: PASS summary'	1
# @pin if /usr/bin/grep -qxF "$gate_literal_now" "$WORK/interp-child.out"; then	1
# @pin "python3 Python 3.99.0 (stub) at $rs_iv_dir/python3"	1
# @pin printf 'release gate shield interpreter vacuity: PASS (4 checks, child exit %d)	1
# Round 14 (TASK #263, AC-OPTIONS) rows: the live-shell-options block sits above everything else in this
# file, which makes it the one guard whose deletion would go unnoticed by every check below it. Each of the
# three lines is a place the block can be broken -- loop deleted (nothing is tested), comparison rewritten
# into a tautology, message softened -- and each is now counted before the first fixture runs.
# @pin for gate_opt in errexit nounset pipefail; do	1
# @pin case ":${SHELLOPTS:-}:" in *":$gate_opt:"*) ;; *) gate_opts_missing="$gate_opts_missing $gate_opt" ;; esac	1
# @pin release gate shield live shell options:	1
# Round 17 (TASK R17-D1, the #281 residuals in Docs/CI_GATES.md 9.11-9.15): two rows of the shape above
# were measured to be insufficient. (a) guard-tautology: #270 inverted the entry comparison to
# `[ -n "$gate_opts_missing" ] || [ -z "$gate_opts_missing" ]` and every pinned fragment stayed present, so
# the harness printed its PASS literal with pipefail absent (rc 0). The vacuous spelling is therefore now
# a FORBIDDEN fragment counted at zero. (b) T270-F4: the entry block reads the shell's options exactly once,
# so a `set +o pipefail` inserted anywhere below it contradicted nothing on the way to the verdict (rows
# G6/G8: rc 0, `PASS (17 runs, 0 bad)`, clean recomputed verifier). The block at the end of this file
# re-reads all three options a second way (`[[ -o ]]`, the shell's option table rather than the $SHELLOPTS
# string the entry guard parses) and proves two of them by EFFECT, so the reads cannot all be made to agree
# with a dropped option. Measured on bash 3.2.57 here: `( false | /bin/cat >/dev/null 2>&1 )` exits 1 with
# pipefail in force and 0 without it, and `( : "${unset}" )` fails with nounset in force and succeeds
# without; `shopt -q pipefail` is NOT usable (bash 3.2: "invalid shell option name", so it would refuse a
# good tree), and errexit has no effect oracle at all -- both `( false; printf NOTREACHED ) 2>/dev/null` and
# the same form under `|| true` print NOTREACHED with errexit on, which is why errexit is re-read but not
# re-proved. The tautology row closes the measured shape by name; the effect rows close the harm, because a
# neutralised entry comparison can no longer deliver a green PASS over a dropped option.
# @pin ] || [ -z "$gate_opts_missing" ]	0
# @pin [ "$r17_opts" = ok ]	1
# @pin release gate shield verdict shell options:	1
# @pin if ( false | /bin/cat >/dev/null 2>&1 ); then r17_opts="$r17_opts pipefail-effect-off"; fi	1
# @pin if ( : "${r17_gate_unbound_option_probe}" ) 2>/dev/null; then r17_opts="$r17_opts nounset-effect-off"; fi	1
# @pin if ! [[ -o pipefail ]]; then r17_opts="$r17_opts opttable-pipefail-off"; fi	1
# @pin if ! [[ -o errexit ]]; then r17_opts="$r17_opts opttable-errexit-off"; fi	1
# Round 17-E1 (TASK R17-E1, dated 2026-12-01): the residual the note above names and does not claim to close.
# A `set +o <option>` placed between the verdict block and the PASS printf escaped every read that block
# performs, which the R17-D1 battery measured as `post/late-pipefail-verdict`, `late-nounset-verdict` and
# `late-errexit-verdict`: rc 0, literal printed, because the drop happened after the last read. Position
# cannot be closed in-tree -- the block that reads can always be edited or preceded -- but the SPELLING can.
# This harness has no legitimate reason to relax a shell option anywhere in itself: `set -euo pipefail` is its
# contract, so each relaxation form is now forbidden at zero count and the census refuses it on whichever line
# it lands, before the first fixture runs and long before the verdict. The named rows say WHICH option an edit
# dropped; the generic row is what the named ones cannot cover, because `opt=pipefail; set +o "$opt"` contains
# none of the three fragments. Both shapes are executed by Tools/gate-probes.tsv rows late-pipefail-verdict,
# late-nounset-verdict and late-errexit-verdict, so this closure is re-proved on every run and not only claimed
# here. What it does not buy is unchanged and still stated: deleting these rows AND correcting the total is a
# coordinated edit, which is the out-of-band anchor's job (gate-probes row anchor-covers-harness-body).
# @pin set +o pipefail	0
# @pin set +o nounset	0
# @pin set +o errexit	0
# @pin set +o	0
# Round 18-C (TASK R18-C, dated 2026-12-01) closes the spelling class the note above over-claimed. The R18
# acceptance measured (r18-v1-ACCEPTANCE.md §A.4, handoff H1) that `set +e`, `set +u` and `trap 'exit 0' EXIT`
# placed between the verdict-time option reads at the end of this file and the PASS printf are invisible to
# every in-tree reader once the witness is re-signed: rc 0, 33 stdout lines, the certified literal printed, and
# only the out-of-band anchor objecting -- which §G of that report shows cannot fire in CI while
# vars.GATE_VERIFIER_SHA256 does not exist. `pipefail` has no letter form, so exactly two option letters and the
# status-swallowing EXIT trap were the unwitnessed branches of the four rows above, all of which pin the `-o`
# spelling.
# Design, and the honest floor. The rows are zero-count, so they name spellings this script must never contain
# rather than counting a guard: the corpus rule at the scanner below excludes comment lines, which is what makes
# banning a string possible at all. `set +` is the generic row and the only one with reach -- it fires on
# `set +a`, `set +E`, `set +f`, `set +x` and on any letter form a named row does not list, exactly as the generic
# `set +o` row above fires on `opt=pipefail; set +o "$opt"`. The two named rows exist so a refusal says WHICH
# option an edit dropped instead of only that a relaxation was written. A bare `trap` cannot be census-banned
# (this file legitimately installs `trap 'rm -rf "$WORK"' EXIT`), so the bannable strings are the two quoting
# forms of the exit-0 action; `trap 'exit 0` and `trap "exit 0` are prefix fragments, which also catch an action
# that does something before exiting (`trap 'exit 0; rm -rf $WORK' EXIT`).
# What this does NOT buy, stated because the next reader will be tempted to over-read it: a string census cannot
# see an indirect one (`t="exit 0"; trap "$t" EXIT`, or `set "${x:+-}e"`), and position cannot be closed from
# inside the file that is positioned in -- the block that reads can always be edited or preceded. Both are the
# anchor tier's job and are recorded as such in Docs/CI_GATES.md, not claimed here. Every row below is executed
# on each verifier run, so the closure is re-proved rather than asserted: Tools/gate-probes.tsv rows
# letter-e-verdict, letter-u-verdict, letter-a-generic, trap-exit0-single-verdict, trap-exit0-double-verdict.
# @pin set +	0
# @pin set +e	0
# @pin set +u	0
# @pin trap 'exit 0	0
# @pin trap "exit 0	0
# Measured while proving those five rows, and recorded because it narrows what the census buys. The probe-table
# rows insert BELOW the verdict-time reads (their whole-line anchor is the PASS printf at the end of this file),
# and each of them refuses with rc 1. A standalone battery (witness-h1.sh, cases M1-M8, run 2026-12-01 against a
# scratch copy of this tree) also inserted the same payloads ABOVE the census loop, which is reachable: the
# pinned table occupies comment lines, so a live statement placed among them executes before the scanner runs.
# Results, verbatim from that log: `set +e`, `set +u`, `set +a`, `set +i`, `set +b` -> rc 1 naming [set +];
# `trap 'exit 0' EXIT` and `trap "exit 0" EXIT` -> the same ERR line and the PASS literal withheld, but rc 0,
# because an EXIT handler installed before the refusal overrode its status; `set -o errexit` -> no census
# fragment matches, yet rc 1 from the sidecar identity guard naming Tools/test-release-gate.sha256. So the
# residual is one channel, not the shield: the harness's own exit status, and only for an EXIT-trap spelling
# planted in the header. It is not the load-bearing signal -- ci.yml asserts the exact PASS line with grep -qxF
# (absent in both trap cases, measured pass-token=0) and the outer verifier requires non-zero rc AND the token
# AND the PASS line absent. Closing the status channel would mean clearing EXIT handlers on every fatal path of
# this file or comparing `trap -p EXIT` at the verdict, neither of which this round attempts. Stated here so the
# paragraph above -- "the census refuses it on whichever line it lands" -- is not read as claiming the status.
self_census="$(awk -F'\t' '
  substr($0, 1, 7) == "# @pin " { np++; pat[np] = substr($1, 8); want[np] = $2; next }
  index($0, "SELF_CENSUS_ROWS_PIN=\"") == 1 { t = $0; sub(/^[^"]*"/, "", t); sub(/".*$/, "", t); rows_pin = t }
  { t = $0; sub(/^[ \t]+/, "", t); if (substr(t, 1, 1) == "#") next; nf++; f[nf] = $0 }
  END {
    if (np == 0 || np != rows_pin + 0)
      printf "ERR\trelease gate shield self-census: this file carries %d table rows and pins the total as %s -- the census table was edited or is unreadable, so nothing this script certifies can be trusted\n", np, (rows_pin == "" ? "nothing" : rows_pin)
    for (i = 1; i <= np; i++) {
      c = 0
      for (j = 1; j <= nf; j++) if (index(f[j], pat[i]) > 0) c++
      if (c != want[i] + 0) {
        bad = 1
        printf "ERR\trelease gate shield self-census: this script must contain [%s] exactly %s time(s) and contains it %d -- a check was deleted, duplicated or rewritten, so no verdict from this script can be trusted\n", pat[i], want[i], c
      }
    }
    if (!bad) printf "VERDICT\tok\n"
  }' "$SELF")"
# Empty output means the scanner never completed (awk failed or $SELF was unreadable); `set -euo pipefail`
# already aborts on that, and an empty value also fails the two TEXT tests below. No arithmetic is used
# anywhere here, because a numeric test on a mangled value dies inside an `if`, takes the FALSE branch and
# prints PASS (round-6 PM MUTANT B2, Docs/CI_GATES.md).
self_err="$(printf '%s\n' "$self_census" | awk -F'\t' '$1 == "ERR" { sub(/^ERR\t/, ""); print }')"
if [ -n "$self_err" ]; then
  printf '%s\n' "$self_err" >&2
  exit 1
fi
self_certified=no
if [ "$(printf '%s\n' "$self_census" | awk -F'\t' '$1 == "VERDICT" { print $2 }')" = ok ]; then
  self_certified=yes
fi
# --- census-core witness read by grep, not by the scanner (round 9, TASK #256, R9-3) -----------
# The self-census above is implemented in the awk program whose output it reads, so no row of its own
# table can prove that the program still compares anything: a pinned line rewritten into a tautology
# is still a pinned line that exists. The round-8 PM battery measured exactly that (rows
# pinscanner+n-343, pinscanner+n-scan344, n-scan344 alone: rc 0, 17 ok, 0 BAD, zero stderr bytes, the
# certified literal printed) -- rewriting `if (c != want[i] + 0)` into `if (0)` leaves every row
# satisfied, because the loop then counts without judging. This block is a second reader of the same
# bytes, written in a language the census does not police, and it runs unconditionally before a single
# fixture is seeded. A fragment that leaves the code corpus names the rewrite instead of passing.
# What it does NOT buy, stated because the next reader will be tempted to over-read it: any in-file
# check can be deleted, so the pair is MUTUAL surveillance and not a fixed point. Deleting this block
# refuses by name only because the rows appended below pin its shape; deleting those rows with it
# moves the pinned total and the scanner refuses; rewriting the scanner, this block, those rows and
# the total together in one commit is internally consistent and stays green -- that class is not
# reachable from inside this file at all. Docs/CI_GATES.md carries it as a dated residual with the row
# names that measure it, next to the only outside closure that would work: a digest witness in the
# byte-frozen .github/workflows/ci.yml, which is BLOCKED because ci.yml is byte-locked here and a
# push needs the owner's credentials.
# Counting with grep -cF, never -E: BSD ERE does not treat alternation the way the round-8 control
# assumed, and a control row measured on it was invalid (measured with /usr/bin/grep (BSD grep, GNU
# compatible) 2.6.0-FreeBSD on macOS 27.2 arm64).
xw_code="$(/usr/bin/grep -v '^[[:space:]]*#' "$SELF" | /usr/bin/grep -v '^[[:space:]]*$' | /usr/bin/grep -v 'WITNESS-LOCAL[[:space:]]*$')" # WITNESS-LOCAL
xw_a="$(printf '%s\n' "$xw_code" | /usr/bin/grep -cF -- 'for (j = 1; j <= nf; j++) if (index(f[j], pat[i]) > 0) c++' || true)" # WITNESS-LOCAL
xw_b="$(printf '%s\n' "$xw_code" | /usr/bin/grep -cF -- 'if (c != want[i] + 0) {' || true)" # WITNESS-LOCAL
xw_c="$(printf '%s\n' "$xw_code" | /usr/bin/grep -cF -- 'if (np == 0 || np != rows_pin + 0)' || true)" # WITNESS-LOCAL
xw_d="$(printf '%s\n' "$xw_code" | /usr/bin/grep -cF -- 'if (substr(t, 1, 1) == "#") next' || true)" # WITNESS-LOCAL
xw_e="$(printf '%s\n' "$xw_code" | /usr/bin/grep -cF -- 'if (!bad) printf "VERDICT\tok\n"' || true)" # WITNESS-LOCAL
xw_f="$(printf '%s\n' "$xw_code" | /usr/bin/grep -cF -- 'substr($0, 1, 7) == "# @pin "' || true)" # WITNESS-LOCAL
XW_SEEN="$xw_a $xw_b $xw_c $xw_d $xw_e $xw_f"
XW_EXPECT_PIN="1 1 1 1 1 1"
[ "$XW_SEEN" = "$XW_EXPECT_PIN" ] \
  || { printf 'release gate shield census witness: six fixed-string greps over the executable lines of this file read %s where the pinned reading is %s -- the self-census scanner cannot certify its own comparison, so this is the second reader, and it found the scanner rewritten, a comparison deleted, or this block edited. Positions are counting-loop, comparison, total-guard, corpus-rule, verdict-emission, pin-rule.\n' "$XW_SEEN" "$XW_EXPECT_PIN" >&2; exit 1; }



# --- ci.yml step inventory (round 10, TASK #256, M1) --------------------------------------
# Everything above this line reads release.yml and this file. Nothing outside this script had ever
# looked at .github/workflows/ci.yml -- the workflow that decides whether a refusal in this file is
# noticed by anyone. The round-9 residual named the gap (Docs/CI_GATES.md, dated 2026-11-29: "the only
# outside closure that would work: a digest witness in the byte-frozen .github/workflows/ci.yml, which
# is BLOCKED because ci.yml is byte-locked here and a push needs the owner's credentials"), and the
# mutation the round-10 brief describes is real and was verified against the blob this round pins
# (ab5080d1aa3ccd47b1087faf63e00cb3ba485176, sha256 537eabbc16c620789351f3bba85800e3ed0f56e07d9a5fa23c192d7d01cc88a3):
# deleting ci.yml:123-126 leaves the gate step running with its output discarded, and deleting
# ci.yml:118-121 removes the only step that runs this script at all. Neither edit touches release.yml,
# so every check above this line stays green either way.
#
# What this block is: the harness reading the REAL workflow file out of the checkout the runner is
# already in, classifying every step by what it can actually fail, and refusing by name if the
# enforcement structure has moved. It is reachable without editing ci.yml, so it closes the gap that
# round 9 recorded as BLOCKED -- but it is NOT the digest witness round 9 asked for, and reading it as
# one would be wrong. A witness inside the file it protects has the same limit the self-census above
# has: delete this block together with its table rows and the pinned strings and the commit is
# internally consistent. What changes is the shape of that commit. Before this block the bypass is a
# four-line deletion in a file no check reads; after it the bypass must be a coordinated edit across
# two files, and the golden-corpus step at ci.yml:128-135 means the sidecar and contract edits of
# rounds 10 M3/M4 have to be committed, i.e. visible in the PR diff. Docs/CI_GATES.md carries the
# measured floor with the row names that produce it.
#
# Two answers the round-10 brief asked for as evidence rather than as assertion, both produced by the
# census below and pinned here so a change is loud: (1) the harness's exit code DOES reach the job --
# ci.yml:120 sets `set -euo pipefail` before ci.yml:121 pipes this script through `tee -a`, so
# pipefail preserves the left-hand status and PROPS reads pipefail=yes for that step; (2) exactly ONE
# step asserts a literal from this script (ci.yml:123-126) and that step's own exit code is the only
# thing that checks it, which is why the asserted string is compared against what this script prints
# near the end of this file instead of being assumed equal.
CIYML=".github/workflows/ci.yml"
if [ ! -f "$CIYML" ]; then
  printf 'release gate shield ci inventory: %s is not readable from the repository root, so the claim that CI runs this script is not a checked fact\n' "$CIYML" >&2
  exit 1
fi
# Text comparisons, never arithmetic (the MUTANT B2 lesson, recorded beside the header read-back
# below): a mangled or empty value must take the FAIL branch, not die inside `if`. Each pinned string
# is one line of one file, so a maintainer who intentionally changes ci.yml edits one string here --
# and Tools/ci-contract.py, which is the second reader of the same bytes.
CI_INV_PIN="jobs=7 steps=58 PROVES=25 ASSERTS=7 BOTH=1 NEUTRAL-action=18 NEUTRAL-info=7 | platform-conformance steps=12 PROVES=7 ASSERTS=3 BOTH=0 NEUTRAL-action=2 NEUTRAL-info=0 | macos-integration steps=11 PROVES=7 ASSERTS=1 BOTH=0 NEUTRAL-action=2 NEUTRAL-info=1"
CI_ANCHOR_PIN="gate-run=118 assert=123 golden=128 versions=78 licence=88 job-continue-on-error=1 | pipefail=yes coe=no gate-if=none golden-after-gate=yes same-log=yes assert-if=none"
ci_inv="$(awk '
function fin(  cl) {
  if (nm == "") return
  st++
  cl = "NEUTRAL-info"
  if (uu) cl = "NEUTRAL-action"
  else if (rr) {
    if (runs && ass) cl = "BOTH"
    else if (runs) cl = "PROVES"
    else if (ass) cl = "ASSERTS"
  }
  c[cl]++
  if (jk == FOCAL1) { f[cl]++; fs++ }
  if (jk == FOCAL2) { g[cl]++; gs++ }
  if (rr && gatehit) { if (gl != "") print "ERR\ttwo steps run the release-gate harness"; gl = ln; glpf = pf ? "yes" : "no"; glcoe = coe ? "yes" : "no"; gllog = loghit ? "yes" : "no"; gif = stif }
  if (rr && litv != "") { if (al != "") print "ERR\ttwo steps assert the release-gate literal"; al = ln; lit = litv; allog = loghit ? "yes" : "no"; aif = stif }
  if (index(nm, "golden corpus")) { if (gol != "") print "ERR\ttwo golden-corpus steps"; gol = ln }
  if (index(nm, "version sources agree")) vern = ln
  if (index(nm, "licence records")) licn = ln
  nm = ""; coe = 0; uu = 0; rr = 0; runs = 0; ass = 0; pf = 0; gatehit = 0; loghit = 0; litv = ""; ln = 0; stif = ""
}
function scan(t) {
  if (t ~ /\.\/(Tools|Tests)\// || t ~ /python3/ || t ~ /worker\/tools/ || t ~ /\.ps1/ || t ~ /git status/) runs = 1
  if (t ~ /grep -q/ || t ~ /-Pattern/ || t ~ /verdict in @\(/) ass = 1
  if (index(t, "set -euo pipefail")) pf = 1
  if (index(t, "./Tools/test-release-gate.sh")) gatehit = 1
  if (index(t, "conformance.log")) loghit = 1
  if (index(t, "grep -qxF")) {
    q = index(t, "\047")
    if (q) { rest = substr(t, q + 1); q2 = index(rest, "\047"); if (q2) litv = substr(rest, 1, q2 - 1) }
  }
}
BEGIN { FOCAL1 = "platform-conformance"; FOCAL2 = "macos-integration"; st = 0; jobs = 0 }
/^jobs:[ ]*$/ { injobs = 1; next }
!injobs { next }
/^  [a-z][A-Za-z0-9_-]*:[ ]*$/ { fin(); nm = ""; jobs++; jk = substr($1, 1, length($1) - 1); next }
/^    continue-on-error:[ ]*true/ { jcoe++ }
/^      - name: / { fin(); nm = substr($0, 15); ln = NR; next }
/^        if: / { stif = substr($0, 13); next }
/^        uses: / { uu = 1; next }
/^        continue-on-error:[ ]*true/ { coe = 1; next }
/^        run: / { rr = 1; scan(substr($0, 14)); next }
/^          / { if (rr) scan($0); next }
END {
  fin()
  printf "FACTS\tjobs=%d steps=%d PROVES=%d ASSERTS=%d BOTH=%d NEUTRAL-action=%d NEUTRAL-info=%d\n", jobs, st, c["PROVES"] + 0, c["ASSERTS"] + 0, c["BOTH"] + 0, c["NEUTRAL-action"] + 0, c["NEUTRAL-info"] + 0
  printf "FOCAL1\t%s steps=%d PROVES=%d ASSERTS=%d BOTH=%d NEUTRAL-action=%d NEUTRAL-info=%d\n", FOCAL1, fs, f["PROVES"] + 0, f["ASSERTS"] + 0, f["BOTH"] + 0, f["NEUTRAL-action"] + 0, f["NEUTRAL-info"] + 0
  printf "FOCAL2\t%s steps=%d PROVES=%d ASSERTS=%d BOTH=%d NEUTRAL-action=%d NEUTRAL-info=%d\n", FOCAL2, gs, g["PROVES"] + 0, g["ASSERTS"] + 0, g["BOTH"] + 0, g["NEUTRAL-action"] + 0, g["NEUTRAL-info"] + 0
  printf "ANCHORS\tgate-run=%s assert=%s golden=%s versions=%s licence=%s job-continue-on-error=%d\n", gl, al, gol, vern, licn, jcoe + 0
  printf "PROPS\tpipefail=%s coe=%s gate-if=%s golden-after-gate=%s same-log=%s assert-if=%s\n", glpf, glcoe, (gif == "" ? "none" : gif), (gol != "" && gol > gl ? "yes" : "no"), (gllog == "yes" && allog == "yes" ? "yes" : "no"), (aif == "" ? "none" : aif)
  printf "LITERAL\t%s\n", lit
  if (gl == "") print "ERR\tno step runs ./Tools/test-release-gate.sh -- this script is not wired into CI"
  if (al == "") print "ERR\tno step asserts the release-gate literal -- a refusal here would be discarded"
  if (gol == "") print "ERR\tno golden-corpus step -- a tracked file this script depends on could be edited or removed unnoticed"
}' "$CIYML")"
ci_facts="$(printf '%s\n' "$ci_inv" | awk -F'\t' '$1 == "FACTS" { print $2 }')"
ci_focal1="$(printf '%s\n' "$ci_inv" | awk -F'\t' '$1 == "FOCAL1" { print $2 }')"
ci_focal2="$(printf '%s\n' "$ci_inv" | awk -F'\t' '$1 == "FOCAL2" { print $2 }')"
ci_anchors="$(printf '%s\n' "$ci_inv" | awk -F'\t' '$1 == "ANCHORS" { print $2 }')"
ci_props="$(printf '%s\n' "$ci_inv" | awk -F'\t' '$1 == "PROPS" { print $2 }')"
ci_gate_literal="$(printf '%s\n' "$ci_inv" | awk -F'\t' '$1 == "LITERAL" { sub(/^LITERAL\t/, ""); print }')"
ci_inv_err="$(printf '%s\n' "$ci_inv" | awk -F'\t' '$1 == "ERR" { sub(/^ERR\t/, ""); print }')"
if [ -n "$ci_inv_err" ]; then
  printf '%s\n' "$ci_inv_err" >&2
  exit 1
fi
ci_inv_seen="$ci_facts | $ci_focal1 | $ci_focal2"
if [ "$ci_inv_seen" != "$CI_INV_PIN" ]; then
  printf 'release gate shield ci inventory: the ci.yml step census reads [%s] where this script pins [%s] -- a step was added, deleted, re-indented or re-ordered, so the classification this file depends on is no longer the one CI has\n' "$ci_inv_seen" "$CI_INV_PIN" >&2
  exit 1
fi
ci_anchor_seen="$ci_anchors | $ci_props"
if [ "$ci_anchor_seen" != "$CI_ANCHOR_PIN" ]; then
  printf 'release gate shield ci inventory: the release-gate wiring reads [%s] where this script pins [%s] -- the gate step, the step that asserts its literal, the golden-corpus step, or a property that makes either of them able to fail a job is not what this file documents\n' "$ci_anchor_seen" "$CI_ANCHOR_PIN" >&2
  exit 1
fi
if [ -z "$ci_gate_literal" ]; then
  printf 'release gate shield ci inventory: the assert step in ci.yml carries no quoted literal to compare with what this script prints\n' >&2
  exit 1
fi
printf 'ci inventory: %s\n' "$ci_facts"
printf 'ci inventory: %s\n' "$ci_focal1"
printf 'ci inventory: %s\n' "$ci_focal2"
printf 'ci inventory: %s\n' "$ci_anchors"
printf 'ci inventory: %s\n' "$ci_props"
printf 'ci inventory: literal asserted by ci.yml = [%s]\n' "$ci_gate_literal"
printf 'ANALYZE STEP INVENTORY: PASS\n'

# --- tracked sidecar witnesses and the contract interpreter (round 10, TASK #256, M2/M3/M4) ----------
# What the ci.yml inventory above cannot do: it reads a file, so it proves structure, not that the bytes it
# read are the bytes a reviewer approved. Rounds 7-9 could only offer the digest of the *extracted gate
# body*, which the file itself computes. This block adds the external half that IS reachable without
# editing ci.yml: three tracked `.sha256` sidecars, verified with `sha256sum -c --strict`, which this host
# was measured on before it was wired (probe below), plus the interpreter and file-presence preflight for
# the contract layer.
#
# Measured probe: /private/tmp/rs-256-bin/r10-shaprobe.sh, log /private/tmp/rs-256-bat/logs/r10-sha-probe.log
# (sha256 2e7fda4a0c17a4e8bc66081334b6a812f2219d871053941ab93d24d1f6db379b), 15 rows, all as measured, on
# /sbin/sha256sum = "sha256sum (Darwin) 1.0" / macOS 27.2 arm64: matching member -> rc 0 "<path>: OK"; bytes
# differ -> rc 1 "FAILED"; manifest absent -> rc 1; listed file absent -> rc 1 WITH and WITHOUT --strict, and
# --ignore-missing is the flag that would turn that into rc 0, so this script must never pass it; a malformed
# line -> rc 1 with --strict but rc 0 without it (only a WARNING), which is the case --strict actually buys
# here and is why a sidecar whose digest is stripped cannot certify; an unknown flag -> rejected; an empty
# manifest -> rc 0, which is why the existence test below is separate from the digest test; a member path
# outside the verify cwd -> followed and verified, so the cwd ($ROOT) is the boundary, not sha256sum.
# NOT VERIFIED on the runner: Ubuntu/GNU coreutils behaviour is inferred from release.yml:345, which already
# depends on `sha256sum -c --strict` and is exercised by the Windows/Linux-adjacent CI jobs, not measured by
# this script here.
#
# The limit, stated before anyone over-reads it: a sidecar cannot pin itself, and neither can this file
# contain its own digest. Deleting `Tools/test-release-gate.sha256` is refused here (missing -> named
# refusal), and editing a witness *together with* the bytes it witnesses stays internally consistent, which
# is the same coordinated-edit floor rounds 7-9 recorded one layer down. What moves is what a reviewer
# sees: ci.yml:128-135 refuses any dirty tree, so the sidecar rewrite cannot be smuggled in uncommitted --
# it must appear as a line change in the PR diff next to the file it witnesses.
ROOT="$(cd "$(dirname "$SELF")/.." && pwd)"
SHA_BIN="$(command -v sha256sum 2>/dev/null || true)"
[ -n "$SHA_BIN" ] || SHA_BIN="$ROOT/.no-sha256sum"
if [ ! -x "$SHA_BIN" ]; then
  printf 'release gate shield sidecar mismatch: no sha256sum binary was reachable, so this script cannot prove that the tracked witnesses describe the bytes on disk\n' >&2
  exit 1
fi
for sc in Tools/test-release-gate.sha256 Tools/ci-contract.sha256 Tools/release-contract.sha256 Tools/ci-workflow.sha256 Tools/release-workflow.sha256; do
  case "$sc" in
    Tools/test-release-gate.sha256) sc_target=Tools/test-release-gate.sh ;;
    Tools/ci-contract.sha256) sc_target=Tools/ci-contract.py ;;
    Tools/release-contract.sha256) sc_target=Tools/release-contract.tsv ;;
    Tools/ci-workflow.sha256) sc_target=.github/workflows/ci.yml ;;
    Tools/release-workflow.sha256) sc_target=.github/workflows/release.yml ;;
    *) sc_target="" ;;
  esac
  if [ ! -f "$ROOT/$sc" ]; then
    printf 'release gate shield sidecar mismatch: %s is absent, so there is no committed digest witness for the file it is supposed to cover\n' "$sc" >&2
    exit 1
  fi
  # Existence is not enough. Probe row 11 measured that `sha256sum -c --strict` on an EMPTY manifest exits 0,
  # so a sidecar truncated to zero bytes would certify nothing while still being "verified"; a sidecar with a
  # second member would silently widen what one witness claims to cover. Hence: exactly one line, and that
  # line must name the file this sidecar exists to witness. Comparisons are text, not arithmetic, for the
  # round-6 MUTANT B2 reason.
  sc_lines="$(/usr/bin/wc -l < "$ROOT/$sc" | /usr/bin/tr -d ' ')"
  sc_named="$(/usr/bin/grep -c -F -- "$sc_target" "$ROOT/$sc" 2>/dev/null || true)"
  if [ "$sc_lines" != "1" ] || [ "$sc_named" != "1" ]; then
    printf 'release gate shield sidecar mismatch: %s must carry exactly one digest line naming %s, and carries %s line(s) with %s mention(s) of it -- an emptied, doubled or redirected witness exits 0 without certifying anything\n' "$sc" "$sc_target" "$sc_lines" "$sc_named" >&2
    exit 1
  fi
  sc_rc=0
  ( cd "$ROOT" && "$SHA_BIN" -c --strict "$sc" ) > "$WORK/sidecar.out" 2>&1 || sc_rc=$?
  if [ "$sc_rc" -ne 0 ]; then
    printf 'release gate shield sidecar mismatch: %s does not verify the bytes on disk (exit %d): ' "$sc" "$sc_rc" >&2
    /bin/cat "$WORK/sidecar.out" >&2
    exit 1
  fi
done
# Workflow identity, read a second way. The sidecars above prove the bytes on disk match the bytes a digest
# recorded; they do not prove that the recorded digest belongs to the head a reviewer approved. The
# round-10 brief pins both workflow files by GIT BLOB id (ci.yml ab5080d1aa3ccd47b1087faf63e00cb3ba485176,
# release.yml 3a74d70973469896f1f8e34ac6a7be7aa73a8f74), which is the identity GitHub itself shows, so that
# value is carried in Tools/release-contract.tsv and re-derived here with `git hash-object`. Two readers of
# the same fact (a sha256 witness and a git blob pin) refuse independently: rewriting one of them leaves the
# other complaining, and a coordinated rewrite of both is a diff in two tracked files, not an invisible edit.
# Dated note, 2026-12-01 (round 17, TASK R17-D1, #264): the two ids quoted above are the round-10 values and
# are kept exactly as that brief wrote them. At this head ci.yml has since moved to
# e8d05f61bad1fb8a8e6e80532cb1412d7eb71f4e, because the UPDATE NETWORK verdict needle converged on the count
# measured by executing the tier (392, not the inherited 83). The prose can therefore be historical without
# being load-bearing: the loop below never reads it, it compares the table against `git hash-object`, so a
# stale id in a comment refuses nothing and an actual mismatch still refuses by value.
# Dated addendum, 2026-12-01 (TASK R18-C): that "this head" is now two generations behind, and this addendum
# was itself rewritten once. Its first draft claimed the R18-C edits left ci.yml at 5481ab1b; its second said
# 69db704b. Both were written from a working tree mid-edit and neither names a commit -- 69db704b exists only
# in a scratch worktree and in the sentence above, which is why it is recorded here rather than deleted. The
# committed lineage is ab5080d1aa3ccd47b1087faf63e00cb3ba485176 (round 10) -> e8d05f61bad1fb8a8e6e80532cb1412d7eb71f4e
# at 6607c1db, where the UPDATE NETWORK verdict needle converged on the executed 392 -> 5481ab1b12fcb379fcc91b5031f2e79de5f31e49
# at addba1f2, needle 392 -> 413 -> 1c7add2afb0fb10d86cdab83c5d9dfdbd57d637f here, where it moves 413 -> 422.
# That needle is the fourth value re-derived by executing the tier instead of inheriting it, and the reason the
# inherited one was wrong is written into Tests/UpdateNetworkTests.swift: the round's own handoff arithmetic
# declared three new sites where two existed, and nothing caught it because run.sh aborts at unit 8 on a machine
# with no worker venv, so UPDATE NETWORK never ran and the mismatch stayed hypothetical.
#
# The only load-bearing copy of the id is Tools/release-contract.tsv:46 `ci_blob`, which is re-pinned in the
# same commit as the bytes and is compared against `git hash-object` by the loop below. Measured after every
# edit in the R18-C worktree: 679 lines, blob 1c7add2afb0fb10d86cdab83c5d9dfdbd57d637f, sha256
# 3383630ad40af0913648c9f2187c9dff179696e6958b80367179335ea9ce6292. Seven lines changed across five edit
# sites (:53-54, :109, :283-284, :293, :294), no line added or removed, which is what keeps both pinned ci
# inventories above exact -- and this run
# proves it, because CI_INV_PIN and CI_ANCHOR_PIN are compared here rather than quoted. The superseded
# mid-edit identity 01be827e987efb8f43da69237eed753b7c10f4b9 (sha256 47cbc1fc7a735525e9adcb2c0579a7c67b6ec3f80f5d1a9019025d3cb0516c95,
# needle 421) is named here because it was real: it is the tree that `./Tests/run.sh` compiled and ran, and
# the redaction row L3 plus the count re-pin to 422 are what moved it. 422 is the executed figure -- the tier
# printed `seen 421, expected 421` and `UPDATE NETWORK TESTS: PASS (422 checks)`.
#
# What moving ci.yml does NOT do, stated because the paragraph above is easy to overread: ci.yml:121 runs this
# script as `./Tools/test-release-gate.sh 2>&1 | tee ...` and carries no digest of its bytes, so editing this
# harness cannot move ci.yml's blob, and ci.yml's blob pin cannot see a harness edit. The harness is guarded a
# different way -- Tools/test-release-gate.sha256, verified by the sidecar loop below and listed as a member of
# the out-of-band anchor by Tools/verify-gate.py -- so harness drift moves the composite digest through its own
# sidecar and through nothing else. The two directions are independent, which is the point of having both.
GIT_BIN="$(command -v git 2>/dev/null || true)"
[ -n "$GIT_BIN" ] || GIT_BIN="$ROOT/.no-git"
if [ ! -x "$GIT_BIN" ]; then
  printf 'release gate shield workflow identity: no git binary was reachable, so the blob ids this script pins cannot be re-derived and the workflow on disk is unproven\n' >&2
  exit 1
fi
for wf_pair in ".github/workflows/ci.yml:ci_blob" ".github/workflows/release.yml:rel_blob"; do
  wf_path="${wf_pair%%:*}"
  wf_key="${wf_pair##*:}"
  wf_pin="$(/usr/bin/awk -F'\t' -v k="$wf_key" '$1 == k { print $2 }' "$ROOT/Tools/release-contract.tsv")"
  wf_have="$( cd "$ROOT" && "$GIT_BIN" hash-object "$wf_path" 2>/dev/null || true)"
  if [ -z "$wf_pin" ] || [ -z "$wf_have" ] || [ "$wf_pin" != "$wf_have" ]; then
    printf 'release gate shield workflow identity: %s hashes to blob [%s] while Tools/release-contract.tsv pins [%s] -- the workflow on disk is not the reviewed head this contract was written against\n' "$wf_path" "$wf_have" "$wf_pin" >&2
    exit 1
  fi
  printf 'release gate shield workflow identity: %s = blob %s\n' "$wf_path" "$wf_have"
done
# Interpreter discovery. bash 3.2 has no associative arrays, so this is a plain ordered loop over candidate
# paths: RS_PY_OVERRIDE (an operator may point the harness at an interpreter), then PATH `python3`, then the
# three absolute fallbacks. A candidate is accepted only if it can evaluate a version test, so a stub or a
# Python 2 on PATH is skipped rather than trusted.
# Dated addition, 2026-11-29 (round 13, TASK #250, item 6): A BROKEN OVERRIDE IS A FAILURE, NOT A FALLBACK.
# The round-12 adversarial matrix measured the opposite (row p4-py-override-missing): candidate acceptance in
# the loop below is `[ -n ] && [ -x ] && version probe`, so an RS_PY_OVERRIDE pointing at a nonexistent path
# failed the test, hit `continue`, and the run went GREEN on PATH's interpreter. An override that is silently
# ignored is not an override -- it lets a job name an interpreter that does not exist yet (or that an earlier
# step was supposed to install) and still be certified as if the operator's choice had been honoured. So when
# the variable is SET and is not a usable Python 3.8+ interpreter, this run refuses and names it. Three
# deliberate boundaries: (1) an UNSET or empty override changes nothing, which is the common case and the one
# the interpreter-vacuity child below relies on -- it clears RS_PY_OVERRIDE precisely so PATH is consulted, and
# clearing it to empty still takes this branch's `[ -n ]` as false, so that self-test is unaffected; (2) the
# refusal is checked before the loop, not after, so a usable PATH interpreter cannot rescue a broken override;
# (3) the version probe here is the same expression the loop uses, so a real interpreter that is merely too old
# is refused with the same sentence rather than being skipped. This adds exactly one `exit 1` to the file, so
# the pinned count row for that fragment moves 37 -> 38; no new `# @pin` row is added, because a row that only
# restates a line I just wrote proves nothing about the line (round-11 conclusion, Docs/CI_GATES.md §7.5).
if [ -n "${RS_PY_OVERRIDE:-}" ] && { [ ! -x "$RS_PY_OVERRIDE" ] || ! "$RS_PY_OVERRIDE" -c 'import sys; sys.exit(0 if sys.version_info >= (3, 8) else 1)' >/dev/null 2>&1; }; then
  printf 'release gate shield ci contract: RS_PY_OVERRIDE names %s, which is not an executable Python 3.8+ interpreter, so this run refuses rather than substituting an interpreter found elsewhere\n' "$RS_PY_OVERRIDE" >&2
  exit 1
fi
RS_PY=""
for rs_cand in "${RS_PY_OVERRIDE:-}" "$(command -v python3 2>/dev/null || true)" /usr/bin/python3 /usr/local/bin/python3 /opt/homebrew/bin/python3; do
  [ -n "$rs_cand" ] || continue
  [ -x "$rs_cand" ] || continue
  if "$rs_cand" -c 'import sys; sys.exit(0 if sys.version_info >= (3, 8) else 1)' >/dev/null 2>&1; then
    RS_PY="$rs_cand"
    break
  fi
done
# THE HOLE THIS LAYER CREATES, AND THE CHOICE MADE ABOUT IT. Tools/ci-contract.py is the second reader of
# ci.yml/release.yml, and a Python reader needs an interpreter that the shell cannot guarantee. Two options
# existed: print a warning and continue (the contract layer then vanishes silently on any host without
# Python 3 -- exactly the shape of the bypass), or refuse. This picks REFUSE, and the refusal is reached
# only when nothing in the loop above works: RS_PY_OVERRIDE, then PATH python3, then the three absolute
# fallbacks /usr/bin/python3, /usr/local/bin/python3, /opt/homebrew/bin/python3.
# Dated correction, 2026-11-29 (round 11, TASK #247, item 1). This comment used to state that the choice
# was testable "with PATH cleared and no override set, the harness exits 1 naming the interpreter". That
# sentence was FALSE, and the cause is the deliberate fallback list in the loop above: clearing PATH makes the
# loop select the Apple 3.9.6 at /usr/bin/python3 and the run goes GREEN. Measured on the round-10 head
# three ways with /private/tmp/rs-247-bin/r11-probe.py, which builds a PATH containing every executable of
# /usr/bin, /bin, /sbin, /usr/sbin except any python* name: (a) PATH without python*, no override -> rc 0,
# empty stderr, the certified verdict line present, toolchain line "python3 Python 3.9.6 at
# /usr/bin/python3"; (b) PATH=/nonexistent -> rc 127 at this file's own SELF computation, where `dirname` is
# already unreachable, so the branch below is never even entered; (c) a stub python3 placed FIRST on PATH,
# which passes the version probe above and then prints nothing -> rc 1 with the named refusal beginning
# "the contract test exited 0 without printing a CI CONTRACT: PASS summary", and no certified verdict line.
# (c) is the falsifiable reproduction of the fail-closed behaviour, and it is no longer carried by a
# comment alone: the interpreter-vacuity block near the end of this file spawns exactly that child run and
# refuses if the child ever stops refusing. The availability cost of REFUSE is unchanged and still real: a
# host that finds no Python 3.8+ anywhere blocks this step instead of passing it, and ci.yml's own toolchain
# step requires >= 3.10 two steps before the gate runs. Portability of the contract layer is measured, not
# assumed: the same bytes print CI CONTRACT: PASS (39 rules, 0 bad) under Homebrew git 2.56.0 + CPython
# 3.15.0 and under Apple git 2.54.0 + CPython 3.9.6.
if [ -z "$RS_PY" ]; then
  printf 'release gate shield ci contract: no Python 3.8+ interpreter was found through RS_PY_OVERRIDE, PATH python3 or the three absolute fallbacks, so the contract rules cannot run and this gate refuses rather than certify an unchecked workflow\n' >&2
  exit 1
fi
for rs_side in Tools/ci-contract.py Tools/release-contract.tsv; do
  if [ ! -f "$ROOT/$rs_side" ]; then
    printf 'release gate shield ci contract: %s is absent, so the contract rules this gate documents cannot be evaluated at all\n' "$rs_side" >&2
    exit 1
  fi
done
# Dated addition, 2026-11-29 (round 13, TASK #250, item 6): the toolchain line below reports the interpreter
# PATH the shell happened to select and the string `-V` prints, which is what the round-11 vacuity self-test
# greps for. Neither is an identity: `python3` may be a shim or a symlink, and `-V` is whatever that binary
# chooses to claim. The extra field asks the interpreter, in the same process the contract reader is about to
# run under, for sys.implementation.name, sys.version_info and os.path.realpath(sys.executable), so a wrapper
# that reports one thing and resolves to another is visible in the same log line. It is disclosure, not
# enforcement: an interpreter that lies inside that -c expression is still believed, and a stub that answers
# the probe with nothing prints the explicit placeholder rather than an empty field. The field is appended
# after the existing `python3 %s at %s` text so the interpreter-vacuity assertion below keeps matching it.
rs_ident="$("$RS_PY" -c 'import sys, os; print("%s %s %s" % (sys.implementation.name, ".".join(str(x) for x in sys.version_info[:3]), os.path.realpath(sys.executable)))' 2>/dev/null || true)"
if [ -z "$rs_ident" ]; then rs_ident="not-reported-by-the-selected-interpreter"; fi
printf 'release gate shield toolchain: bash %s; sha256sum %s at %s; git %s at %s; python3 %s at %s; python3 identity %s\n' \
  "${BASH_VERSION:-not-bash}" \
  "$("$SHA_BIN" --version 2>&1 | /usr/bin/head -1 || true)" \
  "$SHA_BIN" \
  "$("$GIT_BIN" --version 2>&1 | /usr/bin/head -1 || true)" \
  "$GIT_BIN" \
  "$("$RS_PY" -V 2>&1 | /usr/bin/head -1 || true)" \
  "$RS_PY" \
  "$rs_ident" \
  || true

# --- job-structure pins (SEC-HYGIENE round 6, TASK #232) --------------------------------
# Rounds 3-5 added pins INSIDE the extraction window, which cannot fix a window-selection
# defect: the harness certified text it located by NAME, not the step the runner EXECUTES.
# Measured at the base head (log /private/tmp/rs-235-logs/r6-02-before-battery.log, row
# s-if-false): ONE added line `        if: false` under the gate header left this script
# printing `release gate fixtures: PASS (17 runs, 0 bad)` with rc 0, 17 ok lines and 0 stderr
# bytes, while ruby psych read the same file back as `step[3] ... if=false publish_index=4` --
# i.e. Actions skips the checksum gate and Publishes anyway, and ci.yml's required literal is
# still satisfied. These pins therefore read the file's STRUCTURE: header uniqueness, step-level
# attributes, step order inside the release job, and the job's own condition.
# Every probe below is awk, never grep, inside a command substitution: under `set -euo pipefail`
# a zero-match grep aborts the run before its named message can print (the trap recorded in the
# H3 note above). BSD awk only; no YAML parser, so the harness keeps running where the gate runs.
GATE_HDR="      - name: $STEPNAME"
PUB_HDR="      - name: Publish"
JOB_HDR="  release:"
gate_hdr_n="$(awk -v h="$GATE_HDR" '$0 == h { n++ } END { printf "%d", n + 0 }' "$YML")"
[ "$gate_hdr_n" = 1 ] \
  || { echo "release job structure: the gate step header occurs $gate_hdr_n times; with anything but exactly one, this harness cannot say which step the runner executes" >&2; exit 1; }
pub_hdr_n="$(awk -v h="$PUB_HDR" '$0 == h { n++ } END { printf "%d", n + 0 }' "$YML")"
[ "$pub_hdr_n" = 1 ] \
  || { echo "release job structure: the Publish step header occurs $pub_hdr_n times, expected 1" >&2; exit 1; }
gate_hdr_at="$(awk -v h="$GATE_HDR" '$0 == h { print NR; exit }' "$YML")"
pub_hdr_at="$(awk -v h="$PUB_HDR" '$0 == h { print NR; exit }' "$YML")"
job_hdr_at="$(awk -v h="$JOB_HDR" '$0 == h { print NR; exit }' "$YML")"
[ -n "$job_hdr_at" ] || { echo "release job structure: the 'release:' job key is absent from $YML" >&2; exit 1; }
job_end="$(awk -v s="$job_hdr_at" 'NR > s && /^  [^ ]/ { print NR; exit }' "$YML")"
[ -n "$job_end" ] || job_end=$(( $(wc -l < "$YML") + 1 ))
{ [ "$gate_hdr_at" -gt "$job_hdr_at" ] && [ "$pub_hdr_at" -gt "$gate_hdr_at" ] \
  && [ "$gate_hdr_at" -lt "$job_end" ]; } \
  || { echo "release job structure: the gate step (:$gate_hdr_at) is not ordered before Publish (:$pub_hdr_at) inside the release job (:$job_hdr_at..$job_end)" >&2; exit 1; }
# A step-level `if:` skips the step and `continue-on-error:` swallows its refusal; either one
# on the gate means the bytes this harness tests are not the bytes that decide the release. The
# gate step is also required to take no `env:` and declare no `shell:`: the body read here is
# executed as `bash gate.sh`, so a declared shell or an injected variable would change the
# execution contract this harness is certifying (4.3). Neither key exists today (measured:
# gate region is :195 header, :196 `run: |`, :197-371 body), so this refuses a regression
# rather than a legitimate shape.
gate_key="$(awk -v h="$GATE_HDR" '
  $0 == h { inr = 1; next }
  inr && /^      - / { exit }
  inr && /^        if:/                 { print "if"; exit }
  inr && /^        continue-on-error:/  { print "continue-on-error"; exit }
  inr && /^        env:/                { print "env"; exit }
  inr && /^        shell:/              { print "shell"; exit }
' "$YML")"
[ -z "$gate_key" ] \
  || { echo "release job structure: the gate step carries '$gate_key:', which can make the executed step differ from the certified one" >&2; exit 1; }
# Publish keeps its legitimate `env: GH_TOKEN`, so only the two skip/tolerate keys are refused
# there: a step-level `if: always()`-style condition on Publish is the other way to publish with
# a failing gate.
pub_key="$(awk -v h="$PUB_HDR" '
  $0 == h { inr = 1; next }
  inr && /^      - / { exit }
  inr && /^        if:/                { print "if"; exit }
  inr && /^        continue-on-error:/ { print "continue-on-error"; exit }
' "$YML")"
[ -z "$pub_key" ] \
  || { echo "release job structure: the Publish step carries '$pub_key:', which lets publishing run independently of the gate" >&2; exit 1; }
# Round 6, found after the r6-06 battery: the key-name test above only fires for names on a
# deny-list, and a repeated YAML mapping KEY is not on any list. `run: |` written twice under one
# step is valid YAML, a parser keeps the LAST value while this harness reads the FIRST block, so the
# certified program and the executed program are different code. Measured (row n-dup-run-key,
# /private/tmp/rs-235-logs/r6-06-after-battery.log): one 3-line insertion after the gate body left
# the script printing `release gate fixtures: PASS (17 runs, 0 bad)` with rc 0, and PyYAML reported
# the gate step's run value as the 78-byte dead block. The pin is therefore an allow-list on the
# step's key signature, so any second or other key must be named in this file to be added.
gate_sig="$(awk -v h="$GATE_HDR" '
  $0 == h { inr = 1; next }
  inr && /^      - / { exit }
  inr && /^        [A-Za-z][A-Za-z-]*:/ { sig = sig (sig == "" ? "" : " ") $1 }
  END { print sig }
' "$YML")"
[ "$gate_sig" = "run:" ] \
  || { echo "release job structure: the gate step's key signature is [$gate_sig], expected [run:] -- a second or other mapping key (repeated run:, if:, env:, shell:, timeout-minutes:) changes what Actions executes while this harness reads the first literal block" >&2; exit 1; }
pub_run_n="$(awk -v h="$PUB_HDR" '
  $0 == h { inr = 1; next }
  inr && /^      - / { exit }
  inr && /^        run:/ { n++ }
  END { printf "%d", n + 0 }
' "$YML")"
[ "$pub_run_n" -le 1 ] \
  || { echo "release job structure: the Publish step declares $pub_run_n 'run:' keys; a parser keeps the last, so the gate step is no longer the only code this comparison can attribute" >&2; exit 1; }
# The release job's condition (release.yml:173-179) is pinned whole-block, not evaluated: this
# harness does not implement GitHub's expression semantics and must not pretend to. The block is
# SOURCED from the file by folding its 6-space continuation lines (the same rule `>-` applies) and
# compared to the clause list below, so the list cannot drift away from the file silently. Both
# directions are needed: editing the workflow breaks the equality, editing the clause list breaks
# the equality the other way, and deleting a clause entirely trips the load-bearing test, which
# refuses a condition that no longer mentions the tag prefix, always() or !cancelled().
JOB_IF_PIN="\${{ always() && !cancelled() && startsWith(github.ref, 'refs/tags/v')"
JOB_IF_PIN="$JOB_IF_PIN && needs['macos-arm64'].result == 'success'"
JOB_IF_PIN="$JOB_IF_PIN && needs['macos-x86_64'].result == 'success'"
JOB_IF_PIN="$JOB_IF_PIN && needs['windows-core'].result == 'success'"
JOB_IF_PIN="$JOB_IF_PIN && (needs['windows-app'].result == 'success'"
JOB_IF_PIN="$JOB_IF_PIN || needs['windows-app'].result == 'skipped') }}"
job_if="$(awk -v s="$job_hdr_at" '
  NR > s && $0 == "    if: >-" { fold = 1; next }
  fold && /^      [^ ]/ { sub(/^[ \t]+/, "", $0); buf = (buf == "" ? $0 : buf " " $0); next }
  fold { exit }
  END { print buf }
' "$YML")"
[ "$job_if" = "$JOB_IF_PIN" ] \
  || { echo "release job structure: the release job's folded 'if: >-' condition is not the pinned condition (read: ${job_if:-<none>})" >&2; exit 1; }
awk -v hay="$JOB_IF_PIN" 'BEGIN {
  exit (index(hay, "always()") && index(hay, "!cancelled()") && index(hay, "startsWith(github.ref,")) ? 0 : 1
}' \
  || { echo "release job structure: the pinned condition no longer carries the tag-prefix and cancellation guards it exists to enforce" >&2; exit 1; }
# Round 7 (R7-1, R7-2, R7-4, R7-5): the pins above read CANONICAL TEXT, and a deny-list cannot be
# complete because the YAML spelling space is open. Measured by the PM at 20695fe in
# /private/tmp/rs-242-pm/logs/r7-matrix.tsv -- 11 rows, every one of them harness_rc 0, ok 17,
# BAD 0, ci.yml literal PRESENT, 0 stderr bytes -- the following all bypassed this harness while a
# conforming parser still saw the attack: `        "if": false`, `        'if': false`,
# `        if : false`, `        ? if` + `        : false`, `        <<: { if: false }`,
# `        "continue-on-error": true` on the gate step; `        "if": always()` on Publish;
# `    if: always()` (plain and quoted) as a SECOND job-level if:, which overrides the folded
# condition the JOB_IF_PIN above reads; and `        "if": false` on the version-assert step.
# The census below therefore inverts the rule (allow-list, fail-closed by construction): it walks
# the release job's own lines, normalises every key it can resolve (quotes stripped, whitespace
# around the colon stripped, so the double-quoted, single-quoted and "name :" spellings all fold to
# the key `if`), and accepts a step
# or the job ONLY when the normalised key multiset equals the pinned allow-list for that position.
# Anything outside the allow-list is NAMED in the refusal. Any shape this scanner cannot resolve --
# a merge key `<<`, an explicit `? key` / `: value` pair, an unterminated or colonless quoted key, a
# multi-word plain key, a tab in the indentation, an unexpected indentation column -- is itself a
# refusal, so an unresolvable spelling can never certify a step it was not written to read.
# R7-4 extends the scope from two steps to ALL FIVE: the release job is censused step by step, in
# order, with a pinned name, a pinned key set, and the literal value of every key that carries the
# behaviour (checkout's `uses:`, the version assert's `run:`, download's `with:` children, the gate's
# block indicator, Publish's `env:` children). R7-2 adds the duplicate-`if:` refusal and the folded
# value comparison, and R7-5 pins the job's own key set, `name:`, `needs:`, `runs-on:` and the
# `permissions:` sub-key census, so a fourth job-level spelling of `if:` or an added
# `permissions: {"actions": write}` is named rather than executed.
JOB_KEYS_PIN="if name needs permissions runs-on steps timeout-minutes"
JOB_NAME_PIN="Publish GitHub Release"
JOB_NEEDS_PIN="[macos-arm64, macos-x86_64, windows-core, windows-app]"
JOB_RUNSON_PIN="ubuntu-24.04"
JOB_TIMEOUT_PIN="20"
JOB_PERM_PIN="contents=write"
STEP_COUNT_PIN="5"
S1_KEYS="uses"
S1_NAME=""
S1_USES="actions/checkout@v7"
S2_KEYS="name run"
S2_NAME="Assert the tag matches the version sources"
S2_RUN='./Tools/check-versions.sh "${GITHUB_REF_NAME#v}"'
S3_KEYS="name uses with"
S3_NAME="Download artifacts"
S3_USES="actions/download-artifact@v8"
S3_WITH="merge-multiple=true path=artifacts"
S4_KEYS="name run"
S4_NAME="$STEPNAME"
S4_RUN="BLOCK:|"
S5_KEYS="env name run"
S5_NAME="Publish"
S5_RUN="BLOCK:|"
S5_ENV="GH_TOKEN=\${{ github.token }}"
struct_out="$(awk -v s="$job_hdr_at" -v e="$job_end" \
  -v jk_pin="$JOB_KEYS_PIN" -v jn_pin="$JOB_NAME_PIN" -v needs_pin="$JOB_NEEDS_PIN" \
  -v runson_pin="$JOB_RUNSON_PIN" -v tmo_pin="$JOB_TIMEOUT_PIN" -v perm_pin="$JOB_PERM_PIN" \
  -v if_pin="$JOB_IF_PIN" -v npin="$STEP_COUNT_PIN" \
  -v k1="$S1_KEYS" -v k2="$S2_KEYS" -v k3="$S3_KEYS" -v k4="$S4_KEYS" -v k5="$S5_KEYS" \
  -v n1="$S1_NAME" -v n2="$S2_NAME" -v n3="$S3_NAME" -v n4="$S4_NAME" -v n5="$S5_NAME" \
  -v u1="$S1_USES" -v u3="$S3_USES" -v r2="$S2_RUN" -v w3="$S3_WITH" \
  -v r4="$S4_RUN" -v r5="$S5_RUN" -v e5="$S5_ENV" '
function Q(t) { return "\047" t "\047" }
function err(m) { printf "ERR\t%s\n", m; bad = 1 }
function ind(t,  n) { n = match(t, /[^ \t]/); return n - 1 }
function lstrip(t) { sub(/^[ \t]+/, "", t); return t }
function rstrip(t) { sub(/[ \t]+$/, "", t); return t }
function sortsp(t,  n, a, i, j, c, o) {
  n = split(t, a, " ")
  for (i = 2; i <= n; i++) { c = a[i]; for (j = i - 1; j >= 1 && a[j] > c; j--) a[j + 1] = a[j]; a[j + 1] = c }
  o = ""
  for (i = 1; i <= n; i++) if (a[i] != "") o = o (o == "" ? "" : " ") a[i]
  return o
}
# cmpkeys: multiset equality between what the file says and what this harness certifies.
function cmpkeys(obs, pin, lab,  i, j, n, m, a, b, oc, pc, uni, us, un, k, ex, la) {
  n = split(obs, a, " "); m = split(pin, b, " ")
  for (i = 1; i <= n; i++) if (a[i] != "") oc[a[i]] = oc[a[i]] + 1
  for (i = 1; i <= m; i++) if (b[i] != "") pc[b[i]] = pc[b[i]] + 1
  un = 0
  for (i = 1; i <= n; i++) if (a[i] != "" && !(a[i] in uni)) { uni[a[i]] = 1; us[++un] = a[i] }
  for (i = 1; i <= m; i++) if (b[i] != "" && !(b[i] in uni)) { uni[b[i]] = 1; us[++un] = b[i] }
  ex = ""; la = ""
  for (i = 1; i <= un; i++) {
    k = us[i]
    if (oc[k] + 0 > pc[k] + 0) ex = ex (ex == "" ? "" : ", ") Q(k) " appears " (oc[k] + 0) " times"
    else if (oc[k] + 0 < pc[k] + 0) la = la (la == "" ? "" : ", ") Q(k)
  }
  if (ex != "" || la != "") {
    err(lab " key census is [" sortsp(obs) "], the pinned allow-list is [" sortsp(pin) "] -- not covered: " (ex == "" ? "none" : ex) (la == "" ? "" : ", absent: " la) " (YAML binds the LAST duplicate mapping key, so a key outside the allow-list can override the one this harness reads)")
    return 1
  }
  return 0
}
# parse: normalise one mapping line into KEY / VAL / ISBLOCK. Returns 1 when the shape is not
# resolvable by this census; the refusal has then already been recorded.
function parse(t, ln,  c, q, cl, after, ci) {
  KEY = ""; VAL = ""; ISBLOCK = 0
  if (substr(t, 1, 2) == "? " || t == "?") {
    KEY = lstrip(rstrip(stripq(lstrip(substr(t, 3)))))
    err("release.yml:" ln " uses an explicit key mapping (" Q(KEY ? KEY : t) "), which this census does not resolve -- an explicit key is a legal spelling of any step key")
    return 1
  }
  if (substr(t, 1, 2) == ": " || t == ":") {
    err("release.yml:" ln " is an explicit value entry with no key, which only means something paired with an explicit key")
    return 1
  }
  if (t ~ /^<<([ \t]*:|$)/) {
    err("release.yml:" ln " is a merge key (<<:), which pulls keys in from somewhere else -- the census cannot say which step keys the runner ends up with")
    return 1
  }
  c = substr(t, 1, 1)
  if (c == "\"" || c == "\047") {
    q = c; after = substr(t, 2); cl = index(after, q)
    if (cl == 0) { err("release.yml:" ln " has an unterminated quoted key starting " c); return 1 }
    KEY = lstrip(rstrip(substr(after, 1, cl - 1)))
    after = lstrip(substr(after, cl + 1))
    if (substr(after, 1, 1) != ":") { err("release.yml:" ln " has a quoted key " Q(KEY) " not followed by a colon"); return 1 }
    if (KEY == "") { err("release.yml:" ln " has an empty quoted key"); return 1 }
    VAL = lstrip(rstrip(substr(after, 2)))
    return 0
  }
  ci = index(t, ":")
  if (ci == 0) { err("release.yml:" ln " is a bare scalar (" Q(lstrip(t)) ") where a mapping key was expected"); return 1 }
  KEY = rstrip(substr(t, 1, ci - 1))
  VAL = lstrip(rstrip(substr(t, ci + 1)))
  if (KEY == "") { err("release.yml:" ln " begins with a colon"); return 1 }
  if (KEY ~ /[ \t]/) { err("release.yml:" ln " has a multi-word plain key " Q(KEY)); return 1 }
  return 0
}
function stripq(t,  c) {
  c = substr(t, 1, 1)
  if (length(t) >= 2 && (c == "\"" || c == "\047") && substr(t, length(t), 1) == c) return substr(t, 2, length(t) - 2)
  return t
}
function isblockind(v) { return (v ~ /^[|>]([-+]?[0-9]*)$/) }  # R18-I: one bracket class on purpose. The shipped form escaped the angle bracket outside a class (/^\>(...)$/) and `\>` there is engine-defined: a literal `>` in one-true-awk (macOS), a zero-width end-of-word assertion in gawk, where `/^\>/` can never match. That made this census silently scalar-only on the Linux runner while passing on macOS, so the fold at :1237 and the BLOCK: classifications at :1267/:1274 depended on which awk read the file. Characters inside a bracket expression are literal in every dialect, so `|` and `>` now mean the same thing on both engines.
{ L[NR] = $0 }
END {
  bad = 0; step = 0; r = s + 1
  while (r < e) {
    t = L[r]
    if (t ~ /^[ \t]*$/ || t ~ /^[ \t]*#/) { r++; continue }
    if (t ~ /^[ ]*\t/) { err("release.yml:" r " indents with a tab, which YAML does not allow in indentation"); r++; continue }
    i = ind(t); body = substr(t, i + 1)
    if (i == 4) {
      if (parse(body, r)) { r++; continue }
      jk = jk " " KEY
      if (KEY == "if") nif++
      if (isblockind(VAL)) {
        jval[KEY] = "BLOCK:" VAL
        if (KEY == "if") {
          fb = ""; r++
          while (r < e && L[r] !~ /^[ \t]*$/ && ind(L[r]) > 4) { fb = fb (fb == "" ? "" : " ") lstrip(L[r]); r++ }
          jval["if-folded"] = fb
        } else { r++; while (r < e && (L[r] ~ /^[ \t]*$/ || ind(L[r]) > 4)) r++ }
        continue
      }
      if (VAL == "") {
        if (KEY == "steps") { r++; continue }
        pkey = KEY
        kid = ""; r++
        while (r < e && L[r] !~ /^[ \t]*$/ && L[r] !~ /^[ \t]*#/ && ind(L[r]) > 4) {
          if (ind(L[r]) != 6) { err("release.yml:" r " nests column " ind(L[r]) " under the job-level key " Q(pkey) ", which this census does not resolve"); r++; continue }
          if (parse(lstrip(L[r]), r)) { r++; continue }
          if (VAL == "") { err("release.yml:" r " nests a further block under the job-level key " Q(pkey) ", which this census does not resolve"); r++; continue }
          kid = kid " " KEY "=" VAL; r++
        }
        jsub[pkey] = kid
        continue
      }
      jval[KEY] = VAL; r++; continue
    }
    if (i == 6) {
      if (substr(body, 1, 2) != "- ") { err("release.yml:" r " is a 6-space job child (" Q(lstrip(body)) ") that is not a step entry"); r++; continue }
      step++
      if (parse(lstrip(substr(body, 3)), r)) { r++; continue }
      sk[step] = sk[step] " " KEY
      sv[step, KEY] = VAL
      if (isblockind(VAL)) { sv[step, KEY] = "BLOCK:" VAL; r++; while (r < e && (L[r] ~ /^[ \t]*$/ || ind(L[r]) > 6)) r++; continue }
      r++; continue
    }
    if (i == 8) {
      if (step == 0) { err("release.yml:" r " carries a step key before any step header"); r++; continue }
      if (parse(body, r)) { r++; continue }
      sk[step] = sk[step] " " KEY
      if (isblockind(VAL)) {
        sv[step, KEY] = "BLOCK:" VAL
        r++
        while (r < e && (L[r] ~ /^[ \t]*$/ || ind(L[r]) > 8)) r++
        continue
      }
      if (VAL == "") {
        pkey = KEY
        kid = ""; r++
        while (r < e && L[r] !~ /^[ \t]*$/ && L[r] !~ /^[ \t]*#/ && ind(L[r]) > 8) {
          if (ind(L[r]) != 10) { err("release.yml:" r " nests column " ind(L[r]) " under the step key " Q(pkey) ", which this census does not resolve"); r++; continue }
          if (parse(lstrip(L[r]), r)) { r++; continue }
          if (VAL == "") { err("release.yml:" r " nests a further block under the step key " Q(pkey) ", which this census does not resolve"); r++; continue }
          kid = kid " " KEY "=" VAL; r++
        }
        ssv[step, pkey] = kid
        continue
      }
      sv[step, KEY] = VAL; r++; continue
    }
    err("release.yml:" r " sits at column " i " inside the release job, which is not a job key (4), a step header (6) or a step key (8)"); r++
  }
  if (step + 0 != npin + 0) { err("release job structure: the release job has " step " steps, the pinned census has " npin); bad = 1 }
  if (cmpkeys(jk, jk_pin, "release job structure: the release job")) bad = 1
  if (nif + 0 != 1) {
    err("release job structure: the release job carries " nif " if: keys; YAML keeps the last, so the pinned six-clause condition is not the condition the runner evaluates")
    bad = 1
  }
  if (jval["if-folded"] != if_pin) { err("release job structure: the normalised if: value of the release job is [" (jval["if-folded"] == "" ? "<none>" : jval["if-folded"]) "], not the pinned condition"); bad = 1 }
  if (jval["name"] != jn_pin) { err("release job structure: the name: of the release job is [" jval["name"] "], expected [" jn_pin "]"); bad = 1 }
  if (jval["needs"] != needs_pin) { err("release job structure: the needs: of the release job is [" jval["needs"] "], expected [" needs_pin "]"); bad = 1 }
  if (jval["runs-on"] != runson_pin) { err("release job structure: the runs-on: of the release job is [" jval["runs-on"] "], expected [" runson_pin "]"); bad = 1 }
  if (jval["timeout-minutes"] != tmo_pin) { err("release job structure: the timeout-minutes: of the release job is [" jval["timeout-minutes"] "], expected [" tmo_pin "]"); bad = 1 }
  if (sortsp(jsub["permissions"]) != sortsp(perm_pin)) { err("release job structure: the permissions: census of the release job is [" sortsp(jsub["permissions"]) "], expected [" sortsp(perm_pin) "]"); bad = 1 }
  kp[1] = k1; kp[2] = k2; kp[3] = k3; kp[4] = k4; kp[5] = k5
  nm[1] = n1; nm[2] = n2; nm[3] = n3; nm[4] = n4; nm[5] = n5
  for (x = 1; x <= npin; x++) {
    lab = "release job structure: step " x
    if (cmpkeys(sk[x], kp[x], lab)) { bad = 1; continue }
    if (sv[x, "name"] != nm[x]) { err(lab " is named [" sv[x, "name"] "], expected [" nm[x] "] -- the census pins the step names in order"); bad = 1 }
  }
  if (sv[1, "uses"] != u1) { err("release job structure: step 1 uses [" sv[1, "uses"] "], expected [" u1 "]"); bad = 1 }
  if (sv[2, "run"] != r2) { err("release job structure: the version assert runs [" sv[2, "run"] "], expected [" r2 "] -- skipping or replacing it publishes under an unverified tag"); bad = 1 }
  if (sv[3, "uses"] != u3) { err("release job structure: step 3 uses [" sv[3, "uses"] "], expected [" u3 "]"); bad = 1 }
  if (sortsp(ssv[3, "with"]) != sortsp(w3)) { err("release job structure: the with: census of the download step is [" sortsp(ssv[3, "with"]) "], expected [" sortsp(w3) "]"); bad = 1 }
  if (sv[4, "run"] != r4) { err("release job structure: the run: block header of the gate step is [" sv[4, "run"] "], expected [" r4 "]"); bad = 1 }
  if (sv[5, "run"] != r5) { err("release job structure: the run: block header of the Publish step is [" sv[5, "run"] "], expected [" r5 "]"); bad = 1 }
  if (sortsp(ssv[5, "env"]) != sortsp(e5)) { err("release job structure: the env: census of the Publish step is [" sortsp(ssv[5, "env"]) "], expected [" sortsp(e5) "]"); bad = 1 }
  if (bad) { printf "STATUS\tbad\n"; exit }
  printf "STATUS\tok\n"
}' "$YML")"
[ -n "$struct_out" ] \
  || { echo "release job structure: the structural census produced no verdict for $YML (awk failed), so nothing about the release job is certified" >&2; exit 1; }
if [ "$(printf '%s\n' "$struct_out" | awk -F'\t' '$1 == "STATUS" { print $2 }')" != "ok" ]; then
  printf '%s\n' "$struct_out" | awk -F'\t' '$1 == "ERR" { sub(/^ERR\t/, ""); print }' >&2
  exit 1
fi
# --- end job-structure pins ---
# --- whole-workflow census (SEC-HYGIENE round 8, R8-2 and R8-5) ---------------------------------
# Round 7's census above is scoped to jobs.release: it walks that one job block and refuses when
# THAT job's keys, steps or job-level condition drift. Everything else in the file was invisible
# to it. The PM re-ran every member claim on the certified head c286c4d with its own instruments
# (ledger section 25.91, drivers under /private/tmp/rs-245-pm) and measured sixteen workflow edits
# that left the harness green with the frozen PASS literal printed: a second tag pattern (c-tags)
# a workflow permissions widening (c-perm), a workflow-level env block (c-env-inject), a defaults
# block (c-defaults-arch64, c-defaults-python), continue-on-error on a gate-consumer job
# (c-conterr-wincore), a rewritten windows-app condition (c-if-true-windows-app), a second job that
# publishes (m2-insert-job, m2-append-job), an upload glob widened past the allow-list
# (c-glob-widen) and a no-op build step (c-build-noop).
# The census below reads the WHOLE file in two passes. A flat content pass over every non-comment
# line sees inside the run blocks, where the publish command, the build command, the continue-on-
# error switch and the allow-list function live; a structural pass over the mapping levels owns the
# top-level key set, the trigger set, both permissions blocks, every job's key set, every env map,
# the upload steps with their name and path, and which jobs declare a job-level condition and with
# what value. Each observed set is compared as TEXT against a pinned sorted list by wset(), each
# count by wcnt(), so a mangled or absent value falls into a named refusal instead of into an
# arithmetic test that dies and takes the FALSE branch and prints PASS -- the lesson round 6
# recorded beside the header read-back. Every comparison is one pinned row in the census above, so
# deleting a check is a named refusal and not a quieter gate.
# Honest limits, stated here and repeated in Docs/CI_GATES.md: these are pins over the CURRENT
# file, so they are change-detectors for CI semantics and not proof of runner behaviour. What
# Actions actually does with an injected defaults or env block is NOT VERIFIED on this host and
# cannot be, because there is no runner here; what this census buys is only that such an edit stops
# being silent. It also cannot stop a coordinated edit that rewrites both a check and its pinned
# value; that is the residual class R8-7 records, and it needs a witness outside this file.
WF_TOPS_PIN="concurrency jobs name on permissions"
WF_TRIG_PIN="push workflow_dispatch"
WF_CONC_PIN="cancel-in-progress group"
WF_PUSHK_PIN="tags"
WF_TAGS_PIN="v*"
WF_PERM_PIN="contents=read"
WF_JOBS_PIN="macos-arm64 macos-x86_64 release windows-app windows-core"
WF_JOBKEYS_PIN="macos-arm64.name macos-arm64.runs-on macos-arm64.steps macos-arm64.timeout-minutes macos-x86_64.env macos-x86_64.name macos-x86_64.runs-on macos-x86_64.steps macos-x86_64.timeout-minutes release.if release.name release.needs release.permissions release.runs-on release.steps release.timeout-minutes windows-app.env windows-app.if windows-app.name windows-app.runs-on windows-app.steps windows-app.timeout-minutes windows-core.name windows-core.runs-on windows-core.steps windows-core.timeout-minutes"
WF_JOBENV_PIN="macos-x86_64.RETOUCH_SKIP_WORKER windows-app.RETOUCH_SKIP_WORKER"
WF_JOBPERM_PIN="release.contents=write"
WF_IFJOBS_PIN="release windows-app"
WF_WINAPP_IF_PIN="\${{ vars.WINDOWS_APP_READY == 'true' }}"
WF_UPSTEPS_PIN="4"
WF_ARTNAME_PIN="macos-arm64 macos-x86_64 windows-app-publish windows-x64"
WF_UPPATH_PIN="RetouchStudio-*-arm64.dmg RetouchStudio-*-arm64.dmg.sha256 RetouchStudio-*-x86_64.dmg RetouchStudio-*-x86_64.dmg.sha256 build/windows/app/** build/windows/dist/*.msi build/windows/dist/*.msi.sha256 build/windows/dist/*.zip build/windows/dist/*.zip.sha256"
WF_STEPENV_PIN="macos-arm64-s4.RETOUCH_ARCH macos-x86_64-s2.RETOUCH_ARCH release-s5.GH_TOKEN windows-core-s4.CC windows-core-s4.PYTHON"
WF_PUBJOB_PIN="release"
WF_PUBN_PIN="1"
WF_COE_PIN="0"
WF_BUILD_PIN="2"
WF_DEF_PIN="0"
WF_MANI_PIN="RetouchStudio-*-arm64.dmg.sha256 RetouchStudio-*-windows-x64.msi.sha256 RetouchStudio-*-windows-x64.zip.sha256 RetouchStudio-*-x86_64.dmg.sha256"
WF_MANISH_PIN="case=1 close=1 esac=1 return0=1 return1=1"
wf_out="$(awk \
  -v tops_pin="$WF_TOPS_PIN" \
  -v trig_pin="$WF_TRIG_PIN" \
  -v conc_pin="$WF_CONC_PIN" \
  -v pushk_pin="$WF_PUSHK_PIN" \
  -v tags_pin="$WF_TAGS_PIN" \
  -v perm_pin="$WF_PERM_PIN" \
  -v jobs_pin="$WF_JOBS_PIN" \
  -v jkeys_pin="$WF_JOBKEYS_PIN" \
  -v jobenv_pin="$WF_JOBENV_PIN" \
  -v jobperm_pin="$WF_JOBPERM_PIN" \
  -v ifjobs_pin="$WF_IFJOBS_PIN" \
  -v wai_pin="$WF_WINAPP_IF_PIN" \
  -v upsteps_pin="$WF_UPSTEPS_PIN" \
  -v artname_pin="$WF_ARTNAME_PIN" \
  -v upath_pin="$WF_UPPATH_PIN" \
  -v stepenv_pin="$WF_STEPENV_PIN" \
  -v pubjob_pin="$WF_PUBJOB_PIN" \
  -v pubn_pin="$WF_PUBN_PIN" \
  -v coe_pin="$WF_COE_PIN" \
  -v build_pin="$WF_BUILD_PIN" \
  -v def_pin="$WF_DEF_PIN" \
  -v mani_pin="$WF_MANI_PIN" \
  -v manish_pin="$WF_MANISH_PIN" '
    function werr(m) { printf "ERR\trelease.yml workflow census: %s\n", m; bad = 1 }
    function wq(t) { return "\047" t "\047" }
    function wind(t,  n) { n = match(t, /[^ \t]/); return n - 1 }
    function wlstrip(t) { sub(/^[ \t]+/, "", t); return t }
    function wrstrip(t) { sub(/[ \t]+$/, "", t); return t }
    function wsort(t,  n, a, i, j, c, o) {
      n = split(t, a, " ")
      for (i = 2; i <= n; i++) { c = a[i]; for (j = i - 1; j >= 1 && a[j] > c; j--) a[j + 1] = a[j]; a[j + 1] = c }
      o = ""
      for (i = 1; i <= n; i++) if (a[i] != "") o = o (o == "" ? "" : " ") a[i]
      return o
    }
    function wunq(v) { return (v == "|" || v == ">" || v ~ /^\|[-+]?[0-9]*$/ || v ~ /^>[-+]?[0-9]*$/) }
    function wpin(t, ln,  c, q, after, cl, ci) {
      KEY = ""; VAL = ""
      if (t == "?" || substr(t, 1, 2) == "? ") { werr("L" ln " explicit key mapping is not resolvable by this census"); return 1 }
      if (t == ":" || substr(t, 1, 2) == ": ") { werr("L" ln " explicit value entry with no key"); return 1 }
      if (t ~ /^<<([ \t]*:|$)/) { werr("L" ln " merge key pulls keys in from somewhere else"); return 1 }
      c = substr(t, 1, 1)
      if (c == "\"" || c == "\047") {
        q = c; after = substr(t, 2); cl = index(after, q)
        if (cl == 0) { werr("L" ln " unterminated quoted key"); return 1 }
        KEY = wrstrip(wlstrip(substr(after, 1, cl - 1)))
        after = wlstrip(substr(after, cl + 1))
        if (substr(after, 1, 1) != ":") { werr("L" ln " quoted key not followed by a colon"); return 1 }
        if (KEY == "") { werr("L" ln " empty quoted key"); return 1 }
        VAL = wrstrip(wlstrip(substr(after, 2)))
        return 0
      }
      ci = index(t, ":")
      if (ci == 0) { werr("L" ln " bare scalar where a mapping key was expected"); return 1 }
      KEY = wrstrip(substr(t, 1, ci - 1))
      VAL = wrstrip(wlstrip(substr(t, ci + 1)))
      if (KEY == "") { werr("L" ln " begins with a colon"); return 1 }
      if (KEY ~ /[ \t]/) { werr("L" ln " multi-word plain key [" KEY "]"); return 1 }
      return 0
    }
    function wflow(v,  n, a, i, k) {
      gsub(/\[/, " ", v); gsub(/\]/, " ", v)
      n = split(v, a, ",")
      for (i = 1; i <= n; i++) { k = wrstrip(wlstrip(a[i])); gsub(/\047/, "", k); gsub(/"/, "", k); if (k != "") tagsv = tagsv " " k }
    }
    function wseq(t,  k) { k = wrstrip(wlstrip(t)); if (substr(k, 1, 1) == "-") { k = wrstrip(wlstrip(substr(k, 2))) }; gsub(/\047/, "", k); gsub(/"/, "", k); if (k != "") tagsv = tagsv " " k }
    function whas(x, lst) { return index(" " wsort(lst) " ", " " x " ") > 0 }
    function wset(obs, pin, lab,  os, ps, no, np, i, j, a, b, ca, cb, ex, la) {
      os = wsort(obs); ps = wsort(pin)
      no = split(os, A, " "); np = split(ps, B, " ")
      i = 1; j = 1; ex = ""; la = ""
      while (i <= no || j <= np) {
        a = (i <= no ? A[i] : ""); b = (j <= np ? B[j] : "")
        if (a != "" && a == b) {
          ca = 1; while (i < no && A[i + 1] == a) { i++; ca++ }
          cb = 1; while (j < np && B[j + 1] == b) { j++; cb++ }
          if (ca != cb) ex = ex (ex == "" ? "" : ", ") wq(a) " appears " ca " time(s) against " cb
          i++; j++; continue
        }
        if (a != "" && (b == "" || a < b)) { ex = ex (ex == "" ? "" : ", ") wq(a); i++; continue }
        if (b != "") { la = la (la == "" ? "" : ", ") wq(b); j++; continue }
      }
      if (ex != "" || la != "") { werr(lab " does not match the pinned shape: unexpected [" ex "], missing [" la "] (observed " no " item(s), pinned " np ")"); return 1 }
      return 0
    }
    function wcnt(got, pin, lab,  g) { g = got ""; if (g != pin) { werr(lab " is [" g "] but the pinned value is [" pin "]"); return 1 } return 0 }
    { L[NR] = $0 }
  END {
    bad = 0
    # ---- pass 1: content scan over every non-comment line, with job attribution ----
    ptop = ""; pjob = ""; mreg = 0
    for (q = 1; q <= NR; q++) {
      t = L[q]
      if (t ~ /^[A-Za-z_][A-Za-z0-9_-]*:/) { ptop = t; sub(/:.*/, "", ptop); pjob = "" }
      else if (ptop == "jobs" && t ~ /^  [A-Za-z_][A-Za-z0-9_.-]*:/) { pjob = wlstrip(t); sub(/:.*/, "", pjob) }
      if (t ~ /^[ \t]*$/ || t ~ /^[ \t]*#/) continue
      if (index(t, "gh release create")) { pubn++; pubjobs = pubjobs " " (pjob == "" ? "L" q "-with-no-job" : pjob) }
      if (index(t, "continue-on-error")) { coen++; coelines = coelines " L" q }
      if (index(t, "./build.sh release")) buildn++
      # A plain `defaults` key is what an injected shell or working-directory block looks like in a
      # workflow that currently has none. A quoted spelling of that key is not caught here but is
      # caught by the jobs.* second-level key multiset below, which lists every job key this workflow
      # has and names any addition; the no raw apostrophe rule for this program is why the class is
      # not spelled out in the pattern.
      if (t ~ /defaults[ \t]*:/) defn++
      if (index(t, "is_uploaded_manifest() {")) { if (mreg) werr("a second allow-list function opens at L" q); mreg = 1; continue }
      if (mreg) {
        x = wlstrip(t)
        if (x == "}") { mreg = 0; mclo++; continue }
        if (x ~ /^case[ \t]/) { mcase++; continue }
        if (x == "esac") { mesac++; continue }
        if (x == "return 1") { mr1++; continue }
        if (x ~ / \| \\$/) { g = wrstrip(x); sub(/ \| \\$/, "", g); gpat = gpat " " wrstrip(g); continue }
        if (x ~ /\) return 0 ;;$/) { g = wrstrip(x); sub(/\) return 0 ;;$/, "", g); gpat = gpat " " wrstrip(g); mr0++; continue }
        werr("L" q " sits inside the is_uploaded_manifest body but is not an allow-list arm: [" x "]")
        mreg = 0
        continue
      }
    }
    if (mreg) werr("the is_uploaded_manifest body opened and never closed, so the allow-list cannot be read")
    mshape = "case=" mcase + 0 " close=" mclo + 0 " esac=" mesac + 0 " return0=" mr0 + 0 " return1=" mr1 + 0
    # ---- pass 2: structural walk of the mapping levels this workflow uses ----
    r = 1; k0 = ""; k2 = ""; k4 = ""; k6 = ""; k8 = ""; stepno = 0
    while (r <= NR) {
      t = L[r]
      if (t ~ /^[ \t]*$/ || t ~ /^[ \t]*#/) { r++; continue }
      if (t ~ /^[ ]*\t/) { werr("L" r " indents with a tab"); r++; continue }
      i = wind(t)
      if (i % 2 == 1 || i > 10) { werr("L" r " sits at column " i " (odd, or deeper than a with:/env: child)"); r++; continue }
      body = wlstrip(substr(t, i + 1))
      if (i == 0) {
        if (wpin(body, r)) { r++; continue }
        k0 = KEY; k2 = k4 = k6 = k8 = ""; stepno = 0; tops = tops " " KEY
        if (VAL == "") { r++; continue }
        if (wunq(VAL)) { r++; while (r <= NR && (L[r] ~ /^[ \t]*$/ || wind(L[r]) > 0)) r++; continue }
        r++; continue
      }
      if (i == 2) {
        if (k0 == "") { werr("L" r " nests column 2 with no top-level key"); r++; continue }
        if (wpin(body, r)) { r++; continue }
        k2 = KEY; k4 = k6 = k8 = ""; stepno = 0
        if (k0 == "permissions") wfperm = wfperm " " KEY "=" VAL
        else if (k0 == "on") { if (KEY == "push" || KEY == "workflow_dispatch") trig = trig " " KEY; else werr("trigger key [" KEY "] at L" r " is not in the pinned trigger census") }
        else if (k0 == "jobs") { curjob = KEY; jobn = jobn " " KEY }
        else if (k0 == "concurrency") ckey = ckey " " KEY
        else werr("L" r " nests column 2 under top-level key [" k0 "]")
        if (VAL == "") { r++; continue }
        if (wunq(VAL)) { r++; while (r <= NR && (L[r] ~ /^[ \t]*$/ || wind(L[r]) > 2)) r++; continue }
        r++; continue
      }
      if (i == 4) {
        if (k2 == "") { werr("L" r " nests column 4 with no workflow child"); r++; continue }
        if (wpin(body, r)) { r++; continue }
        k4 = KEY; k6 = k8 = ""; stepno = 0
        if (k0 == "on" && k2 == "push") {
          pushk = pushk " " KEY
          if (KEY == "tags") { if (VAL != "") wflow(VAL) }
          else werr("on.push key [" KEY "] at L" r " is not in the pinned allow-list")
        } else if (k0 == "jobs") {
          if (curjob == "") { werr("L" r " nests under jobs with no job selected"); r++; continue }
          jk = jk " " curjob "." KEY
          if (KEY == "if") { jifn[curjob]++; jifv[curjob] = (jifn[curjob] > 1 ? "<multi>" : VAL) }
        } else werr("L" r " nests column 4 under top-level key [" k0 "]")
        if (VAL == "") { r++; continue }
        if (wunq(VAL)) { r++; while (r <= NR && (L[r] ~ /^[ \t]*$/ || wind(L[r]) > 4)) r++; continue }
        r++; continue
      }
      if (i == 6) {
        if (k0 == "jobs" && k4 == "steps") {
          if (body !~ /^-([ \t]|$)/) { werr("L" r " is column 6 under steps but is not a step entry"); r++; continue }
          stepno++; k6 = "STEP"; k8 = ""
          inner = wrstrip(wlstrip(substr(body, 2)))
          if (inner == "") { r++; continue }
          if (wpin(inner, r)) { r++; continue }
          sk[curjob, stepno] = KEY; if (KEY == "uses") su[curjob, stepno] = VAL
          sidx[++ns] = curjob " " stepno
          if (wunq(VAL)) { r++; while (r <= NR && (L[r] ~ /^[ \t]*$/ || wind(L[r]) > 6)) r++; continue }
          r++; continue
        }
        if (k0 == "jobs" && (k4 == "env" || k4 == "permissions")) {
          if (wpin(body, r)) { r++; continue }
          if (k4 == "env") jobenv = jobenv " " curjob "." KEY
          else jobperm = jobperm " " curjob "." KEY "=" VAL
          if (wunq(VAL)) { r++; while (r <= NR && (L[r] ~ /^[ \t]*$/ || wind(L[r]) > 6)) r++; continue }
          r++; continue
        }
        if (k0 == "on" && k2 == "push" && k4 == "tags") { wseq(body); r++; continue }
        werr("L" r " nests column 6 under [" k0 "." k2 "." k4 "], which this census does not resolve"); r++
        continue
      }
      if (i == 8) {
        if (k6 != "STEP" || stepno == 0) { werr("L" r " carries a step key outside a step entry"); r++; continue }
        if (wpin(body, r)) { r++; continue }
        k8 = KEY
        sk[curjob, stepno] = sk[curjob, stepno] " " KEY
        if (KEY == "uses") su[curjob, stepno] = VAL
        if (VAL == "") { r++; continue }
        if (wunq(VAL)) { r++; while (r <= NR && (L[r] ~ /^[ \t]*$/ || wind(L[r]) > 8)) r++; continue }
        r++; continue
      }
      if (i == 10) {
        if (k8 != "with" && k8 != "env") { werr("L" r " nests column 10 under step key [" k8 "], not with: or env:"); r++; continue }
        if (wpin(body, r)) { r++; continue }
        if (k8 == "env") stepenv = stepenv " " curjob "-s" stepno "." KEY
        wkids[curjob, stepno] = wkids[curjob, stepno] " " k8 "." KEY
        if (k8 == "with" && KEY == "name") namev[curjob, stepno] = wrstrip(wlstrip(VAL))
        if (k8 == "with" && KEY == "path") {
          if (VAL == "") { werr("L" r " with:path has no value"); r++; continue }
          if (wunq(VAL)) {
            r++
            while (r <= NR && (L[r] ~ /^[ \t]*$/ || wind(L[r]) > 10)) {
              if (L[r] !~ /^[ \t]*$/ && L[r] !~ /^[ \t]*#/) pathv[curjob, stepno] = pathv[curjob, stepno] " " wrstrip(wlstrip(L[r]))
              r++
            }
            continue
          }
          pathv[curjob, stepno] = pathv[curjob, stepno] " " VAL
          r++; continue
        }
        if (wunq(VAL)) { r++; while (r <= NR && (L[r] ~ /^[ \t]*$/ || wind(L[r]) > 10)) r++; continue }
        r++; continue
      }
    }
    for (q = 1; q <= ns; q++) {
      split(sidx[q], sp, " ")
      if (index(su[sp[1], sp[2]], "actions/upload-artifact@") == 0) continue
      ups++
      if (namev[sp[1], sp[2]] == "") werr("the upload step " sp[1] " step " sp[2] " declares no with:name, so an artefact could reach the release unlabelled")
      if (pathv[sp[1], sp[2]] == "") werr("the upload step " sp[1] " step " sp[2] " declares no with:path, so the uploaded set would be the whole workspace")
      artname = artname " " namev[sp[1], sp[2]]
      upaths = upaths " " pathv[sp[1], sp[2]]
    }
    ifjobs = ""
    nj = split(wsort(jobn), jb, " ")
    for (q = 1; q <= nj; q++) if (jifn[jb[q]] + 0 > 0) ifjobs = ifjobs " " jb[q]
    nu = split(wsort(upaths), UP, " ")
    for (q = 1; q <= nu; q++) { b = UP[q]; sub(/.*\//, "", b); upbase = upbase " " b }
    nm = split(wsort(gpat), MA, " ")
    for (q = 1; q <= nm; q++) if (MA[q] !~ /\.sha256$/) nonsha = nonsha " " MA[q]
  
    # ---- pinned comparisons: workflow shape (R8-2) ----
    if (wset(tops, tops_pin, "the top-level key set of the workflow")) bad = 1
    if (wset(trig, trig_pin, "the trigger set under the on: block")) bad = 1
    if (wset(ckey, conc_pin, "the key set under concurrency:")) bad = 1
    if (wset(pushk, pushk_pin, "the key set under on.push")) bad = 1
    if (wset(tagsv, tags_pin, "the on.push.tags value list")) bad = 1
    if (wset(wfperm, perm_pin, "the workflow-level permissions sub-keys")) bad = 1
    if (wset(jobn, jobs_pin, "the job-name multiset")) bad = 1
    if (wset(jk, jkeys_pin, "the jobs.* second-level key multiset")) bad = 1
    if (wset(jobenv, jobenv_pin, "the jobs.*.env key multiset")) bad = 1
    if (wset(jobperm, jobperm_pin, "the jobs.*.permissions sub-key multiset")) bad = 1
    if (wset(ifjobs, ifjobs_pin, "the set of jobs declaring a job-level if")) bad = 1
    if (wcnt(jifn["windows-app"] + 0, "1", "the number of job-level if: lines in the windows-app job")) bad = 1
    if (wcnt(jifv["windows-app"], wai_pin, "the windows-app job-level if: value, which is the switch that keeps the unsigned Windows application out of a release until its owner turns it on")) bad = 1
    if (wcnt(ups, upsteps_pin, "the number of actions/upload-artifact steps in the workflow")) bad = 1
    if (wset(artname, artname_pin, "the with:name multiset of the upload steps")) bad = 1
    if (wset(upaths, upath_pin, "the with:path multiset of the upload steps")) bad = 1
    if (wset(stepenv, stepenv_pin, "the step-level env key multiset")) bad = 1
    if (wcnt(pubn + 0, pubn_pin, "the number of executed gh release create lines in the whole workflow")) bad = 1
    if (wcnt(coen + 0, coe_pin, "the number of continue-on-error occurrences in the whole workflow, since one turns a refused release into a printed warning")) bad = 1
    if (wcnt(buildn + 0, build_pin, "the number of build-command occurrences in the whole workflow")) bad = 1
    if (wcnt(defn + 0, def_pin, "the number of defaults: keys in the whole workflow, since a defaults block can replace the shell every run step executes in")) bad = 1
    # ---- pinned comparisons: allow-list shape and upload sync (R8-5) ----
    if (wset(gpat, mani_pin, "the is_uploaded_manifest allow-list arms")) bad = 1
    if (wset(mshape, manish_pin, "the shape of the is_uploaded_manifest body (one case, one esac, one return 0 arm, one return 1, one close)")) bad = 1
    if (wset(pubjobs, pubjob_pin, "the jobs whose executed lines carry gh release create, which is the only way a file reaches the public release")) bad = 1
    for (q = 1; q <= nm; q++) if (MA[q] !~ /\.sha256$/) werr("the allow-list arm " wq(MA[q]) " does not end in .sha256, so a payload file can match it and skip verification")
    for (q = 1; q <= nu; q++) {
      b = UP[q]; sub(/.*\//, "", b)
      if (b !~ /^RetouchStudio-/ || b ~ /\.sha256$/) continue
      if (!whas(b ".sha256", upbase)) werr("the upload glob " wq(b) " ships a payload whose checksum manifest " wq(b ".sha256") " is never uploaded, so the release would carry a binary nothing verified")
      if (!whas(b ".sha256", gpat)) werr("the uploaded manifest " wq(b ".sha256") " is not an is_uploaded_manifest arm, so the gate refuses the release it was built to publish")
    }
    if (bad) { printf "STATUS\tbad\n"; exit 0 }
    printf "FACT\trelease.yml workflow census ok\n"
    printf "STATUS\tok\n"
  }
' "$YML")"
[ -n "$wf_out" ] \
  || { echo "release.yml workflow census: the census printed no STATUS line for $YML, so awk never read the file and nothing about the workflow shape is certified" >&2; exit 1; }
if [ "$(printf '%s\n' "$wf_out" | awk -F'\t' '$1 == "STATUS" { print $2 }')" != "ok" ]; then
  printf '%s\n' "$wf_out" | awk -F'\t' '$1 == "ERR" { sub(/^ERR\t/, ""); print }' >&2
  exit 1
fi
# --- publish step body (SEC-HYGIENE round 8, R8-3) ----------------------------------------------
# Family B measured a class the round-7 checks could not see at all: the Publish step's run: body
# is neither executed nor asserted by anything, and the gate body digest is printed but never
# compared, so replacing the publish command with a no-op (b-d27) or deleting the three lines that
# carry it (b-d31) left the harness green with an UNCHANGED body digest. The job still publishes --
# that is the point -- the harness simply stopped knowing what it publishes.
# This reads the Publish step's own dedented block out of the frozen file and requires it to carry
# exactly one of each documented part: the release create command with the artifact directory it
# was built to ship, the title flag, the notes-file flag, the fatal missing-notes guard, and
# `set -euo pipefail` as the first executed line so a failed publish stops the job. It does NOT run
# the body: gh is not invoked, no release is created, and nothing here needs network.
pub_body="$(awk -v h="$PUB_HDR" '
  $0 == h { if (seen) exit; seen = 1; next }
  seen && !inr && /^      - / { exit }
  seen && !inr && /^        run: \|$/ { inr = 1; next }
  inr && /^      - / { exit }
  inr && /^          / { sub(/^          /, ""); print }
' "$YML")"
pub_counts="$(printf '%s\n' "$pub_body" | awk '
  index($0, "--title") { ti++ }
  index($0, "--notes-file") { nf++ }
  index($0, "set -euo pipefail") { se++ }
  index($0, "is missing; write the end-user notes") { ng++ }
  index($0, "exit 1") { x1++ }
  END { printf "%d %d %d %d %d\n", ti + 0, nf + 0, se + 0, ng + 0, x1 + 0 }')"
read pub_title pub_notes pub_setpub pub_noteguard pub_exit1 <<<"$pub_counts"
pub_missing=''
# Round 14 (TASK #263, AC-PIPE): membership is tested by the shell, not by a pipeline. The
# previous form was `printf '%s\n' "$pub_body" | grep -qF '...'`, and grep -q leaves as soon as
# it matches, so the producer can be killed by SIGPIPE while it is still writing; with
# `set -euo pipefail` the pipeline then reports status 141, `!` inverts it, and this block adds a
# missing-part complaint for a line that is present -- a FALSE refusal on an unloaded machine and
# a real one under load. Measured by TASK #265 in /private/tmp/r14-repro-263 (report
# r14-265a-probe-report.md, section 4): flip rates 0.43 %, 1.97 % and 0.625 % per site at the
# shipped 540-byte payloads, 12/12 wrong verdicts per site once the body is padded to 256 KiB, and
# 8/8 whole-harness runs flipped when padded. Case A01 was recorded as DETECTED by that campaign
# for exactly this reason and was not.
case $pub_body in
  *'gh release create "$GITHUB_REF_NAME" artifacts/*'*) ;;
  *) pub_missing="$pub_missing the release-create-over-the-artifact-directory line" ;;
esac
[ "$pub_title" = 1 ] || pub_missing="$pub_missing the title flag"
[ "$pub_notes" = 1 ] || pub_missing="$pub_missing the notes-file flag"
[ "$pub_setpub" = 1 ] || pub_missing="$pub_missing set-euo-pipefail"
[ "$pub_noteguard" = 1 ] || pub_missing="$pub_missing the missing-notes refusal"
[ "$pub_exit1" = 1 ] || pub_missing="$pub_missing the fatal exit of that refusal"
[ -z "$pub_missing" ] \
  || { echo "publish step body: the Publish step's run: block no longer carries exactly one of each of:$pub_missing (flag counts title=$pub_title notes-file=$pub_notes set-euo=$pub_setpub guard=$pub_noteguard exit1=$pub_exit1), so the step that ships artifacts/* into the public release is not the step this harness documents" >&2; exit 1; }
# Round 14 (TASK #263, AC-PIPE, the fifth site): #265a's brief listed four pipelines (:1540, :1856, :1869,
# :1922) and this line is a fifth of the same class, which only the padded-harness oracle found -- the gate
# step's own equivalent at `first_code=` below already reads a FILE, so only the publish step was exposed.
# `awk { print; exit }` stops reading after the first executable line, so a body big enough to fill the pipe
# buffer leaves printf to be killed: measured 8/8 runs aborting here with `printf: write error: Broken pipe`
# and NO verdict line at all once release.yml's Publish body is padded to 256 KiB. Writing the body out and
# letting awk read it by name removes the producer, so the early exit has nobody to kill.
printf '%s\n' "$pub_body" > "$WORK/publish-body.txt"
pub_first_code="$(/usr/bin/awk '!/^[ \t]*#/ && !/^[ \t]*$/ { print; exit }' "$WORK/publish-body.txt")"
[ "$pub_first_code" = "set -euo pipefail" ] \
  || { echo "publish step body: the first executable line of the Publish step is not set -euo pipefail (read: ${pub_first_code:-<no publish body read>}), so a failing release create would not stop the job that runs it" >&2; exit 1; }

# --- extract the shipped step body verbatim (dedent 10 spaces) ---
# Round 5 (H6) bounds the scan to the named step: once the step header has been seen, the
# next step header ends the search even if no `run: |` was found. Without that bound a
# drifted block header (e.g. `run: |-`) let the scan walk on to a LATER step's literal
# block and certify code that is not the gate — measured green (rc 0, 17 ok lines, the
# full verdict literal) against a valid-YAML decoy in
# /private/tmp/rs-231-logs/r5-14b-h6-cross-step-drift.log. With the bound the extraction is
# empty and the shape pins below refuse by name. Requiring the exact `run: |` header is
# deliberate, not an accident: `|-`, `>+` and friends change which bytes GitHub executes, so
# a step whose block header differs is a step this harness cannot claim to have tested. The
# `!inbody` on the block-header rule is round 6's own finding: without it a SECOND `run: |` key
# under the same step reopened the window and appended that block's lines to the certified body
# (row n-dup-run-key, /private/tmp/rs-235-logs/r6-06-after-battery.log).
awk -v step="      - name: $STEPNAME" '
  $0 == step { if (seen) exit; seen = 1; next }
  seen && !inbody && /^      - / { exit }
  seen && !inbody && /^        run: \|$/ { inbody = 1; next }
  inbody && /^      - / { exit }
  inbody && /^          / { sub(/^          /, ""); print }
' "$YML" > "$WORK/gate.sh"

# Round 6 (4.2): the header rule above used to run BEFORE the two terminator rules, so a second
# identical header REOPENED the window and the "one step body" became a concatenation of two
# bodies (measured on the tester's s-dup-live file with the round-5 rule order: 350 lines printed
# for a 175-line step -- /private/tmp/rs-235-logs/r6-03-extraction-window.log). `if (seen) exit`
# makes a repeat header terminate the scan instead.
#
# The window is then proved against the file rather than assumed: the span is re-walked
# independently, and the extraction must account for exactly that many lines. Two defect classes
# become visible this way. (1) Concatenation or truncation -- the printed count no longer equals
# the span. (2) Silent line loss -- a body line indented with fewer than 10 spaces (or a tab) is
# skipped by the dedent rule above while the runner still executes it, so the certified text and
# the executed text were not the same program. Blank lines are the one deliberate exception: the
# dedent drops them and `bash` ignores them, so they are counted but not required.
gate_span="$(awk -v step="      - name: $STEPNAME" '
  $0 == step { if (seen) exit; seen = 1; next }
  seen && !inbody && /^      - / { exit }
  seen && !inbody && /^        run: \|$/ { inbody = 1; next }
  inbody && /^      - / { exit }
  inbody { n++; if ($0 ~ /^[ \t]*$/) b++; else if ($0 !~ /^          /) loose++ }
  END { printf "%d %d %d\n", n + 0, b + 0, loose + 0 }
' "$YML")"
read gate_span_n gate_span_blank gate_span_loose <<<"$gate_span"
[ "$gate_span_loose" = 0 ] \
  || { echo "gate body fidelity: $gate_span_loose body line(s) of the gate step are not indented 10 spaces, so the dedent drops code the runner executes" >&2; exit 1; }
[ "$(wc -l < "$WORK/gate.sh" | tr -d ' ')" = "$((gate_span_n - gate_span_blank))" ] \
  || { echo "gate body fidelity: extraction printed $(wc -l < "$WORK/gate.sh" | tr -d ' ') lines for a step span of $gate_span_n ($gate_span_blank blank); the certified text is not the step body" >&2; exit 1; }
# Block indentation is not decoration: GitHub dedents a literal block by the indentation it DETECTS,
# so a re-indented step (valid YAML, different bytes handed to the runner) would be certified here
# with two or four spaces of leading whitespace still attached -- enough to move a `fi`, a `case` arm
# or a heredoc terminator. Round 6 pinned this by requiring the FIRST extracted LINE to be
# `set -euo pipefail`; measured in /private/tmp/rs-235-logs/r6-05-after-battery.log that made a
# legitimate comment inserted at the top of the run block (row n-body-comment) a false RED. The
# assertion is therefore on the first line that is not a comment or blank, which is the actual
# executed statement, and it is exact equality so a stray leading space still refuses.
first_code="$(awk '!/^[ \t]*#/ && !/^[ \t]*$/ { print; exit }' "$WORK/gate.sh")"
[ "$first_code" = "set -euo pipefail" ] \
  || { echo "gate body fidelity: the gate step's first executable line is not 'set -euo pipefail' (read: ${first_code:-<no body extracted>}), so the block was dedented at the wrong width or is not the shipped gate" >&2; exit 1; }

# Shape pins: the extraction must have actually found the gate. If the step
# is renamed or re-indented, extraction silently yields an empty file and a
# green run would prove nothing — so refuse.
grep -q 'set -euo pipefail' "$WORK/gate.sh" || { echo "gate body extraction failed (set -euo)" >&2; exit 1; }
grep -q 'sha256sum -c --strict' "$WORK/gate.sh" || { echo "gate body extraction failed (strict verify)" >&2; exit 1; }
grep -q 'is_uploaded_manifest' "$WORK/gate.sh" || { echo "gate body extraction failed (allow-list)" >&2; exit 1; }
[ "$(wc -l < "$WORK/gate.sh")" -ge 40 ] || { echo "gate body suspiciously short" >&2; exit 1; }
# --- gate body refusal census (SEC-HYGIENE round 8, R8-3 companion) -----------------------------
# probe-y03exit measured that turning the sweep's fatal `exit 1` into `exit 0` makes the smuggled
# payload exit the gate successfully; on its own that row is loud (the refusal text vanishes), but
# combined with the four edits of comb-y03-ladder it printed the frozen PASS literal. The literal
# itself is pinned below, and the census here removes the first rung of that ladder structurally:
# the dedented, non-comment body this harness actually runs must carry the pinned number of fatal
# refusals and NONE may declare success from inside. A refusal changed to a printed warning lowers
# the first count; an injected early success raises the second. Both refuse by name before any
# fixture runs, and neither depends on a fixture noticing the difference.
GATE_EXIT1_PIN="8"
GATE_EXIT0_PIN="0"
gate_exits="$(awk '!/^[ \t]*#/ { if (index($0, "exit 1")) e1++; if (index($0, "exit 0")) e0++ } END { printf "%d %d\n", e1 + 0, e0 + 0 }' "$WORK/gate.sh")"
read gate_exit1 gate_exit0 <<<"$gate_exits"
[ "$gate_exit1" = "$GATE_EXIT1_PIN" ] \
  || { echo "gate body refusal census: the extracted gate carries $gate_exit1 fatal exit-one statements, the pinned count is $GATE_EXIT1_PIN, so some refusal no longer stops the release and a fixture that only checks the exit status cannot tell a refusal from a warning" >&2; exit 1; }
[ "$gate_exit0" = "$GATE_EXIT0_PIN" ] \
  || { echo "gate body success census: the extracted gate carries $gate_exit0 explicit exit-zero statements, the pinned count is $GATE_EXIT0_PIN, so the gate now declares success from inside itself and bypasses every refusal written after that point" >&2; exit 1; }
# CR-guard pins (SHOULD-FIX-2). The full shipped message is required, not just a
# fragment, so rewording the refusal is a red mutation rather than a silent pass.
# Round 5 (SF-2) replaces round 4's emptiness test: `[ -n "$CR_GUARD_MESSAGE" ]`
# accepted ' ' and 'e', and both of those narrowed constants leave the grep below
# matching the shipped sentence, so the pin and the P11 expectation could be
# disarmed from one line while the matrix printed `PASS (17 runs, 0 bad)` with rc 0
# (measured: /private/tmp/rs-231-logs/r5-02-falsify-pristine.log). A real message
# must carry at least 12 non-whitespace bytes; the shipped sentence carries 24.
CR_GUARD_MESSAGE='contains CR bytes; refusing'
if [ "$(printf %s "$CR_GUARD_MESSAGE" | tr -d '[:space:]' | wc -c)" -lt 12 ]; then
  echo "CR guard message is not a real message" >&2
  exit 1
fi
grep -qF "$CR_GUARD_MESSAGE" "$WORK/gate.sh" || { echo "gate body extraction failed (CR guard)" >&2; exit 1; }
# Round 5 (H1, from the independent refutation of round 4): the sentence is not the
# shield — the refusal has to stop the step. Measured in
# /private/tmp/rs-231-logs/r5-02-falsify-pristine.log: rewriting ONLY the shipped
# `exit 1` to `:` left this harness printing `PASS (17 runs, 0 bad)` with rc 0,
# because the gate then still exits nonzero when `sha256sum` chokes on the
# CR-bearing file name, so both of the CR fixture's expectations were met by an
# accident. Pin the block's shape as well as its words: `exit 1` must follow the
# refusal immediately. This is a grep over the extracted body, so it holds on every
# runner regardless of how a host's verifier treats CR bytes.
# Round 6 (S1, 4.7) scopes that requirement to the BLOCK. `grep -A1 -F "$CR_GUARD_MESSAGE" |
# grep -qE '^[[:space:]]*exit 1$'` is an OR over EVERY match of the message, so text presence was
# mistaken for reachability: the `exit 1` it found did not have to belong to the CR guard. The
# pin now locates the CR test itself by shape (an `if [[` line whose test carries a literal \r),
# takes it to the matching `fi` at that indent, and requires the refusal echo to be followed
# immediately by `exit 1` INSIDE that span. Anchoring on the test rather than on
# $CR_GUARD_MESSAGE is deliberate: the constant can be repointed by one harness edit (round 5's
# k-repoint3 route), the shape of the guard cannot be repointed without changing the gate.
cr_guard_status="$(awk -v blk="$WORK/crguard.txt" '
  { L[NR] = $0 }
  END {
    g = 0
    for (i = 1; i <= NR; i++) if (L[i] ~ /^[ \t]*if[ \t]+\[\[/ && L[i] ~ /\\r/) g++
    if (g != 1) { print (g == 0 ? "no-guard" : "many-guards"); exit }
    e = 0
    for (i = 1; i <= NR; i++) if (L[i] ~ /^[ \t]*if[ \t]+\[\[/ && L[i] ~ /\\r/) { e = i; break }
    ind = match(L[e], /[^ \t]/)
    cnt = 0
    for (i = e; i <= NR; i++) {
      if (i > e && match(L[i], /[^ \t]/) <= ind && L[i] ~ /^[ \t]*fi[ \t]*$/) { print "ok"; exit }
      print L[i] > blk
      cnt++
      if (cnt > 40) { print "overlong"; exit }
    }
    print "no-fi"
  }
' "$WORK/gate.sh")"
[ "$cr_guard_status" = ok ] \
  || { echo "gate body extraction failed (CR guard block is not uniquely identifiable and closed: $cr_guard_status)" >&2; exit 1; }
[ "$(wc -l < "$WORK/crguard.txt" | tr -d ' ')" -ge 3 ] \
  || { echo "gate body extraction failed (CR guard block is too short to hold a refusal and its exit)" >&2; exit 1; }
cr_guard_exit="$(awk -v msg="$CR_GUARD_MESSAGE" '
  prev { print ($0 ~ /^[ \t]*exit 1[ \t]*$/) ? "yes" : "no"; exit }
  { prev = index($0, msg) ? 1 : 0 }
' "$WORK/crguard.txt")"
[ "$cr_guard_exit" = yes ] \
  || { echo "gate body extraction failed (CR guard does not exit)" >&2; exit 1; }
# Round 5 (H7, found while testing the floor above): a >=12-byte PREFIX of the shipped
# sentence — 'contains CR bytes' — clears the floor, still matches the gate body under
# grep -F, and quietly narrows what the CR fixture asserts (measured in
# /private/tmp/rs-231-logs/r5-05-sf2-after.log, row trunc-pre). Make the pin
# bidirectional: strip the refusal's own scaffolding from the extracted body and require
# the remainder to be exactly the pinned message, so the constant can be neither shorter
# nor longer than the sentence the gate actually prints. The value comes from the body,
# so this adds no second copy of the sentence for someone to keep in sync.
# Round 6 (NIT, 4.9): `| head -1` closes the pipe after one line, which can leave grep with SIGPIPE
# and a nonzero status inside the substitution; `grep -m1` stops itself after the first match.
# Reaching this line with no match at all is already impossible: the whole-message pin above refuses
# first, so the substitution never carries a grep failure status.
cr_sentence="$(grep -m1 -F "$CR_GUARD_MESSAGE" "$WORK/gate.sh" \
  | sed 's/^[[:space:]]*echo "release: $manifest //; s/" >&2[[:space:]]*$//')"
[ "$cr_sentence" = "$CR_GUARD_MESSAGE" ] \
  || { echo "gate body extraction failed (CR guard message is not the whole refusal)" >&2; exit 1; }
# Round 5 (H3): the pins above read the GATE, and nothing read this file's own CR fixture.
# Three coordinated lines were therefore enough to ship a dead guard and a green matrix --
# delete the guard block from release.yml, repoint CR_GUARD_MESSAGE at a different refusal that
# really is in the body, and rewrite the call site as a bare `run_case ... nonzero` -- measured
# in /private/tmp/rs-231-logs/r5-17-mutation-ladder.log, row k5: `release gate fixtures: PASS
# (17 runs, 0 bad)`, rc 0, 17 ok lines. The bare-nonzero route survives every pin precisely
# because a nonzero rc is what the Darwin verifier accident produces anyway (row a of
# /private/tmp/rs-231-logs/r5-02-falsify-pristine.log). Pin the call site itself so that
# degrading the fixture is a named refusal instead of a silent one. This does NOT close H3 in
# general: deleting this pin together with the call site is still an available edit, and that is
# recorded as a known limit with its measured floor. What changes is that every route to a green
# dead guard now requires deleting a check whose sentence says what it protects.
# The FIRST attempt at this check was itself unfalsifiable and had to be rewritten: it used
# `grep -qF '<the call site, verbatim>' "$SELF"`, and that pattern occurs inside the check searching
# for it, so the grep matched its own line and a severed call site still passed. Measured in
# /private/tmp/rs-231-logs/r5-18-h3-after.log, rows k5p and s-callsite-only: three edits, and even
# one, printed `release gate fixtures: PASS (17 runs, 0 bad)` with rc 0 and 17 ok lines. Anchor on
# structure instead: only a real invocation begins at column 0 with run_guard_case/run_case, so a
# `^`-anchored shape test cannot match the text of the check that runs it.
# Second rewrite, same direction: the first structural version used `grep -E` inside a command
# substitution, and this file runs under `set -euo pipefail`, so a zero-match grep aborted the whole
# harness BEFORE the named message could print (rc 1, zero stdout, zero stderr, 0 ok lines).
# Round 6 (S2, 4.8) replaces the file citation that recorded this: the scratch path
# /private/tmp/rs-231-mut/s3-x.err no longer exists, so the observation now stands on its own
# inline record plus a surviving log row. That row is s3-callsite-renamed in
# /private/tmp/rs-231-logs/r5-19-structural-callsite.log ("rc=1 verdict-lines=0 ok=0 BAD=0",
# "first diagnostic: (none)" -- the silent shape), and r5-20-structural-awk-probe.log records the
# awk rewrite of the same probe naming the refusal. Durable statement: round-6 addendum of
# Docs/CI_GATES.md. The probe therefore uses awk,
# which exits 0 whether or not it matched, so an absent call site
# reaches the explicit error branch instead of dying silently. The `awk ... exit` form also means no
# `|| true` is needed anywhere: a real failure still stops the run.
cr_hits="$(awk '/^(run_guard_case|run_case)[ \t]+crlf-manifest-wrong-digest/{n++} END{printf "%d", n+0}' "$SELF")"
cr_call="$(awk '/^(run_guard_case|run_case)[ \t]+crlf-manifest-wrong-digest/{print; exit}' "$SELF")"
if [ "$cr_hits" != "1" ]; then
  echo "CR fixture call site is not exactly one invocation (found $cr_hits)" >&2
  exit 1
fi
case "$cr_call" in
  *'"$CR_GUARD_MESSAGE"'*) ;;
  *) echo "CR fixture call site no longer asserts the pinned message" >&2; exit 1 ;;
esac
case "$cr_call" in
  *"'sha256sum:' 'FAILED' ': OK'"*) ;;
  *) echo "CR fixture call site dropped the forbidden verifier diagnostics" >&2; exit 1 ;;
esac

# Round 6 (6.3): the trust anchor this script CANNOT reach. `.github/workflows/ci.yml` is frozen for
# this round, so nothing outside this file binds the runner to the digest of the body that was just
# extracted and tested; renaming the gate step and leaving a decoy body is still a green route, and
# that is recorded as a known limit rather than fixed here. Printing the digest of the CODE-ONLY
# extracted body (comment lines stripped, because a comment cannot change what the runner executes)
# is what makes the follow-up exactly one line in ci.yml's conformance step, of the shape
#   grep -qxF 'release gate body digest: sha256:<hex>' "$RUNNER_TEMP/conformance.log"
# whose <hex> is carried in Docs/CI_GATES.md rather than duplicated here. The line below is printed
# in that exact `-x`-matchable form but is deliberately NOT asserted here: asserting it would put a
# copy of a value that must be recomputed on every legitimate gate edit inside the file it guards,
# so the shield would block its own gate. Measured
# at this head: code_lines 69, raw_lines 175, digest equal to the value recorded in Docs/CI_GATES.md,
# and identical under awk `[ \t]` and GNU `grep -v '^[[:space:]]*#'` filtering.
awk '!/^[ \t]*#/' "$WORK/gate.sh" > "$WORK/gate.code"
printf 'release gate body digest: sha256:%s\n' "$($SHA256SUM "$WORK/gate.code" | awk '{print $1}')"
printf 'release gate body note (informational, not asserted): code_lines=%s raw_lines=%s\n' \
  "$(wc -l < "$WORK/gate.code" | tr -d ' ')" "$(wc -l < "$WORK/gate.sh" | tr -d ' ')"

ARM_M=RetouchStudio-1.0.0-arm64.dmg.sha256
X86_M=RetouchStudio-1.0.0-x86_64.dmg.sha256
ZIP_M=RetouchStudio-1.0.0-windows-x64.zip.sha256
MSI_M=RetouchStudio-1.0.0-windows-x64.msi.sha256
ARM_P=RetouchStudio-1.0.0-arm64.dmg
X86_P=RetouchStudio-1.0.0-x86_64.dmg
ZIP_P=RetouchStudio-1.0.0-windows-x64.zip
MSI_P=RetouchStudio-1.0.0-windows-x64.msi

hexof() { $SHA256SUM "$1" | awk '{print $1}'; }
rec() { # <name> -> prints "<hex>  <name>" for file $1 in current artifacts dir
  local h
  h=$($SHA256SUM "$1" | awk '{print $1}')
  printf '%s  %s\n' "$h" "$1"
}

mkcase() { # <dir>  full legitimate four-artifact layout
  local d="$1/artifacts" p
  mkdir -p "$d"
  for p in "$ARM_P" "$X86_P" "$ZIP_P" "$MSI_P"; do printf 'payload-%s-%s\n' "$p" "$$" > "$d/$p"; done
  ( cd "$d" && rec "$ARM_P" > "$ARM_M" )
  ( cd "$d" && rec "$X86_P" > "$X86_M" )
  ( cd "$d" && rec "$ZIP_P" > "$ZIP_M" )
  ( cd "$d" && rec "$MSI_P" > "$MSI_M" )
}
mkmac() { # <dir>  macOS-only legitimate layout (windows-app skipped)
  local d="$1/artifacts" p
  mkdir -p "$d"
  for p in "$ARM_P" "$X86_P"; do printf 'payload-%s-%s\n' "$p" "$$" > "$d/$p"; done
  ( cd "$d" && rec "$ARM_P" > "$ARM_M" )
  ( cd "$d" && rec "$X86_P" > "$X86_M" )
}

RUNS=0
BAD=0
# Round 7 (R7-3): the tallies below were CONSTANTS this script trusted. `RUNS=0 BAD=0` sat at the
# top, five arms did `BAD=$((BAD+1))`, and the verdict printed whatever survived -- so neutralising
# one increment printed a green matrix over real detections. Measured by the PM at 20695fe
# (/private/tmp/rs-242-pm/logs/r7-matrix.tsv, row bad-neutralize-plus-flip): replacing every
# `BAD=$((BAD+1))` with `:` plus flipping one expectation gave `ok 16`, one
# `BAD legit-full: rc=0 expected nonzero` on stdout, `release gate fixtures: PASS (17 runs, 0 bad)`
# and the frozen ci.yml literal matching, rc 0. The reviewer's second route (`y-forge`: `BAD=0`
# re-assigned just before the verdict plus one `return 1` -> `return 0`) did the same over three
# detections. Neither row is below a coordinated-edit floor, so both are closed here.
# The fix is self-certification from two sources this script cannot both be tricked into agreeing
# on: every BAD line is appended to a marker file under $WORK AND emitted on the run's stdout, and
# the printed bad-count comes from `wc -l` on that marker, never from the variable alone. Before any
# verdict this file requires BAD == marker lines == `^BAD ` lines in the captured stdout log, and the
# `ok ` names in that log, in order, to equal the pinned fixture census -- so a detection that is
# silenced, a line that is faked, or a counter that is reset makes two sources disagree by name.
BADMARK="$WORK/bad.lines"
OKMARK="$WORK/ok.lines"
: > "$BADMARK"
: > "$OKMARK"
TALLY="$WORK/tally.log"
: > "$TALLY"
FIXTURE_NAMES="legit-full legit-mac-only space-name-legal empty-manifest-first-slot empty-manifest-last-slot mixed-manifest-first-slot mixed-manifest-last-slot missing-file extra-unlisted-payload smuggled-pair-plus-own-manifest dotfile-payload nested-directory directory-named-manifest uppercase-digest missing-mandatory-arch no-manifests crlf-manifest-wrong-digest"
tally_bad() { # <one BAD line> -- marker and stdout are separate statements on purpose
  printf '%s\n' "$1" >> "$BADMARK"
  printf '%s\n' "$1"
}
tally_ok() { # <one ok line>
  printf '%s\n' "$1" >> "$OKMARK"
  printf '%s\n' "$1"
}

run_case() { # <name> <dir> <zero|nonzero> [expected-substring] [forbidden-substring...]
  local name="$1" dir="$2" exp="$3" msg="${4:-}" rc=0 out f shape=''
  # NOTE: the assignment is on its own line so `set -e` cannot abort the
  # script when the gate exits nonzero — the nonzero rc IS the expectation.
  out="$( cd "$dir" && LC_ALL=C bash "$WORK/gate.sh" 2>&1 )" || rc=$?
  RUNS=$((RUNS + 1))
  case "$exp" in
    zero)
      if [ "$rc" != 0 ]; then tally_bad "BAD $name: rc=$rc expected 0"; echo "$out"; BAD=$((BAD+1)); return; fi ;;
    nonzero)
      if [ "$rc" = 0 ]; then tally_bad "BAD $name: rc=0 expected nonzero"; echo "$out"; BAD=$((BAD+1)); return; fi ;;
  esac
  # TASK #263 AC-PIPE: `[[ ]]` pattern test instead of `printf | grep -qF` for the same
  # SIGPIPE class the block above documents; this was the site #265 measured at 1.97 %.
  if [ -n "$msg" ] && [[ $out != *"$msg"* ]]; then
    tally_bad "BAD $name: output lacks '$msg'"; echo "$out"; BAD=$((BAD+1)); return
  fi
  # Round 5 (H1): arguments from the fifth on are diagnostics that must NOT appear.
  # An expected message plus a nonzero rc only proves the step failed *somewhere*;
  # a gate whose guard warns instead of exiting satisfies both by accident. Naming
  # the verifier's own tokens turns "the guard refused" into an assertion instead
  # of an inference. These tokens are safe to forbid: none of them is ever printed
  # by the gate (measured — `FAILED` and `: OK` occur nowhere in release.yml, and
  # the single `sha256sum:` occurrence is inside a comment, which is never
  # executed), so a real guard refusal can never trip this check on any runner.
  if [ "${#@}" -gt 4 ]; then shape=', guard-only refusal'; fi
  for f in "${@:5}"; do
    if [[ $out == *"$f"* ]]; then
      tally_bad "BAD $name: output carries the '$f' diagnostic, so the named gate block was not what refused"
      echo "$out"; BAD=$((BAD+1)); return
    fi
  done
  tally_ok "ok  $name (rc=$rc${msg:+, message matched}${shape})"
}

# run_guard_case is the CR fixture's harness: an expected message is MANDATORY, so the
# case can never degrade into a bare exit-code check. Round 5 (H2) strengthened the test
# from "non-empty" to EQUAL TO the pinned CR_GUARD_MESSAGE: round 4 accepted any third
# argument, so a call site edited to "x" or to a lookalike prefix kept the shape of a
# message assertion while asserting nothing about the sentence the gate prints. A missing,
# empty, or different third argument is tallied as a BAD run, which keeps the run count at
# 17 and turns the verdict red instead of silently shrinking what is asserted. Arguments
# from the fourth on are the forbidden diagnostics described above and are forwarded
# untouched, so the refusal and its exclusions travel together as one assertion set
# (round 5, H1).
run_guard_case() { # <name> <dir> <expected-message> [forbidden-substring...]
  local name="$1" dir="$2" msg="${3:-}"
  # Equality, not existence: the only acceptable expectation is the constant that is
  # itself pinned bidirectionally against the extracted gate body above. Together the two
  # means the CR case can only pass by checking the exact sentence the shipped gate emits.
  if [ "$msg" != "$CR_GUARD_MESSAGE" ]; then
    RUNS=$((RUNS + 1)); BAD=$((BAD+1))
    tally_bad "BAD $name: the CR fixture must assert the pinned CR_GUARD_MESSAGE verbatim"; return
  fi
  run_case "$name" "$dir" nonzero "$msg" "${@:4}"
}
# run_class_slot -- round 8 (R8-4). Family A measured the payload half of the gate from the
# workflow side: widening one allow-list arm (a-e01 to a-e04) makes the matching PAYLOAD file
# self-exempt, because the same function is used to skip payload files in the sweep, so the gate
# exits 0 over an unchecked binary and the harness stayed green. The manifest arm count is pinned
# above, but a pin cannot show that the discrimination still WORKS, and one per-class assertion
# per fixture would need sixteen more runs, which the frozen barrier forbids. So this slot runs
# the extracted gate once per unlisted payload CLASS inside a single fixture: each class must exit
# non-zero AND name that exact payload in its refusal. A class that stops being refused is
# recorded through the existing tally_bad path, so the marker file, the captured stream and the
# counter still have to agree three ways, and the fixture emits exactly one result line either
# way. The gate is not modified; only the artifacts directory differs.
run_class_slot() { # <name> <payload>... -- one fixture, one gate run per payload class
  local name="$1" p dir out rc n=0 misses='' shown='' haveline=''
  shift
  RUNS=$((RUNS + 1))
  for p in "$@"; do
    n=$((n + 1))
    dir="$WORK/class-$n"
    rm -rf "$dir"
    mkcase "$dir"
    printf 'smuggled payload for %s\n' "$p" > "$dir/artifacts/$p"
    rc=0
    out="$( cd "$dir" && LC_ALL=C bash "$WORK/gate.sh" 2>&1 )" || rc=$?
    [ "$rc" != 0 ] || misses="$misses accepted-$p"
    if [[ $out != *"$p is recorded by no manifest"* ]]; then
      misses="$misses unnamed-$p"
      shown="$shown$(printf 'class %s (rc=%s):\n' "$p" "$rc")$(printf '%s\n' "$out" | sed 's/^/    /')"
    fi
  done
  if [ -n "$misses" ]; then
    tally_bad "BAD $name ($n payload class(es) run,$misses)"
    printf '%s\n' "$shown"
    BAD=$((BAD+1))
    return
  fi
  tally_ok "ok  $name ($n payload class(es) each refused by name)"
}

# Round 7 (R7-3): the fixture section now runs with its stdout captured into $TALLY, which is
# replayed verbatim below, so the stream this script certifies is a file it can read back instead of
# a claim it has to trust. The capture is stdout only; harness diagnostics still go to stderr, so a
# green run keeps printing 0 stderr bytes.
{
# P0 legitimacy
c="$WORK/legit-full"; mkcase "$c";     run_case legit-full "$c" zero
c="$WORK/legit-mac";  mkmac "$c";      run_case legit-mac-only "$c" zero
# P0 space-name: legal GNU-format record whose name contains whitespace
c="$WORK/space"; mkdir -p "$c/artifacts"
printf 'spaced payload %s\n' "$$" > "$c/artifacts/Retouch Studio 1.0.0.dmg"
printf 'plain %s\n' "$$" > "$c/artifacts/$ARM_P"
( cd "$c/artifacts" && rec "$ARM_P" > "$ARM_M" )
( cd "$c/artifacts" && rec "Retouch Studio 1.0.0.dmg" > "$X86_M" )
run_case space-name-legal "$c" zero

# P1 empty manifests, glob-first and glob-last slots
c="$WORK/empty-arm"; mkcase "$c"; : > "$c/artifacts/$ARM_M"
run_case empty-manifest-first-slot "$c" nonzero "holds zero valid checksum records"
c="$WORK/empty-msi"; mkcase "$c"; : > "$c/artifacts/$MSI_M"
run_case empty-manifest-last-slot "$c" nonzero "holds zero valid checksum records"

# P2 mixed (valid + garbage) — only --strict can refuse this shape
c="$WORK/mixed-arm"; mkcase "$c"
( cd "$c/artifacts" && { rec "$ARM_P"; printf 'garbage line without a checksum\n'; } > "$ARM_M" )
run_case mixed-manifest-first-slot "$c" nonzero "improperly formatted"
c="$WORK/mixed-msi"; mkcase "$c"
( cd "$c/artifacts" && { rec "$MSI_P"; printf 'garbage line without a checksum\n'; } > "$MSI_M" )
run_case mixed-manifest-last-slot "$c" nonzero "improperly formatted"

# P3 record naming a missing file
c="$WORK/missing"; mkcase "$c"
printf '%064d  %s\n' 0 ghost.bin > "$c/artifacts/$ARM_M"
run_case missing-file "$c" nonzero

# P4 unlisted payload
# P4 unlisted payloads, one gate run per artefact CLASS (round 8, R8-4). The original single
# stray.bin assertion is kept and is now the first class of six: the zip and msi families had no
# per-class coverage at all, which is how a-e03 and a-e04 stayed green at c286c4d. The two short
# x64 names are the ones the task asked for and are kept as extra coverage even though the
# shipped build writes -windows-x64; both forms must be refused, so both are seeded.
run_class_slot extra-unlisted-payload stray.bin RetouchStudio-9.9.9-arm64.dmg \
  RetouchStudio-9.9.9-x86_64.dmg RetouchStudio-9.9.9-windows-x64.zip \
  RetouchStudio-9.9.9-windows-x64.msi RetouchStudio-9.9.9-x64.zip RetouchStudio-9.9.9-x64.msi

# P5 smuggled payload with its own self-authored manifest
c="$WORK/smug"; mkcase "$c"
( cd "$c/artifacts" && printf 'evil\n' > evil.bin && rec evil.bin > evil.bin.sha256 )
run_case smuggled-pair-plus-own-manifest "$c" nonzero "not one of the manifests this release uploads"

# P6 dotfile payload
c="$WORK/dot"; mkcase "$c"; printf 'hidden\n' > "$c/artifacts/.evil"
run_case dotfile-payload "$c" nonzero "recorded by no manifest"

# P7 directory entries
c="$WORK/ndir"; mkcase "$c"; mkdir -p "$c/artifacts/build/windows"
run_case nested-directory "$c" nonzero "is a directory"
c="$WORK/dmani"; mkcase "$c"; mkdir -p "$c/artifacts/RetouchStudio-0.0.0-ci-windows-x64.zip.sha256"
run_case directory-named-manifest "$c" nonzero "is not a regular file"

# P8 uppercase digest
c="$WORK/upper"; mkcase "$c"
( cd "$c/artifacts" && printf '%s  %s\n' "$(hexof "$ARM_P" | tr 'a-f' 'A-F')" "$ARM_P" > "$ARM_M" )
run_case uppercase-digest "$c" nonzero "holds zero valid checksum records"

# P9 completeness: macOS arch missing entirely
c="$WORK/part"; mkdir -p "$c/artifacts"
printf 'payload-%s-%s\n' "$ARM_P" "$$" > "$c/artifacts/$ARM_P"
( cd "$c/artifacts" && rec "$ARM_P" > "$ARM_M" )
run_case missing-mandatory-arch "$c" nonzero "mandatory macOS manifest"

# P10 no manifests at all
c="$WORK/none"; mkdir -p "$c/artifacts"
printf 'payload\n' > "$c/artifacts/$ARM_P"
run_case no-manifests "$c" nonzero "contains no *.sha256 manifest"

# P11 CRLF manifest carrying a deliberately WRONG digest, asserted against the gate's
# own refusal message through run_guard_case, so the message is required rather than
# optional here (SHOULD-FIX-2, 2026-11-28: the shared CR_GUARD_MESSAGE is also pinned
# against the extracted gate body above, which makes guard-removal and assertion-removal
# two independently red mutations). Round 5 (H1) closes the remaining reading: it is not
# enough that the step failed, the case must show WHICH block refused it. The guard exits
# before any verifier runs, so this fixture now requires the refusal message AND the
# absence of every verifier diagnostic. Round 4 justified the input by "two refusals cover
# this input" — the guard, plus a digest that fails either way. That justification is
# dropped: the second refusal only happens because `sha256sum (Darwin) 1.0` reads the CR
# as part of the file name, and an expectation that leans on another tool's accident
# cannot notice the guard being switched off (measured:
# /private/tmp/rs-231-logs/r5-02-falsify-pristine.log).
# The forbidden tokens are safe to forbid: the gate never prints them on its refusal path
# (measured at this head — `FAILED` and `: OK` occur nowhere in
# .github/workflows/release.yml, and its one `sha256sum:` occurrence is inside a comment).
c="$WORK/crlf-wrong"; mkcase "$c"
( cd "$c/artifacts" && h=$(hexof "$ARM_P") && { case "$h" in
    0*) wrong="1${h#?}" ;;
    *)  wrong="0${h#?}" ;;
  esac; printf '%s  %s\r\n' "$wrong" "$ARM_P" > "$ARM_M"; } )
run_guard_case crlf-manifest-wrong-digest "$c" "$CR_GUARD_MESSAGE" 'sha256sum:' 'FAILED' ': OK'
} > "$TALLY"

# The replay keeps the printed order identical to the pre-round-7 script: fixtures first, verdict
# last, so the ci.yml literal and every log row downstream stay comparable.
/bin/cat "$TALLY"

# Round 7 (R7-3): three independent readings of the same tally must agree before ANY verdict is
# printed, and every comparison is TEXT, never an arithmetic test -- the round-6 lesson beside the
# count read-back below is that `[ -ne ]` on a mangled value dies inside an `if`, takes the FALSE
# branch, and prints PASS. A dead `BAD` increment, a silenced `BAD` line, a reset counter, or a
# faked `ok` line makes two of these sources disagree, and the disagreement is named.
bad_mark="$(wc -l < "$BADMARK" | tr -d ' ')"
bad_stream="$(awk '/^BAD / { n++ } END { printf "%d", n + 0 }' "$TALLY")"
ok_mark="$(wc -l < "$OKMARK" | tr -d ' ')"
ok_stream="$(awk '/^ok  / { n++ } END { printf "%d", n + 0 }' "$TALLY")"
ok_names="$(awk '/^ok  / { printf "%s%s", (seen++ ? " " : ""), $2 } END { print "" }' "$TALLY")"
run_stream="$(awk '/^ok  / || /^BAD / { n++ } END { printf "%d", n + 0 }' "$TALLY")"
if [ "$RUNS" != "$run_stream" ]; then
  printf 'release gate fixtures: FAIL (run counter says %s, the captured stream holds %s fixture result lines)\n' \
    "$RUNS" "$run_stream"
  exit 1
fi
if [ "$BAD" != "$bad_mark" ] || [ "$bad_mark" != "$bad_stream" ]; then
  printf 'release gate fixtures: FAIL (bad tally disagrees: counter=%s marker=%s captured-stream=%s)\n' \
    "$BAD" "$bad_mark" "$bad_stream"
  exit 1
fi
if [ "$ok_mark" != "$ok_stream" ]; then
  printf 'release gate fixtures: FAIL (ok tally disagrees: marker=%s captured-stream=%s)\n' \
    "$ok_mark" "$ok_stream"
  exit 1
fi
if [ "$ok_names" != "$FIXTURE_NAMES" ]; then
  printf 'release gate fixtures: FAIL (fixture census is [%s], the pinned list is [%s])\n' \
    "$ok_names" "$FIXTURE_NAMES"
  exit 1
fi
if [ "$bad_mark" != 0 ]; then
  printf 'release gate fixtures: FAIL (%s runs, %s bad)\n' "$RUNS" "$bad_mark"
  exit 1
fi
# Round 5 (H5): the header above advertises the run count that the ci.yml literal pins,
# but until now nothing inside this script compared it with what actually executed. With
# a fixture call deleted, the matrix printed its own verdict for 16 runs and only the
# downstream grep noticed. Read the advertised count back out of this file's header --
# the single source stays there, this adds no second copy -- and refuse to certify a
# matrix that is smaller or larger than the documented one. The `|| DOCUMENTED_RUNS=""`
# fallback does not soften anything: an unreadable header line leaves the value empty,
# which takes the FAIL branch below with the word "nothing" in it.
# Dated correction, 2026-11-29 (round 6, TASK #232, PM MUTANT B2): the final sentence of the note
# above is FALSE for one input class, so the code under it is replaced rather than kept. Extracting
# the count into a variable and comparing it with `[ "$RUNS" -ne "$DOCUMENTED_RUNS" ]` is not
# fail-closed, because a numeric test on a mangled value does not take the FAIL branch: with the
# header rewritten digit-free (`# Properties proven (all runs):`) the `sed` handed the test a
# non-numeric string, `[` died with rc 2, an `if` treats that as FALSE, and the script went on to
# print `release gate fixtures: PASS (17 runs, 0 bad)` with rc 0 and 17 ok lines. The only trace was
# an unlabeled shell diagnostic on stderr ("integer expression expected"), which nothing downstream
# reads. Reproduced by the PM at the base head in /private/tmp/rs-234-pm/pm-r6-probe.log (MUTANT B2)
# and re-confirmed in /private/tmp/rs-235-logs/r6-01-baseline-and-open-hole.log. The replacement
# compares TEXT, never numbers, so there is no arithmetic that can die: the count this script is
# about to print must appear verbatim in this file's header, and appear exactly once. Zero matches
# (digit-free, 16-vs-17 mismatch, or fixtures that no-op the counter to 0) and two matches (a decoy
# duplicate of the header line) both refuse by name before the green literal can be printed.
doc_hdr_n="$(awk -v pat="# Properties proven ($RUNS runs):" 'index($0, pat) { n++ } END { printf "%d\n", n + 0 }' "$SELF")"
if [ "$doc_hdr_n" != 1 ]; then
  printf 'release gate fixtures: FAIL (%s runs executed, header does not document that count)\n' "$RUNS"
  exit 1
fi
# Round 7 (R7-3): the bad-count in the green literal is the marker-derived number, not the word
# "0". The text this script prints for a clean tree is unchanged (`PASS (17 runs, 0 bad)`, which the
# frozen ci.yml literal needs), but it is now a value read back from `$BADMARK` after being asserted
# equal to two other sources, so no path prints "0 bad" while a detection exists.
# Round 7 (R7-6), second enforcer: the green literal requires POSITIVE evidence that the self-census
# above found nothing. Deleting the named-refusal block leaves self_certified at no, so this refuses
# by name; deleting this line or the block that sets the flag is caught by their pinned fragments. A
# single unguarded enforcer would be one deletion away from a silent PASS, which is the defect class
# this whole round is about.
[ "$self_certified" = yes ] \
  || { echo "release gate shield self-census: the pre-verdict guard cannot certify that this script still contains the checks it documents, so the matrix result is not a statement about the gate" >&2; exit 1; }
# Round 10 (TASK #256, M1): the last link. ci.yml:123-126 is the only step that greps this script's
# verdict, and it greps a string written by hand in the workflow. Until now nothing compared that
# string with what this file actually prints, so the two could drift (a rewritten verdict plus a
# rewritten grep) or the grep could be pointed at a verdict this script never prints, and the job would
# go green either way. The expected literal is now read out of ci.yml by the inventory step above and
# re-compared here, after RUNS and the bad marker exist, as TEXT. Measured before this line: replacing
# the ci.yml literal with `release gate fixtures: PASS (17 runs, 999 bad)` left this script printing its
# own PASS with rc 0 while CI grepped for a string that appears nowhere -- row x-literal-drift in the
# round-10 battery, now a named refusal.
# Round 10 (TASK #256, M2): the contract test runs here, not at the top, because its central rule is
# "the literal ci.yml greps is the literal this script prints", and that literal only exists once RUNS and
# the bad marker do. A contract failure is a refusal of the whole run: exit 1, so ci.yml:118-121's
# `set -euo pipefail` carries it into the job and ci.yml:123-126 never sees a PASS line to grep.
rs_c_rc=0
"$RS_PY" "$ROOT/Tools/ci-contract.py" --root "$ROOT" --expect-literal \
  "$(printf 'release gate fixtures: PASS (%s runs, %s bad)' "$RUNS" "$bad_mark")" \
  > "$WORK/contract.out" 2> "$WORK/contract.err" || rs_c_rc=$?
if [ "$rs_c_rc" -ne 0 ]; then
  printf 'release gate shield ci contract: the contract test refused (exit %d), so at least one workflow guarantee this file documents is no longer true of the workflow on disk:\n' "$rs_c_rc" >&2
  /bin/cat "$WORK/contract.err" >&2
  exit 1
fi
rs_c_sum="$(/usr/bin/grep '^CI CONTRACT: PASS' "$WORK/contract.out" 2>/dev/null || true)"
if [ -z "$rs_c_sum" ]; then
  printf 'release gate shield ci contract: the contract test exited 0 without printing a CI CONTRACT: PASS summary, which is the shape a rewritten or stubbed reader produces\n' >&2
  exit 1
fi
# Emptiness is not the only failure shape. A reader that quietly LOSES a rule still prints a PASS summary,
# and `Tools/ci-contract.py` is precisely the file a digest cannot protect against a coordinated edit (bytes
# and their own witness rewritten together, probe row 12). So the summary's own content is compared here as
# TEXT against a pin inside this script: the rule count and the bad count are both pinned, and a third
# reader would have to agree with two places at once -- the module, and this line.
CI_CONTRACT_RULES_PIN="39 rules, 0 bad"
rs_c_tail="$(printf '%s\n' "$rs_c_sum" | /usr/bin/awk '{ sub(/^CI CONTRACT: PASS \(/, ""); sub(/\)$/, ""); print }')"
if [ "$rs_c_tail" != "$CI_CONTRACT_RULES_PIN" ]; then
  printf 'release gate shield ci contract: the contract summary reads [%s] where this script pins [%s] -- a rule was deleted, a rule began reporting itself bad, or the reader stopped printing the shape this file and ci.yml agree on\n' "$rs_c_tail" "$CI_CONTRACT_RULES_PIN" >&2
  exit 1
fi
# A canned summary is not the only laundering shape, and it is the cheap one: replacing
# Tools/ci-contract.py with five lines that print "CI CONTRACT: PASS (39 rules, 0 bad)" satisfies the
# count pin above and certifies a workflow nobody read. Battery row q16 measured exactly that passing
# before this block existed. Two things are checked here: the rules that carry the release decision must
# each be reported BY NAME, and the number of per-rule lines must equal the total the summary claims --
# a rule that is not reported is a rule that did not run. Neither check can be satisfied without
# reproducing the contract's vocabulary, so the cheapest bypass becomes a rewrite that a reviewer sees
# in full in Tools/ci-contract.py. It is still not tamper-proof: a module that prints all 39 names and
# evaluates none of them is indistinguishable from this position, which is why the docs describe the
# contract module as reviewer-witnessed rather than machine-witnessed.
rs_req_n=0
for rs_req in ci-gate-step-exists ci-assert-step-exists ci-assert-literal-exact ci-golden-after-gate \
              rel-gate-step-exists rel-allow-list-count rel-tag-guard table-pins-ci-blob; do
  if ! /usr/bin/grep -qx "contract: $rs_req ok" "$WORK/contract.out"; then
    printf 'release gate shield ci contract: the summary reads [%s] but no "contract: %s ok" line was printed, which is the shape a canned, truncated or replaced reader produces\n' "$rs_c_sum" "$rs_req" >&2
    exit 1
  fi
  rs_req_n=$((rs_req_n + 1))
done
rs_rule_lines="$(/usr/bin/grep -c '^contract: ' "$WORK/contract.out" 2>/dev/null || true)"
rs_want_lines="${CI_CONTRACT_RULES_PIN%% rules*}"
if [ "$rs_rule_lines" != "$rs_want_lines" ]; then
  printf 'release gate shield ci contract: the summary claims %s rules but printed %s per-rule lines -- a rule that is not reported is a rule that did not run\n' "$rs_want_lines" "$rs_rule_lines" >&2
  exit 1
fi
printf 'release gate shield ci contract: %s per-rule lines reported, %s release-critical rule(s) confirmed by name\n' "$rs_rule_lines" "$rs_req_n"
printf '%s\n' "$rs_c_sum"
gate_literal_now="$(printf 'release gate fixtures: PASS (%s runs, %s bad)' "$RUNS" "$bad_mark")"
if [ "$gate_literal_now" != "$ci_gate_literal" ]; then
  printf 'release gate fixtures: FAIL (this script prints [%s] but ci.yml asserts [%s] -- the verdict and the only grep that reads it have drifted apart)\n' "$gate_literal_now" "$ci_gate_literal"
  exit 1
fi
# --- interpreter-vacuity self-test (round 11, TASK #247, item 2) ----------------------------
# The block that refuses an empty contract reader is the only thing standing between "Tools/ci-contract.py
# was replaced by something that prints nothing" and a green gate, and until this commit nothing proved it
# still worked. Rewriting that guard does not remove a summary check, it MAKES one, so the census rows for
# it (round 10) only prove the text is present; the round-10 comment that claimed to test the interpreter
# layer tested the wrong branch entirely (see the dated correction above the discovery loop). So the guard
# is now exercised by this run, from the inside: a CHILD harness is spawned with PATH front-loaded by a
# directory holding one stub `python3` that passes the version probe and then prints nothing, which is
# precisely the empty-reader shape. Four things must hold or this run refuses: the child exits nonzero, the
# child names the empty-reader refusal rather than dying somewhere else, the child does NOT print the
# certified verdict line (exact-line match, because the inventory quote line carries it as a substring),
# and the child's own toolchain line names the stub as its interpreter, which is what proves PATH was
# consulted at all rather than an absolute fallback.
# What this does NOT buy: a contract module that prints all 39 rule names and evaluates none of them is still
# indistinguishable from this position. Measured this round (probe p3f): rewriting the module's single
# `r.append((rid, bool(ok), detail))` line to `r.append((rid, True, detail))` and re-signing its witness leaves
# the whole run GREEN, this self-test line included, because the child still refuses for the right reason.
# That floor is the contract module's reviewer-witnessed status, which Docs/CI_GATES.md §5 already names; the
# self-test narrows the *empty output* shape, not the *fake output* shape.
# This is a census line, not an eighteenth fixture: ci.yml:126 greps `release gate fixtures: PASS (17 runs,
# 0 bad)` byte-for-byte, that workflow is byte-frozen this round, and a run_guard_case would move RUNS,
# FIXTURE_NAMES and the header count the fixture-census block cross-checks against them. So the count stays
# 17 and this adds one separately-reported line, which is the weaker of the two shapes in one specific way
# and the stronger in another: weaker because ci.yml greps only the fixtures literal, so nothing outside
# this file requires this line to appear; stronger because it runs the real script against the real guard
# instead of adding an eighteenth case to a fixture matrix that never reaches the contract step.
# Recursion is stopped by the `--interp-child` argument, not by an environment variable, deliberately: an
# env switch can be injected into a job without touching a tracked file, while an argument can only reach
# this script by editing the gate step at `ci.yml:121`, and that line is witnessed twice over -- measured
# this round in /private/tmp/rs-247-probe/r11: appending ` --interp-child` to it trips
# `sidecar mismatch: Tools/ci-workflow.sha256 does not verify the bytes on disk`, and re-signing that witness
# then trips `workflow identity: .github/workflows/ci.yml hashes to blob [b09bca11...] while
# Tools/release-contract.tsv pins [ab5080d1...]`. The run refused at those two layers before CI_ANCHOR_PIN,
# which pins the step line positions, was reached. The child also gets `RS_PY_OVERRIDE=` cleared, or an
# operator override would outrank PATH in the discovery order and the child would exercise a real
# interpreter instead of the stub; a run that has the override set is still green (probe case c4).
if [ "${1:-}" != "--interp-child" ]; then
  rs_iv_dir="$WORK/interp-stub"
  /bin/mkdir -p "$rs_iv_dir" 2>/dev/null || true
  if [ ! -d "$rs_iv_dir" ]; then
    printf 'release gate shield interpreter vacuity: %s could not be created, so the empty-reader guard cannot be exercised and this run refuses rather than certifying a check it did not run\n' "$rs_iv_dir" >&2
    exit 1
  fi
  /bin/cat > "$rs_iv_dir/python3" <<'RS_IV_STUB'
#!/bin/sh
case "$1" in
  -c) exit 0 ;;
  -V) printf 'Python 3.99.0 (stub)\n' ;;
esac
exit 0
RS_IV_STUB
  /bin/chmod 700 "$rs_iv_dir/python3" 2>/dev/null || true
  if [ ! -x "$rs_iv_dir/python3" ]; then
    printf 'release gate shield interpreter vacuity: %s is not executable, so the child would have found a real interpreter and proved nothing\n' "$rs_iv_dir/python3" >&2
    exit 1
  fi
  rs_iv_rc=0
  RS_PY_OVERRIDE= PATH="$rs_iv_dir:${PATH:-}" "${BASH:-/bin/bash}" "$SELF" --interp-child \
    > "$WORK/interp-child.out" 2> "$WORK/interp-child.err" || rs_iv_rc=$?
  if [ "$rs_iv_rc" = 0 ]; then
    printf 'release gate shield interpreter vacuity: a child harness whose python3 printed nothing exited 0, so the empty-reader guard no longer refuses and the contract layer can be silenced\n' >&2
    exit 1
  fi
  if ! /usr/bin/grep -qF 'the contract test exited 0 without printing a CI CONTRACT: PASS summary' "$WORK/interp-child.err"; then
    printf 'release gate shield interpreter vacuity: the stub-interpreter child exited %d without naming the empty-reader refusal, so it died for some other reason and the guard is still unproven\n' "$rs_iv_rc" >&2
    /bin/cat "$WORK/interp-child.err" >&2
    exit 1
  fi
  if /usr/bin/grep -qxF "$gate_literal_now" "$WORK/interp-child.out"; then
    printf 'release gate shield interpreter vacuity: the stub-interpreter child printed the certified verdict line, so a reader that produced no contract output still reached the gate literal\n' >&2
    exit 1
  fi
  if ! /usr/bin/grep -qF "python3 Python 3.99.0 (stub) at $rs_iv_dir/python3" "$WORK/interp-child.out"; then
    printf 'release gate shield interpreter vacuity: the child toolchain line does not name the stub as its interpreter, so PATH was not consulted and the child proved nothing about discovery order\n' >&2
    exit 1
  fi
  printf 'release gate shield interpreter vacuity: PASS (4 checks, child exit %d) -- a python3 that passes the version probe and then prints no contract output makes the child harness refuse by name, and it cannot reach the verdict line\n' "$rs_iv_rc"
fi
# Round 17 (TASK R17-D1): the live-options block near the top of this file reads the shell's options at
# entry, which #270 measured to be an entry-only promise (T270-F4, rows G6/G8): one option drop inserted
# below it left this script printing its PASS literal with the option gone, and a tautologised entry
# comparison (guard-tautology) did the same with every pinned fragment intact. This is the verdict-line
# half of the same claim. Every check below is a read or an effect measured on bash 3.2.57 on 2026-12-01
# (the census rows above carry the numbers, including why `shopt -q pipefail` is absent: bash 3.2 reports
# "invalid shell option name", so it would refuse a good tree). errexit is read but not effect-proved
# because no mid-script errexit oracle exists that does not itself abort the run. What it buys: options
# actually in force at the verdict are required, not merely in force at entry. What it does not buy: a
# coordinated edit of this block and of its rows, which stays the disclosed in-tree limit.
r17_opts=ok
case ":${SHELLOPTS:-}:" in *":pipefail:"*) ;; *) r17_opts="$r17_opts shelLOPTS-pipefail-off" ;; esac
if ! [[ -o pipefail ]]; then r17_opts="$r17_opts opttable-pipefail-off"; fi
if ! [[ -o errexit ]]; then r17_opts="$r17_opts opttable-errexit-off"; fi
if ! [[ -o nounset ]]; then r17_opts="$r17_opts opttable-nounset-off"; fi
if ( false | /bin/cat >/dev/null 2>&1 ); then r17_opts="$r17_opts pipefail-effect-off"; fi
if ( : "${r17_gate_unbound_option_probe}" ) 2>/dev/null; then r17_opts="$r17_opts nounset-effect-off"; fi
[ "$r17_opts" = ok ] \
  || { printf 'release gate shield verdict shell options: this script reached its PASS literal with SHELLOPTS=[%s] and verdict-time option disagreement(s) [%s], so an option the entry block proves at start was dropped between there and here -- errexit, nounset or pipefail stopped being in force partway through the run, and no verdict this script prints can be trusted\n' "${SHELLOPTS:-<unset>}" "$r17_opts" >&2; exit 1; }
printf 'release gate fixtures: PASS (%s runs, %s bad)\n' "$RUNS" "$bad_mark"
