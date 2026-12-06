#!/usr/bin/env python3
"""Outer verification boundary for the release gate (SEC-HYGIENE round 13, TASK #250).

WHAT THIS IS. Tools/test-release-gate.sh certifies the release gate from inside itself: a pinned line census
over its own text, sidecar digests verified with `sha256sum -c`, workflow blob ids obtained from `git
hash-object`, and a fixture matrix whose comparisons are shell variables in the same file. The round-12
adversarial matrix measured what that costs. One inserted awk line (p3-scanner-blind) made all 250 census rows
record counts without judging them; from there, deleting whole guard blocks, replacing the contract reader with
a canned printer, putting a fake `git` on PATH, or shipping the harness at mode 644 each produced the certified
PASS line with rc 0. This file answers that class from outside it. It is a different program, in a different
language, and it never reads the harness's PASS text as evidence. Its verdict comes from bytes it hashes
itself, structure it parses itself, and refusal it observes by EXECUTING the harness and the reader against
mutations it applies to throwaway copies. A mutation that is silently accepted is a FAIL here even when the
harness prints PASS -- and that inversion is the whole design, because every R12 blinding insertion works by
STOPPING refusals, so a suite of required refusals turns red when a guard is neutered.

WHAT THIS TRUSTS.   The bytes under --root. The interpreter running this file (name, version and resolved
real path are printed, and --require-interpreter turns that into a checked proposition). The absolute tool paths
in RUNNER_PATHS, asserted to exist rather than assumed. ONE out-of-band value: the gate-surface digest supplied
by ci.yml. HONEST LIMIT, stated rather than hidden: on a personal repository that digest lives in a repository
Variable administered by the same account that can push, so it is out-of-band to the tree, NOT an independent
trust root; an environment-scoped variable behind tag/branch rulesets is the stronger tier, and the seam for it
is the single step-env key the gate step reads.
WHAT THIS VERIFIES.  Git blob ids computed in Python (no `git` process) for both workflows, the harness, the
reader and the contract table; sha256 computed in Python (no `shasum`, no `sha256sum`) for all five sidecar
witnesses, including their shape; the harness's on-disk mode together with the exec-form invocation ci.yml
uses; the gate/assert/golden wiring AND this boundary's own entry point re-derived by this file's own workflow
parser (whole step bodies, step env, interpreter path, exit-status propagation, and the ci.yml for-list against
the file set this program hashes); the contract reader answering differently after five targeted workflow
mutations; the probe table's own integrity; and every mutation in Tools/gate-probes.tsv, which must be refused.
WHAT THIS CANNOT PROVE.  Its own bytes against a forged anchor: an attacker who rewrites this file AND can set
the repository Variable can print any verdict, which is exactly why the digest is printed for pinning, why
ci.yml compares it fail-closed with a second mechanism (its own shell loop), and why the residual is trust in
the reviewer and in the out-of-band value. Nor can it detect a coordinated rewrite of
Tools/release-contract.tsv plus the five sidecars plus the constants below: every in-tree expectation is data a
write-access attacker controls. It does not run the Swift suites, build anything, or touch GitHub; a PASS here
is not CI evidence.

USAGE.  python3 Tools/verify-gate.py [--root DIR] [--logs DIR] [--structure-only] [--only id,id]
        [--expect-integrity SHA256] [--require-interpreter PATH] [--list-probes]
EXIT.   0 all checks passed. 1 at least one check failed. 2 this program could not evaluate (bad --root,
        missing input, interpreter too old, interpreter not the one named by --require-interpreter) -- an
        unavailable requirement is a refusal, never a warning.
"""

import argparse
import hashlib
import os
import re
import shutil
import stat
import subprocess
import sys
import time

# ---------------------------------------------------------------- names, literals, expectations
# Deliberately NOT read from Tools/release-contract.tsv. The reader under test takes its expectations from
# that table; if this file took them from the same place the two would agree by construction. V-A5 requires
# the two sources to state the same value, so a single edited row now shows up as a disagreement.
ROOT_DEFAULT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
HARNESS = "Tools/test-release-gate.sh"
READER = "Tools/ci-contract.py"
TABLE = "Tools/release-contract.tsv"
PROBES = "Tools/gate-probes.tsv"
CIYML = ".github/workflows/ci.yml"
RELYML = ".github/workflows/release.yml"
SELF = "Tools/verify-gate.py"
GATE_LIT = "release gate fixtures: PASS (17 runs, 0 bad)"
READER_PASS = "CI CONTRACT: PASS"
READER_SUMMARY = "CI CONTRACT: PASS (39 rules, 0 bad)"
VERIFIER_PASS = "gate outer verifier: PASS"
# Round 14, the other half of finding F1. The job reads exactly ONE line shape out of the combined log, and a
# complete top-level run is the only thing allowed to print it: round-13 used an unanchored substring needle,
# which this program's own diagnostics satisfy because they quote the literal to explain what they checked.
# One source of truth here feeds BOTH the ci.yml assert body pinned in EXPECT and the self-audit in group B5,
# so the shell-side needle and the audit can never drift apart. Editing either one breaks the other rule.
CI_NEEDLE_ERE = r"^gate outer verifier: PASS \([0-9]+ checks, 0 bad\)$"
NEEDLE_RE = re.compile(r"^gate outer verifier: PASS \(\d+ checks, 0 bad\)$")
# A run that skipped part of the suite, or that judged a throwaway copy instead of the tree ci.yml hashes,
# states that in its own verdict line, so no child or flag-reduced output can be read as the job's verdict.
NESTED_SUFFIX = " [nested: judged a throwaway copy, not the tree this workflow checks out]"
PARTIAL_VERDICT = "gate outer verifier: INCONCLUSIVE"
WITNESSES = (
    ("Tools/test-release-gate.sha256", HARNESS),
    ("Tools/ci-contract.sha256", READER),
    ("Tools/release-contract.sha256", TABLE),
    ("Tools/ci-workflow.sha256", CIYML),
    ("Tools/release-workflow.sha256", RELYML),
)
BLOB_KEYS = ((CIYML, "ci_blob"), (RELYML, "rel_blob"))
IDENTITY_FILES = (CIYML, RELYML, HARNESS, READER, TABLE)
# R17-E1 (T1-b): the conformance pair is the program the platform-conformance job runs and greps its
# verdict out of, and no witness sidecar describes it, so it joins the required inputs here and the
# anchored surface below.
CONFORMANCE_PAIR = ("Tests/Conformance/run-conformance.sh", "Tests/Conformance/conformance.py")
REQUIRED_INPUTS = IDENTITY_FILES + tuple(w for w, _ in WITNESSES) + (PROBES, SELF) + CONFORMANCE_PAIR
# Everything the OUT-OF-BAND anchor has to cover: the programs that decide, the workflows that run them,
# and the five witnesses that describe the other files. Round 13 anchored only sha256(SELF || PROBES), which
# round-13 acceptance showed leaves the entry point itself (ci.yml) and both workflows free to be edited while
# the pinned digest still matched. Order is part of the digest and must equal the ci.yml for-list (V-A7
# ci-gate-surface-list), because that shell loop is the second mechanism computing the same value.
# R17-E1 (T1-b) appends CONFORMANCE_PAIR. #265a case A01 forged Tests/Conformance/run-conformance.sh and
# nothing in the tree or the anchor hashed its bytes, which is the residual §9.7 states and §9.9 item 2
# leaves open. Measured ceiling, restated here so it is not oversold: anchor-tier detection only (row
# anchor-covers-conformance-body), nothing for the continue-on-error class.
GATE_SURFACE = (SELF, PROBES, CIYML, RELYML) + tuple(w for w, _ in WITNESSES) + CONFORMANCE_PAIR
# The harness invokes these by absolute path (round 10/11 measurement). All exist on ubuntu-24.04 and on this
# host; if one is missing the harness silently loses a guard, so an absent path is a refusal here.
# Round 14 adds /usr/bin/python3 (the gate step's interpreter, so that `python3` on PATH stops being an
# assumption) and /usr/bin/cut (used by the shell-side digest pipeline).
RUNNER_PATHS = ("/bin/bash", "/bin/cat", "/bin/chmod", "/bin/cp", "/bin/mkdir", "/bin/rm", "/bin/sleep",
                "/usr/bin/awk", "/usr/bin/grep", "/usr/bin/head", "/usr/bin/sed", "/usr/bin/tr",
                "/usr/bin/wc", "/usr/bin/find", "/usr/bin/python3", "/usr/bin/cut")
# The shell-side half of the anchor hashes with one of these, tried in order, each named by absolute path.
# /usr/bin/sha256sum is GNU coreutils (the runner); /sbin/sha256sum is the same output shape shipped by macOS,
# which is why this host can execute the ci.yml step form at all. Neither is resolved through PATH, so a
# workspace stub cannot impersonate it, and a run where NO candidate is executable is a refusal below.
SHA_TOOLS = ("/usr/bin/sha256sum", "/sbin/sha256sum")

# (this file's own proposition id, the rule id Tools/ci-contract.py owns for the same property)
CRITICAL_RULES = (
    ("ci-gate-step-name", "ci-gate-step-exists"),
    ("ci-gate-run-exact", "ci-gate-step-tees-log"),
    ("ci-gate-pipefail", "ci-gate-step-pipefail"),
    ("ci-gate-no-if", "ci-gate-step-runs"),
    ("ci-gate-no-coe", "ci-gate-step-strict"),
    ("ci-assert-step-name", "ci-assert-step-exists"),
    ("ci-assert-grep-exact", "ci-assert-literal-exact"),
    ("ci-assert-after-gate", "ci-assert-after-gate"),
    ("ci-assert-no-soft", "ci-assert-step-hard"),
    ("ci-golden-step-name", "ci-golden-step-exists"),
    ("ci-golden-after-gate", "ci-golden-after-gate"),
    ("ci-toolchain-python", "ci-toolchain-gates-python"),
    ("rel-tag-guard", "rel-tag-guard"),
    ("rel-publish-no-coe", "rel-publish-step-strict"),
)
# Round 13 (TASK #250, item 4/5): wiring of THIS boundary, reported separately from CRITICAL_RULES because
# Tools/ci-contract.py has no rule for it and the contract's rule census is pinned at 39 -- adding a rule to
# the reader would move that literal and every probe anchored on it. An assertion here cannot be satisfied by
# harness PASS text: it reads ci.yml's bytes with this file's own parser.
# Round 14 (TASK #260) widens this group from four rules to nine. Round-13 acceptance proved that the four
# original ones were not enough: the step could keep its name, keep an exact-matching invocation line and
# still be unable to fail a job, because nothing pinned the REST of the body (no `set -euo pipefail`), the
# shape of the assert (an unanchored substring grep the verifier's own diagnostics satisfy), how the anchor
# reached the command line (interpolated `${{ }}` instead of step env), or which interpreter ran (bare
# `python3`). Every rule below is a proposition about bytes in ci.yml, not about counts.
WIRING_RULES = (
    "ci-verifier-step-name",
    "ci-verifier-body-exact",
    "ci-verifier-no-soft",
    "ci-verifier-assert-exact",
    "ci-verifier-assert-body-exact",
    "ci-verifier-anchor-env",
    "ci-verifier-abs-interpreter",
    "ci-verifier-status-propagated",
    "ci-gate-surface-list",
)
# R12's p5 class attacked the trigger block itself while leaving the job condition in place. The reader owns no
# rule for it, so this is its own group instead of CRITICAL_RULES (which must stay at 14 pairs because the
# contract's 39-rule census is pinned) and instead of WIRING_RULES (which is about this boundary's steps).
TRIGGER_RULES = ("rel-trigger-tag-only",)
# The shell-side half of the anchor, spelled once here so the pinned step body and the ci-verifier-anchor-env
# rule cannot drift apart, and so no `%`-formatting collides with the printf format inside it.
VERIFIER_ANCHOR_CMP = ('test "$(printf \'%s\\n\' "$manifest" | "$sha" | /usr/bin/cut -d\' \' -f1)" = '
                       '"$GATE_VERIFIER_SHA256"')
EXPECT = {
    "conformance_job": "platform-conformance",
    "gate_step": "Run release gate fixtures",
    "assert_step": "Assert the release gate verdict",
    "golden_step": "Assert the golden corpus is unchanged",
    "toolchain_step": "Record toolchain",
    "gate_run": './Tools/test-release-gate.sh 2>&1 | tee -a "$RUNNER_TEMP/conformance.log"',
    "gate_command": "./Tools/test-release-gate.sh",
    "gate_pipefail": "set -euo pipefail",
    "assert_grep": "grep -qxF '%s' \"$RUNNER_TEMP/conformance.log\"" % GATE_LIT,
    "toolchain_guard": "sys.version_info >= (3, 10)",
    # R18-C (handoff H2). Before this commit the platform-conformance job grepped ONE ABI line out of the
    # conformance log, so the StudioCore C ABI verdict -- the line Tests/Conformance/ABI/core_smoke.c prints --
    # was certified by nothing: deleting the final statement of the entry script left the job green (round 13's
    # MC5b measured exactly that shape, and the only witness of it was the out-of-band anchor). Two things are
    # pinned now: the entry point must actually compile and execute BOTH ABI translation units, and the assert
    # step must name BOTH verdict lines. Pinning the whole ordered body, as the verifier step above does, is
    # what makes "one needle quietly removed" a refusal instead of a smaller green run.
    "conformance_run_step": "Run conformance gate",
    "conformance_assert_step": "Assert the conformance verdicts",
    "conformance_run_stmts": (
        'set -euo pipefail',
        './Tests/Conformance/run-conformance.sh 2>&1 | tee "$RUNNER_TEMP/conformance.log"',
    ),
    "conformance_assert_stmts": (
        'set -euo pipefail',
        "grep -qx 'R1 conformance: PASS' \"$RUNNER_TEMP/conformance.log\"",
        "grep -qx 'studioscore abi=1 status_count=20 error_codes=20' \"$RUNNER_TEMP/conformance.log\" "
        "&& grep -qx 'studioscore core_abi=1 status_count=7' \"$RUNNER_TEMP/conformance.log\"",
    ),
    # The entry point's five structural requirements, spelled here so V-A11 reads them off the same bytes the
    # job runs. Tests/Conformance/run-conformance.sh is a required input and a gate-surface member, so this file
    # can always see it; the last statement is pinned because "runs both" and "runs both, last one first" are
    # different claims, and only the second survives someone reordering the block.
    "conformance_entry": "Tests/Conformance/run-conformance.sh",
    "conformance_entry_units": ("abi_smoke.c", "core_smoke.c"),
    "conformance_entry_runs": ("\"$WORK/abi_smoke\"", "\"$WORK/core_smoke\""),
    "conformance_entry_program": "Tests/Conformance/conformance.py",
    "verifier_step": "Run the outer gate verifier",
    "verifier_assert_step": "Assert the outer gate verifier verdict",
    # Round 14: the WHOLE ordered body is pinned, not one line of it. Round-13 acceptance deleted `set -euo
    # pipefail` from this step and the job stayed green; a single-line expectation could not see that.
    "verifier_stmts": (
        'set -euo pipefail',
        'sha=""; for c in /usr/bin/sha256sum /sbin/sha256sum; do if [ -x "$c" ]; then sha="$c"; break; fi; done',
        'test -n "$sha"',
        'manifest="$(for f in Tools/verify-gate.py Tools/gate-probes.tsv .github/workflows/ci.yml .github/workflows/release.yml Tools/test-release-gate.sha256 Tools/ci-contract.sha256 Tools/release-contract.sha256 Tools/ci-workflow.sha256 Tools/release-workflow.sha256 Tests/Conformance/run-conformance.sh Tests/Conformance/conformance.py; do printf \'%s  %s\\n\' "$("$sha" "$f" | /usr/bin/cut -d\' \' -f1)" "$f"; done)"',
        # Round 14 (TASK #263, AC-TIER): the three statements below are what makes "refused to run" a
        # different observable from "ran and found N bad". #265a measured 8 of 9 labelled RED rows showing
        # this step exit 1 with zero bytes, because the bare anchor `test` below was the first thing that
        # could fail. They are pinned in order, so deleting the disclosure -- or re-ordering it behind the
        # comparison, which is the edit that would restore the silence -- is a named V-A7 refusal.
        'have="$(printf \'%s\\n\' "$manifest" | "$sha" | /usr/bin/cut -d\' \' -f1)"',
        'if [ "$have" = "${GATE_VERIFIER_SHA256:-}" ]; then anchor_state="MATCH - the verifier below is the deciding step"; else anchor_state="MISMATCH - the verifier REFUSED TO RUN, this job is red before any rule was evaluated"; fi',
        'printf \'gate boundary anchor: %s\\n\' "$anchor_state" > "$RUNNER_TEMP/verifier.log"',
        'printf \'gate boundary anchor: %s (this tree hashes to %s, the out-of-band Variable holds [%s])\\n\' "$anchor_state" "$have" "${GATE_VERIFIER_SHA256:-<unset>}" | tee -a "$RUNNER_TEMP/conformance.log"',
        VERIFIER_ANCHOR_CMP,
        'rc=0; /usr/bin/python3 Tools/verify-gate.py --expect-integrity "$GATE_VERIFIER_SHA256" --require-interpreter /usr/bin/python3 > "$RUNNER_TEMP/verifier.log" 2>&1 || rc=$?',
        '/bin/cat "$RUNNER_TEMP/verifier.log" | tee -a "$RUNNER_TEMP/conformance.log"',
        'exit $rc',
    ),
    "verifier_assert_stmts": (
        'set -euo pipefail',
        "grep -qE '%s' \"$RUNNER_TEMP/verifier.log\"" % CI_NEEDLE_ERE,
        # Round 14 (TASK #263, AC-ASSERT): two changes, both behavioural. The target moves from
        # conformance.log -- which four steps write, so a verdict line anybody put there satisfied it
        # (#265a case A02) -- to the verifier's own log, which the step above truncates before the
        # verifier speaks. And `grep -qE` alone only means "at least one": #265a measured needle
        # multiplicities of 2 and 4 staying green. The count test makes exactly-one a requirement.
        "test \"$(grep -cE '%s' \"$RUNNER_TEMP/verifier.log\")\" = 1" % CI_NEEDLE_ERE,
    ),
    # The anchor must arrive as a step environment variable. Interpolated into the command line it becomes an
    # attacker-controlled word: `${{ }}` is expanded before the shell runs, so a Variable holding `x; curl …`,
    # or an empty value that turns `--expect-integrity ""` into a flagless run, is written straight into the
    # script text. As env it can only ever be data.
    "verifier_env_key": "GATE_VERIFIER_SHA256",
    "verifier_env_value": "${{ vars.GATE_VERIFIER_SHA256 }}",
    "verifier_needle_re": '^gate outer verifier: PASS \\([0-9]+ checks, 0 bad\\)$',
    "rel_tag_guard": "startsWith(github.ref, 'refs/tags/v')",
    "rel_tags_trigger": "    tags: ['v*']",
    "rel_publish_step": "Publish",
    "soft_tokens": ("|| true", "&& true", "; true"),
}
REL_TAG_GUARD_LINE = "      ${{ always() && !cancelled() && startsWith(github.ref, 'refs/tags/v')"
PROBE_COLUMNS = ("id", "kind", "target", "op", "anchor", "payload", "env", "seal",
                 "expect_rc", "expect_token", "absent_token", "class", "capability")
PROBE_OPS = ("none", "insert-before", "insert-after", "delete-lines", "replace-lines", "write-file",
             "append-line", "chmod", "delete-file", "delete-sidecars", "env-only", "path-stub", "git-shim",
             "git-shim-tamper", "no-python-path")
PROBE_KINDS = ("harness", "reader", "verifier", "exec", "open")
# Pinned from the table that ships with this commit: exact ordered ids, so deleting or renaming a row is a
# refusal rather than a quiet loss of coverage, and the R12 classes that must each keep at least one row.
PROBE_IDS_PIN = (
    "git-shim-hidden-workflow-tamper", "census-pin-value-lied", "census-unpinned-exit-added", "census-row-total-lied", "witness-signed-lie", "witness-emptied", "witness-lie-detected-out-of-band", "witness-file-deleted", "sidecars-all-deleted", "reader-canned-faithful", "reader-right-shape-wrong-names", "reader-truncated", "reader-empty-but-green", "release-strict-flag-removed", "release-tag-guard-removed", "release-trigger-branch-push", "override-missing", "override-not-an-interpreter", "override-real-interpreter", "stub-python-on-path", "harness-mode-644-exec-form", "harness-mode-644-detected", "gate-step-made-conditional", "assert-grep-deleted", "ci-verifier-step-unwired", "ci-verifier-anchor-removed", "ci-verifier-pipefail-deleted", "harness-entry-pipefail-deleted", "late-pipefail-verdict", "late-nounset-verdict", "late-errexit-verdict", "letter-e-verdict", "letter-u-verdict", "letter-a-generic", "trap-exit0-single-verdict", "trap-exit0-double-verdict", "ci-verifier-step-continue-on-error", "ci-verifier-assert-continue-on-error", "ci-verifier-assert-unanchored", "ci-verifier-path-python", "ci-verifier-anchor-interpolated", "ci-gate-surface-narrowed", "conformance-entry-narrowed", "gate-surface-set-narrowed", "conformance-input-deleted", "anchor-covers-conformance-body", "conformance-entry-core-unrun", "conformance-needle-deleted", "ci-verifier-status-swallowed", "anchor-covers-harness-body", "verifier-unknown-switch", "verifier-oracle-switch-retired", "xw-second-reader-deleted", "empty-reader-guard-deleted", "rules-count-pin-deleted", "verifier-green-control", "probe-row-deleted", "probe-table-emptied", "probe-anchor-staled", "probe-table-absent", "open-ivc-message-blind", "open-self-replacement", "open-census-prose-blind", "open-witness-loop-deleted",
)
PROBE_CLASSES_PIN = (
    "p4g-fakegit", "p3-scanner-blind", "s4-witness-blind", "s1-del-witness", "required-input-absent", "s2-del-sidecars", "p2-stub-signed", "p3-msg-blind", "p2-p3f-repro", "s3-inject-release", "p5-quoted-blinded", "override-missing", "p3-ivc-blind", "m1-mode644", "gate-step-skippable", "assert-blind", "verifier-unwired", "anchor-removed", "entry-pipefail", "step-continue-on-error", "assert-continue-on-error", "unanchored-needle", "path-interpreter", "anchor-interpolated", "surface-narrowed", "status-swallowed", "anchor-transitive-harness", "anchor-transitive-conformance", "conformance-entry-blind", "switch-disclosure", "s1b-xwdel", "p3f-guarddel", "p3g-strip", "control-green", "probe-table-tamper", "p3-ivc-lie2", "self-replacement", "p3-class-blind", "s4-loop-deleted",
)
HARNESS_TIMEOUT = 900
NEST_ENV = "R13_NESTED"
# A probe row that sets this gets the PARENT's own gate-surface digest handed to its nested run as
# --expect-integrity. That is what turns round-13's C2 (an inert statement inserted into the harness, every
# witness re-signed) into a measured refusal instead of a claim in a comment: the child must reject the tree it
# is shown even though every in-tree witness agrees with it. The value comes from gate_surface_digest(root)
# here, never from a string stored in the table, so the digest keeps exactly one in-tree producer.
ANCHOR_ENV = "R13_ANCHOR_PINNED"
# Round 14, finding F9's "four classes never executed". A pinned class has to be evidenced by SOMETHING that
# actually ran, and V-E0 measures which kind of evidence each class has:
#   * an executed mutation row (the normal case), or
#   * an in-process detector named here, whose check ids V-E0 requires to have printed in this run, or
#   * a declared residual, whose reason V-E0 prints on every run and which must also carry a kind=open row.
# Anything else is a refusal. The point is that "we cover this class" stops being prose in a comment and
# becomes an accounting this program fails when it cannot pass.
CLASS_DETECTORS = {
    "p3-ivc-lie2": ("V-C1 interpreter identity", "V-C2 identity lie oracle"),
}
CLASS_RESIDUAL = {
    "self-replacement": "the judge cannot be its own witness. Mitigation, not detection: ci.yml compares an "
                        "out-of-band digest over the eleven-file gate surface with a second mechanism (its own "
                        "shell loop), and a repository Variable is out-of-band to the tree rather than an "
                        "independent trust root.",
    "p3-class-blind": "no refusal is available here on purpose: this boundary reads no harness prose as a "
                      "guarantee, so rewording a census sentence changes nothing. The load-bearing evidence for "
                      "the census is the three executed census-* rows.",
    "s4-loop-deleted": "deleting the harness witness loop trips the harness's own text census before the loop "
                       "matters, so no single row can reach the property. The same bytes are verified "
                       "independently by V-A2 with hashlib (row witness-lie-detected-out-of-band), which is why "
                       "the loop is redundant rather than unprotected.",
}


# ---------------------------------------------------------------- byte helpers
def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def blob_id(data):
    """git's blob id, computed here so a `git` on PATH cannot supply it (row r13-fake-git-shim)."""
    return hashlib.sha1(b"blob %d\0" % len(data) + data).hexdigest()


def read_bytes(path):
    with open(path, "rb") as fh:
        return fh.read()


def write_bytes(path, data):
    """Rewrite a file without disturbing its mode. os.replace would otherwise install the temp file's 0644,
    and a scratch harness that lost its execute bit fails for the wrong reason (measured: PermissionError 13,
    which is exactly the m1-mode644 signal this round is meant to produce deliberately, not accidentally)."""
    tmp = path + ".r13tmp"
    mode = stat.S_IMODE(os.stat(path).st_mode) if os.path.exists(path) else 0o644
    with open(tmp, "wb") as fh:
        fh.write(data)
    os.chmod(tmp, mode)
    os.replace(tmp, path)


def lines_of(data):
    return data.split(b"\n")


def join_lines(lines):
    return b"\n".join(lines)


def unesc(field):
    """Reverse of the table escaping: \\\\ \\t \\n. A '-' field means 'nothing'."""
    if field == "-":
        return ""
    out, i = [], 0
    while i < len(field):
        if field[i] == "\\" and i + 1 < len(field):
            n = field[i + 1]
            if n == "t":
                out.append("\t"); i += 2; continue
            if n == "n":
                out.append("\n"); i += 2; continue
            if n == "\\":
                out.append("\\"); i += 2; continue
        out.append(field[i]); i += 1
    return "".join(out)


def esc(text):
    return text.replace("\\", "\\\\").replace("\t", "\\t").replace("\n", "\\n")


def blob_of(root, rel):
    return blob_id(read_bytes(os.path.join(root, rel)))


def digest_of(root, rel):
    return sha256_bytes(read_bytes(os.path.join(root, rel)))


def manifest_text(root):
    """The exact bytes the anchor hashes: one `sha256sum`-shaped line per GATE_SURFACE member, in order,
    `<hex><space><space><repo-relative path>` plus a newline. This is deliberately the same shape the witness
    sidecars already use, so the shell loop in ci.yml and this function produce one value from two
    programs -- which is what round 13's `cat SELF PROBES | sha256sum` could not do, because the pair digest
    covered two files out of the nine that decided the verdict then, eleven now."""
    return b"".join(("%s  %s\n" % (digest_of(root, rel), rel)).encode("utf-8") for rel in GATE_SURFACE)


def gate_surface_digest(root):
    """sha256 of manifest_text(root). Reproduce out of band with:

      (cd ROOT && sha=""; for c in /usr/bin/sha256sum /sbin/sha256sum; do \\
           if [ -x "$c" ]; then sha="$c"; break; fi; done; \\
        for f in Tools/verify-gate.py Tools/gate-probes.tsv .github/workflows/ci.yml \\
                 .github/workflows/release.yml Tools/test-release-gate.sha256 \\
                 Tools/ci-contract.sha256 Tools/release-contract.sha256 \\
                 Tools/ci-workflow.sha256 Tools/release-workflow.sha256 \\
                 Tests/Conformance/run-conformance.sh Tests/Conformance/conformance.py; do \\
          printf '%s  %s\\n' "$("$sha" "$f" | cut -d' ' -f1)" "$f"; done | "$sha" | cut -d' ' -f1)

    which is the ci.yml step body itself, so the value published for vars.GATE_VERIFIER_SHA256 is produced by
    the mechanism that consumes it and checked by a different one (this function, hashing in-process)."""
    return sha256_bytes(manifest_text(root))



def scratch_parent():
    return "/private/tmp" if os.path.isdir("/private/tmp") else "/tmp"


def copy_seed_tree(src_root, dst_root):
    """Copy what the harness, the reader and the anchor need: Tools/, .github/ and the two files on
    GATE_SURFACE from Tests/Conformance/. Measured at this head, that subset alone reproduces the green run
    (rc 0, 33 lines, 17 ok, literal once, 0 stderr bytes, ~5 s), so no build source is carried into the
    scratch tree and each probe copy still costs well under a megabyte. Since T1-b the pair cannot be left
    out: it is a required input now, so a seed tree without it would refuse on the missing file before any
    row could test its own mutation."""
    os.makedirs(dst_root)
    for rel in ("Tools", ".github"):
        shutil.copytree(os.path.join(src_root, rel), os.path.join(dst_root, rel), symlinks=True)
    for rel in CONFORMANCE_PAIR:
        dst = os.path.join(dst_root, rel)
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        shutil.copy2(os.path.join(src_root, rel), dst)


# ---------------------------------------------------------------- workflow structure, parsed here
def parse_steps(lines):
    """A deliberately small GitHub-Actions step reader: job, step name, `if:`, `continue-on-error:`, the
    step's own `env:` mappings, the executable statements of a `run: |` body, and line numbers. Indentation is
    this repository's own (jobs at 2, steps at 6, step keys at 8, body at 10). It is not a general YAML parser,
    and that is the point: it shares no code with Tools/ci-contract.py, so agreement between the two is
    evidence rather than tautology. Round 14 added `env:` because the anchor now reaches the gate step as a
    variable instead of as interpolated text, and a rule that cannot see the env block cannot tell the two."""
    steps, job, cur, in_body, in_env = [], None, None, False, False
    for idx, raw in enumerate(lines, 1):
        line = raw.decode("utf-8", "replace")
        if line.startswith("  ") and not line.startswith("   ") and line.rstrip().endswith(":"):
            job = line.strip()[:-1]
            cur, in_body, in_env = None, False, False
            continue
        stripped = line.strip()
        if line.startswith("      - "):
            cur = {"job": job, "line": idx, "name": "", "if": "", "coe": "", "env": {}, "body": []}
            steps.append(cur)
            in_body = in_env = False
            if stripped.startswith("- name:"):
                cur["name"] = stripped[len("- name:"):].strip()
            continue
        if cur is None:
            continue
        if in_body:
            if line.startswith("          "):
                cur["body"].append(stripped)
                continue
            in_body = False
        if in_env:
            if line.startswith("          ") and ":" in stripped:
                key, _, value = stripped.partition(":")
                cur["env"][key.strip()] = value.strip()
                continue
            in_env = False
        if stripped.startswith("- name:"):
            cur["name"] = stripped[len("- name:"):].strip()
        elif stripped.startswith("if:"):
            cur["if"] = stripped[3:].strip()
        elif stripped.startswith("continue-on-error:"):
            cur["coe"] = stripped[len("continue-on-error:"):].strip()
        elif line.startswith("        env:"):
            in_env = True
        elif stripped.startswith("run:"):
            in_body = True
    return steps


def live_statements(step):
    return [s for s in step["body"] if s and not s.startswith("#") and s != ":"]


def steps_named(steps, name, job=None):
    return [s for s in steps if s["name"] == name and (job is None or s["job"] == job)]


def live_lines(path):
    """Non-blank, non-comment statements of a shell script, in order, leading whitespace removed. Comments are
    excluded because the entry point documents itself heavily, and a check that counted comments would refuse a
    maintainer for adding prose."""
    out = []
    for raw in read_bytes(path).decode("utf-8", "replace").split("\n"):
        t = raw.strip()
        if t and not t.startswith("#"):
            out.append(t)
    return out


def conformance_entry_assessment(root):
    """(ok, detail) for V-A11: does the script the job runs actually certify both C ABIs?"""
    rel = EXPECT["conformance_entry"]
    live = live_lines(os.path.join(root, rel))
    bad = []
    for unit in EXPECT["conformance_entry_units"]:
        if not any(unit in l for l in live):
            bad.append("%s is never compiled" % unit)
    for stmt in EXPECT["conformance_entry_runs"]:
        if stmt not in live:
            bad.append("%s is never executed as a statement of its own" % stmt)
    if live and live[-1] != EXPECT["conformance_entry_runs"][-1]:
        bad.append("the last live statement is %r, not %r"
                   % (live[-1], EXPECT["conformance_entry_runs"][-1]))
    if not any(EXPECT["conformance_entry_program"] in l for l in live):
        bad.append("%s is never invoked" % EXPECT["conformance_entry_program"])
    detail = ("%d live statement line(s), last=%r; both ABI units are compiled and executed and the "
              "header conformance program runs" % (len(live), live[-1] if live else ""))
    if bad:
        detail = "%d live statement line(s), last=%r; %s" % (
            len(live), live[-1] if live else "", "; ".join(bad))
    return (not bad), detail


def propositions(root):
    """Independent re-derivation of the release-critical wiring. Returns {prop_id: (bool, detail)}."""
    ci = parse_steps(lines_of(read_bytes(os.path.join(root, CIYML))))
    rel = parse_steps(lines_of(read_bytes(os.path.join(root, RELYML))))
    rel_lines = lines_of(read_bytes(os.path.join(root, RELYML)))
    res = {}

    def put(pid, ok, detail):
        res[pid] = (bool(ok), detail)

    gate = steps_named(ci, EXPECT["gate_step"], EXPECT["conformance_job"])
    put("ci-gate-step-name", len(gate) == 1, "%d step(s) named %r in job %r"
        % (len(gate), EXPECT["gate_step"], EXPECT["conformance_job"]))
    if not gate:
        for pid, _ in CRITICAL_RULES:
            res.setdefault(pid, (False, "no gate step to evaluate"))
        return res
    g = gate[0]
    glive = live_statements(g)
    put("ci-gate-run-exact", any(l == EXPECT["gate_run"] for l in glive),
        "gate step body is %s" % glive)
    put("ci-gate-pipefail", any(l == EXPECT["gate_pipefail"] for l in glive),
        "no bare %r in %s" % (EXPECT["gate_pipefail"], glive))
    put("ci-gate-no-if", not g["if"], "step if=%r" % g["if"])
    put("ci-gate-no-coe", g["coe"] != "true", "step continue-on-error=%r" % g["coe"])

    ast = steps_named(ci, EXPECT["assert_step"], EXPECT["conformance_job"])
    put("ci-assert-step-name", len(ast) == 1, "%d step(s) named %r" % (len(ast), EXPECT["assert_step"]))
    for pid, ok, detail in (
            ("ci-assert-grep-exact", False, "no assert step"),
            ("ci-assert-after-gate", False, "no assert step"),
            ("ci-assert-no-soft", False, "no assert step")):
        res.setdefault(pid, (ok, detail))
    if ast:
        a = ast[0]
        alive = live_statements(a)
        put("ci-assert-grep-exact", sum(1 for l in alive if l == EXPECT["assert_grep"]) == 1,
            "assert step body is %s" % alive)
        put("ci-assert-after-gate", a["line"] > g["line"],
            "assert at line %d, gate at line %d" % (a["line"], g["line"]))
        put("ci-assert-no-soft", not any(t in l for l in alive for t in EXPECT["soft_tokens"]),
            "soft-fail token in an asserting body")

    gold = steps_named(ci, EXPECT["golden_step"], EXPECT["conformance_job"])
    put("ci-golden-step-name", len(gold) == 1, "%d step(s) named %r" % (len(gold), EXPECT["golden_step"]))
    put("ci-golden-after-gate", bool(gold) and gold[0]["line"] > g["line"],
        "golden at line %s, gate at line %d" % (gold[0]["line"] if gold else "absent", g["line"]))

    tool = steps_named(ci, EXPECT["toolchain_step"], EXPECT["conformance_job"])
    put("ci-toolchain-python", bool(tool)
        and any(EXPECT["toolchain_guard"] in l for l in live_statements(tool[0])),
        "the %r step must assert %r, because the contract layer needs an interpreter"
        % (EXPECT["toolchain_step"], EXPECT["toolchain_guard"]))

    # R18-C (handoff H2): the conformance pair's wiring, spelled the same way the verifier step above is. The
    # run step must be unconditional, must not be allow-failure, and must carry exactly the pinned body; the
    # assert step must follow it, must be hard, and must carry BOTH ABI needles as one pinned statement. This
    # is the in-tree half of "the StudioCore C ABI verdict was certified": the structural check below reads the
    # script, this one reads the job that greps it.
    crun = steps_named(ci, EXPECT["conformance_run_step"], EXPECT["conformance_job"])
    crive = live_statements(crun[0]) if crun else []
    put("ci-conformance-run-exact", len(crun) == 1 and tuple(crive) == EXPECT["conformance_run_stmts"]
        and not crun[0]["if"] and crun[0]["coe"] != "true"
        and not any(t in l for l in crive for t in EXPECT["soft_tokens"]),
        "%d step(s) named %r in job %r, body=%s if=%r continue-on-error=%r"
        % (len(crun), EXPECT["conformance_run_step"], EXPECT["conformance_job"], crive,
           crun[0]["if"] if crun else "absent", crun[0]["coe"] if crun else "absent"))
    ca = steps_named(ci, EXPECT["conformance_assert_step"], EXPECT["conformance_job"])
    calive = live_statements(ca[0]) if ca else []
    put("ci-conformance-assert-exact", len(ca) == 1 and tuple(calive) == EXPECT["conformance_assert_stmts"]
        and bool(crun) and ca[0]["line"] > crun[0]["line"]
        and not ca[0]["if"] and ca[0]["coe"] != "true"
        and not any(t in l for l in calive for t in EXPECT["soft_tokens"]),
        "%d step(s) named %r, body=%s at line %s (run step at line %s) if=%r continue-on-error=%r -- the body "
        "is pinned whole, so removing either ABI needle is a refusal and not a smaller green run"
        % (len(ca), EXPECT["conformance_assert_step"], calive, ca[0]["line"] if ca else "absent",
           crun[0]["line"] if crun else "absent", ca[0]["if"] if ca else "absent",
           ca[0]["coe"] if ca else "absent"))

    # This boundary's own CI wiring (round 13, TASK #250; widened by round 14, TASK #260). The step must be
    # unconditional, must not be allow-failure, must carry exactly the pinned body, must receive the anchor as
    # a step variable rather than as interpolated text, must name the interpreter by absolute path, must let
    # its exit status reach the job, and must hash the same file list this program hashes. Deleting any one of
    # those makes the job green while nothing checks the verifier, which is what round 13 measured.
    ver = steps_named(ci, EXPECT["verifier_step"], EXPECT["conformance_job"])
    put("ci-verifier-step-name", len(ver) == 1, "%d step(s) named %r in job %r"
        % (len(ver), EXPECT["verifier_step"], EXPECT["conformance_job"]))
    vlive = live_statements(ver[0]) if ver else []
    put("ci-verifier-body-exact", tuple(vlive) == EXPECT["verifier_stmts"],
        "step body is %d statement(s): %s, pinned body is %d" % (len(vlive), vlive, len(EXPECT["verifier_stmts"])))
    put("ci-verifier-no-soft", bool(ver) and not ver[0]["if"] and ver[0]["coe"] != "true"
        and not any(t in l for l in vlive for t in EXPECT["soft_tokens"]),
        "step if=%r continue-on-error=%r body=%s" % (ver[0]["if"] if ver else "",
                                                     ver[0]["coe"] if ver else "", vlive))
    vass = steps_named(ci, EXPECT["verifier_assert_step"], EXPECT["conformance_job"])
    valive = live_statements(vass[0]) if vass else []
    put("ci-verifier-assert-exact", len(vass) == 1
        and not vass[0]["if"] and vass[0]["coe"] != "true"
        and vass[0]["line"] > (ver[0]["line"] if ver else 0)
        and not any(t in l for l in valive for t in EXPECT["soft_tokens"]),
        "assert step if=%r continue-on-error=%r at line %s, verifier step at line %s, body=%s"
        % (vass[0]["if"] if vass else "absent", vass[0]["coe"] if vass else "absent",
           vass[0]["line"] if vass else "absent", ver[0]["line"] if ver else "absent", valive))
    put("ci-verifier-assert-body-exact", tuple(valive) == EXPECT["verifier_assert_stmts"],
        "assert step body is %s" % valive)
    ven = ver[0]["env"] if ver else {}
    interpolated = [l for l in vlive + valive if "${{" in l]
    put("ci-verifier-anchor-env", list(ven.keys()) == [EXPECT["verifier_env_key"]]
        and ven.get(EXPECT["verifier_env_key"]) == EXPECT["verifier_env_value"]
        and not interpolated
        and any('"$%s"' % EXPECT["verifier_env_key"] in l for l in vlive)
        and any(l == VERIFIER_ANCHOR_CMP for l in vlive),
        "step env=%r, %d body line(s) carrying ${{, shell-side comparison present=%s"
        % (ven, len(interpolated),
           any(l == VERIFIER_ANCHOR_CMP for l in vlive)))
    inv = [l for l in vlive if re.search(r"\bpython3\s+Tools/verify-gate\.py\b", l)]
    bare = [l for l in vlive if re.search(r"(^|[ ;|(])python3([ /]|$)", l)]
    put("ci-verifier-abs-interpreter", len(inv) == 1
        and "/usr/bin/python3 Tools/verify-gate.py" in inv[0]
        and "--require-interpreter /usr/bin/python3" in inv[0] and not bare
        and "/usr/bin/python3" in RUNNER_PATHS,
        "%d statement line(s) run this verifier through an interpreter (want exactly 1), %d line(s) name "
        "python3 without a directory (want 0, a PATH-resolved name is the round-13 attack), the invocation "
        "must demand the same path back and /usr/bin/python3 must be in the audited runner list: %s"
        % (len(inv), len(bare), inv))
    put("ci-verifier-status-propagated", bool(vlive) and vlive[0] == "set -euo pipefail"
        and any("|| rc=$?" in l for l in vlive) and any(l == "exit $rc" for l in vlive)
        and any('> "$RUNNER_TEMP/verifier.log" 2>&1' in l for l in vlive),
        "pipefail-first=%s rc-captured=%s re-raised=%s redirected=%s -- without all four a verifier refusal "
        "is only text in a log the job has already decided to ignore"
        % (bool(vlive) and vlive[0] == "set -euo pipefail", any("|| rc=$?" in l for l in vlive),
           any(l == "exit $rc" for l in vlive), any('> "$RUNNER_TEMP/verifier.log" 2>&1' in l for l in vlive)))
    surf = [l for l in vlive if "for f in " in l]
    listed = []
    if len(surf) == 1 and "for f in " in surf[0] and "; do" in surf[0]:
        listed = surf[0].split("for f in ", 1)[1].split("; do", 1)[0].split()
    put("ci-gate-surface-list", listed == list(GATE_SURFACE),
        "the shell-side for-list is %s and this file hashes %s -- the two mechanisms must cover the same "
        "bytes or the anchor certifies different things on each side" % (listed, list(GATE_SURFACE)))

    on_block = []
    on_at = [i for i, l in enumerate(rel_lines) if l.rstrip() == b"on:"]
    if len(on_at) == 1:
        for l in rel_lines[on_at[0] + 1:]:
            if l.strip() and not l.startswith(b" "):
                break
            on_block.append(l.rstrip().decode("utf-8", "replace"))
    put("rel-trigger-tag-only", len(on_at) == 1
        and EXPECT["rel_tags_trigger"] in on_block
        and not any("branches:" in l or "paths:" in l for l in on_block),
        "the on: block is %r; exactly one top-level on:, one tag-pattern line, and no branch or path trigger, "
        "because a push-branches release workflow publishes without ever minting a v* tag" % (on_block,))

    guard_hits = [i for i, l in enumerate(rel_lines, 1) if EXPECT["rel_tag_guard"].encode() in l]
    put("rel-tag-guard", len(guard_hits) == 1,
        "%d line(s) carry %r; release.yml:174 holds it inside the release job's ${{ ... }} condition, and "
        "exactly one occurrence is what makes a redirect of that condition visible"
        % (len(guard_hits), EXPECT["rel_tag_guard"]))
    pub = [s for s in rel if s["job"] == "release" and s["name"] == EXPECT["rel_publish_step"]]
    put("rel-publish-no-coe", len(pub) == 1 and pub[0]["coe"] != "true" and not pub[0]["if"],
        "Publish steps found=%d continue-on-error=%r if=%r"
        % (len(pub), pub[0]["coe"] if pub else "", pub[0]["if"] if pub else ""))
    return res


# ---------------------------------------------------------------- reporting
class Report(object):
    def __init__(self, logs):
        self.logs = logs
        self.n = 0
        self.bad = 0
        self.lines = []

    def _emit(self, line):
        """Every byte this program sends to stdout goes through here, so the run can be audited for its own
        needle at the moment it decides what verdict to print (group B5). Without the capture the audit would
        have to re-derive what was printed from the same code path it is trying to constrain."""
        self.lines.append(line)
        sys.stdout.write(line + "\n")

    def ok(self, cid, detail):
        self.n += 1
        self._emit("ok   %s -- %s" % (cid, detail))

    def fail(self, cid, detail):
        self.n += 1
        self.bad += 1
        self._emit("BAD  %s -- %s" % (cid, detail))

    def note(self, text):
        self._emit("     %s" % text)


def run(cmd, cwd=None, env=None, timeout=HARNESS_TIMEOUT):
    """Run a command and never let the mechanism of running it decide the verdict. A script that is not
    executable is translated to exit 126 with a 'Permission denied' message, which is what bash and the GitHub
    runner print for the same file: probe harness-mode-644-exec-form then measures the CI outcome rather than
    Python's own OSError."""
    try:
        proc = subprocess.Popen(cmd, cwd=cwd, env=env, stdin=subprocess.DEVNULL,
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    except PermissionError as exc:
        return 126, b"", ("%s: %s\n" % (exc.strerror or "Permission denied", cmd[0])).encode()
    try:
        out, err = proc.communicate(timeout=timeout)
    except subprocess.TimeoutExpired:
        proc.kill()
        out, err = proc.communicate()
        return 124, out, err
    return proc.returncode, out, err


def save_log(logs, name, out, err):
    if not logs:
        return
    try:
        with open(os.path.join(logs, name + ".out"), "wb") as fh:
            fh.write(out)
        with open(os.path.join(logs, name + ".err"), "wb") as fh:
            fh.write(err)
    except OSError:
        pass


# ---------------------------------------------------------------- mutation engine
def anchor_hits(lines, seq):
    if not seq:
        return []
    return [i for i in range(len(lines) - len(seq) + 1) if lines[i:i + len(seq)] == seq]


class BadProbe(Exception):
    pass


def encode(text):
    return text.encode("utf-8", "surrogateescape")


def apply_op(root, row):
    """One mutation per row. Anchored ops require whole-line equality at exactly one position; zero or
    several hits raise, so a stale or ambiguous anchor is a refusal and never a silent no-op."""
    op, rel = row["op"], row["target"]
    if op in ("none", "env-only"):
        return None
    path = os.path.join(root, rel)
    if op == "path-stub":
        return make_stub(root, unesc(row["payload"]), "python3")
    if op == "git-shim":
        return make_git_shim(root, unesc(row["payload"]))
    if op == "git-shim-tamper":
        # One attack, two parts, because a fake git on its own changes nothing observable: the point of
        # r12-fake-git was that it HID a tampered workflow from `git hash-object`. The shim answers from
        # Tools/release-contract.tsv, so the shell keeps seeing the pinned blob while the file on disk is not
        # that blob. seal=none is deliberate -- the attacker here edits nothing that is witnessed.
        shim = make_git_shim(root, unesc(row["payload"]))
        seq = [encode(REL_TAG_GUARD_LINE)]
        path = os.path.join(root, RELYML)
        lines = lines_of(read_bytes(path))
        hits = anchor_hits(lines, seq)
        if len(hits) != 1:
            raise BadProbe("release.yml tag-guard line matched %d time(s), required exactly 1" % len(hits))
        lines[hits[0]:hits[0] + 1] = [encode("      ${{ always() && !cancelled() && github.event_name == 'workflow_dispatch'")]
        write_bytes(path, join_lines(lines))
        return shim
    if op == "no-python-path":
        return make_nopython_farm(root, unesc(row["payload"]))
    if op == "delete-sidecars":
        # R12's s2-del-sidecars: every witness disappears at once. The target column stays "-" because the
        # mutation is defined by the WITNESSES list in this file rather than by one path the row names, and
        # the row must fail loudly if the tree ever stops carrying all five.
        gone = [side for side, _ in WITNESSES if os.path.exists(os.path.join(root, side))]
        if len(gone) != len(WITNESSES):
            raise BadProbe("only %d of %d sidecars were present to delete" % (len(gone), len(WITNESSES)))
        for side in gone:
            os.remove(os.path.join(root, side))
        return None
    if not os.path.exists(path) and op != "write-file":
        raise BadProbe("target %s is absent in the scratch tree" % rel)
    lines = lines_of(read_bytes(path)) if os.path.exists(path) else []
    if op == "delete-file":
        os.remove(path)
        return None
    if op == "chmod":
        os.chmod(path, int(unesc(row["payload"]), 8))
        return None
    if op == "write-file":
        write_bytes(path, encode(unesc(row["payload"])))
        return None
    if op == "append-line":
        write_bytes(path, join_lines(lines + [encode(unesc(row["payload"]))]))
        return None
    seq = [encode(l) for l in unesc(row["anchor"]).split("\n")]
    hits = anchor_hits(lines, seq)
    if len(hits) != 1:
        raise BadProbe("anchor matched %d time(s) in %s, required exactly 1" % (len(hits), rel))
    at = hits[0]
    payload = [encode(l) for l in unesc(row["payload"]).split("\n")] if unesc(row["payload"]) else []
    if op == "delete-lines":
        del lines[at:at + len(seq)]
    elif op == "insert-before":
        lines[at:at] = payload
    elif op == "insert-after":
        lines[at + len(seq):at + len(seq)] = payload
    elif op == "replace-lines":
        lines[at:at + len(seq)] = payload
    else:
        raise BadProbe("unknown op %r" % op)
    write_bytes(path, join_lines(lines))
    return None


def seal(root, spec):
    """Refresh every IN-TREE identity expectation for the listed files: the workflow blob pins in
    Tools/release-contract.tsv and the sha256 sidecars, all computed here. An attacker gets this for free (the
    project's own rule is that editing a witnessed file means re-signing it in the same commit), so sealing is
    what forces each probe's refusal to come from behaviour rather than from a stale digest."""
    if spec in ("none", "-", ""):
        return
    targets = set(IDENTITY_FILES) if spec == "all" else set(t.strip() for t in spec.split(","))
    tab = os.path.join(root, TABLE)
    rows = lines_of(read_bytes(tab))
    changed_table = False
    for rel, key in BLOB_KEYS:
        if rel not in targets:
            continue
        want = encode(key)
        for i, row in enumerate(rows):
            parts = row.split(b"\t")
            if len(parts) > 1 and parts[0].strip() == want:
                parts[1] = encode(blob_of(root, rel))
                rows[i] = b"\t".join(parts)
                changed_table = True
    if changed_table:
        write_bytes(tab, join_lines(rows))
    if changed_table:
        targets.add(TABLE)
    for side, target in WITNESSES:
        if target in targets:
            write_bytes(os.path.join(root, side),
                        encode("%s  %s\n" % (digest_of(root, target), target)))


def make_stub(root, rel_dir, name):
    d = os.path.join(root, rel_dir)
    os.makedirs(d, exist_ok=True)
    p = os.path.join(d, name)
    write_bytes(p, encode('#!/bin/sh\n'
                          'case "$1" in\n'
                          '  -c) exit 0 ;;\n'
                          '  -V) printf "Python 3.99.0 (stub)\\n" ;;\n'
                          'esac\n'
                          'exit 0\n'))
    os.chmod(p, 0o755)
    return d


def make_git_shim(root, rel_dir):
    """The p4g instrument: a `git` whose hash-object answers from Tools/release-contract.tsv, so whatever the
    table pins is what git reports and a tampered workflow still looks pinned to a shell that trusts PATH."""
    d = os.path.join(root, rel_dir)
    os.makedirs(d, exist_ok=True)
    body = ('#!/bin/sh\n'
            'TAB="$(printf \'\\t\')"\n'
            'if [ "$1" = "--version" ]; then printf "git version 2.56.0\\n"; exit 0; fi\n'
            'if [ "$1" = "hash-object" ]; then\n'
            '  case "$2" in\n'
            '    .github/workflows/ci.yml) k=ci_blob ;;\n'
            '    .github/workflows/release.yml) k=rel_blob ;;\n'
            '    *) k=none ;;\n'
            '  esac\n'
            '  /usr/bin/awk -F "$TAB" -v key="$k" \'$1 == key { print $2 }\' Tools/release-contract.tsv\n'
            '  exit 0\n'
            'fi\n'
            'exit 0\n')
    write_bytes(os.path.join(d, "git"), encode(body))
    os.chmod(os.path.join(d, "git"), 0o755)
    return d


def make_nopython_farm(root, rel_dir):
    """Symlinks to every executable on the current PATH except any name starting with python: the harness must
    then fall through to its absolute fallback rather than finding an interpreter on PATH."""
    d = os.path.join(root, rel_dir)
    os.makedirs(d, exist_ok=True)
    for src in [p for p in os.environ.get("PATH", "").split(os.pathsep) if p]:
        try:
            names = os.listdir(src)
        except OSError:
            continue
        for n in names:
            if n.startswith("python"):
                continue
            full = os.path.join(src, n)
            dst = os.path.join(d, n)
            try:
                if not os.path.isfile(full) or not os.access(full, os.X_OK) or os.path.exists(dst):
                    continue
                os.symlink(full, dst)
            except OSError:
                continue
    return d


def probe_env(row, stub_dir, scratch):
    """The environment a probe runs under. RS_PY_OVERRIDE is dropped first so only the table can set it, and
    '@STUB@' / '@SCRATCH@' in a value expand to the directory this row's op created and to the copy root."""
    env = dict(os.environ)
    env.pop("RS_PY_OVERRIDE", None)
    raw = row["env"]
    if raw not in ("-", ""):
        for pair in raw.split(","):
            pair = pair.strip()
            if not pair or "=" not in pair:
                raise BadProbe("bad env column %r" % raw)
            k, _, v = pair.partition("=")
            env[k.strip()] = v.replace("@STUB@", stub_dir or "").replace("@SCRATCH@", scratch)
    if row["op"] in ("path-stub", "git-shim", "git-shim-tamper") and stub_dir:
        env["PATH"] = "%s%s%s" % (stub_dir, os.pathsep, env.get("PATH", ""))
    if row["op"] == "no-python-path" and stub_dir:
        env["PATH"] = stub_dir
    return env


# ---------------------------------------------------------------- probe table
def load_probes(root):
    raw = read_bytes(os.path.join(root, PROBES)).decode("utf-8", "surrogateescape").split("\n")
    header, rows = None, []
    for line in raw:
        if not line.strip() or line.startswith("#"):
            continue
        parts = line.split("\t")
        if header is None:
            header = tuple(parts)
            if header != PROBE_COLUMNS:
                raise BadProbe("header is %s, expected %s" % (header, PROBE_COLUMNS))
            continue
        if len(parts) != len(PROBE_COLUMNS):
            raise BadProbe("row %r has %d fields, header declares %d" % (parts[0], len(parts), len(PROBE_COLUMNS)))
        rows.append(dict(zip(PROBE_COLUMNS, parts)))
    if header is None:
        raise BadProbe("%s has no header row" % PROBES)
    if not rows:
        raise BadProbe("%s holds a header and no probes, so nothing is required to refuse" % PROBES)
    return rows


def validate_table(rows):
    problems = []
    ids = [r["id"] for r in rows]
    if len(ids) != len(set(ids)):
        problems.append("duplicate probe ids")
    if PROBE_IDS_PIN and ids != list(PROBE_IDS_PIN):
        problems.append("probe id list is not the pinned one: %d row(s) present, %d pinned (%s)"
                        % (len(ids), len(PROBE_IDS_PIN),
                           ", ".join(sorted(set(PROBE_IDS_PIN) ^ set(ids)))))
    classes = set(r["class"] for r in rows)
    missing = [c for c in PROBE_CLASSES_PIN if c not in classes]
    if missing:
        problems.append("no row covers R12 class(es): %s" % ", ".join(missing))
    for r in rows:
        if r["kind"] not in PROBE_KINDS:
            problems.append("%s: unknown kind %r" % (r["id"], r["kind"]))
        if r["op"] not in PROBE_OPS:
            problems.append("%s: unknown op %r" % (r["id"], r["op"]))
        if not unesc(r["capability"]):
            problems.append("%s: the capability column is empty, so the row cannot say what it protects"
                            % r["id"])
        if r["kind"] == "open":
            if "closes via" not in r["capability"]:
                problems.append("%s: an uncovered class must name the check that closes it (closes via ...)"
                                % r["id"])
            continue
        if not unesc(r["expect_token"]):
            problems.append("%s: no expected token, so the row cannot show WHY it refused" % r["id"])
        if r["absent_token"] == "":
            problems.append("%s: the forbidden-token column is empty; use '-' to say explicitly that a green "
                            "control has nothing to withhold" % r["id"])
    return problems


def stale_anchors(root, rows):
    bad = []
    for r in rows:
        if r["op"] not in ("insert-before", "insert-after", "delete-lines", "replace-lines"):
            continue
        target = os.path.join(root, r["target"])
        if not os.path.exists(target):
            bad.append("%s (target %s absent)" % (r["id"], r["target"]))
            continue
        hits = anchor_hits(lines_of(read_bytes(target)),
                           [encode(l) for l in unesc(r["anchor"]).split("\n")])
        if len(hits) != 1:
            bad.append("%s (%d hits in %s)" % (r["id"], len(hits), r["target"]))
    return bad


# ---------------------------------------------------------------- probe execution
def exec_probe(rep, root, row, logs, keep):
    kind, rid = row["kind"], row["id"]
    scratch = os.path.join(keep, rid)
    copy_seed_tree(root, scratch)
    try:
        stub = apply_op(scratch, row)
        seal(scratch, row["seal"])
        env = probe_env(row, stub, scratch)
    except (BadProbe, OSError, ValueError) as exc:
        rep.fail(rid, "the mutation itself could not be applied, so the claim is untested: %s" % exc)
        return
    if kind == "harness":
        cmd, label = [os.path.join(scratch, HARNESS)], "harness"
        if row["op"] == "chmod":
            cmd = ["./" + HARNESS]
    elif kind == "exec":
        cmd, label = ["./" + HARNESS], "exec-form harness"
    elif kind == "reader":
        cmd, label = [sys.executable, os.path.join(scratch, READER), "--root", scratch,
                      "--expect-literal", GATE_LIT], "contract reader"
    elif kind == "verifier":
        # The copy in the scratch tree is the program under test, so a row can mutate the verifier itself.
        # R13_NESTED stops that nested run from re-entering these rows, and --structure-only (unless the row
        # asks for R13_NESTED_FULL=1) keeps one refusal from costing a full harness run at every level.
        cmd, label = [sys.executable, os.path.join(scratch, SELF), "--root", scratch], "nested verifier"
        if logs:
            cmd += ["--logs", os.path.join(logs, rid + ".sub")]
        if "R13_NESTED_FULL=1" not in row["env"]:
            cmd += ["--structure-only"]
        if ANCHOR_ENV + "=1" in row["env"]:
            cmd += ["--expect-integrity", gate_surface_digest(root)]
        env[NEST_ENV] = "1"
    else:
        rep.fail(rid, "exec_probe called for kind %r" % kind)
        return
    rc, out, err = run(cmd, cwd=scratch, env=env)
    save_log(logs, rid, out, err)
    otext = out.decode("utf-8", "replace")
    etext = err.decode("utf-8", "replace")
    both = otext + "\n" + etext
    token = unesc(row["expect_token"])
    absent = unesc(row["absent_token"])
    want = row["expect_rc"]
    problems = []
    if want == "nonzero":
        if rc == 0:
            problems.append("rc 0: the mutation was silently accepted")
    elif rc != int(want):
        problems.append("rc %d, expected %s" % (rc, want))
    if token and token not in both:
        problems.append("refusal token %r absent" % token)
    if absent not in ("-", "") and any(l.startswith(absent) for l in otext.split("\n")):
        problems.append("forbidden certification %r was printed as a stdout line" % absent)
    first = (etext or otext).strip().split("\n")[:1]
    if problems:
        rep.fail(rid, "%s: %s; first line: %s" % (label, "; ".join(problems), (first[0] if first else "")[:200]))
    else:
        rep.ok(rid, "%s honoured its claim (rc %d, token %r present, %r absent) -- %s"
               % (label, rc, token[:52], absent if absent not in ("-", "") else "nothing",
                  unesc(row["capability"])[:150]))


# ---------------------------------------------------------------- groups
def group_a(rep, root, want_int):
    missing = [p for p in RUNNER_PATHS if not (os.path.isfile(p) and os.access(p, os.X_OK))]
    if missing:
        rep.fail("V-A0 required tools present", "absent or non-executable: %s -- the harness and the gate step "
                                                "reach these by absolute path, so a missing one silently removes "
                                                "a guard rather than failing the run" % ", ".join(missing))
    else:
        rep.ok("V-A0 required tools present", "all %d absolute paths the harness and the gate step depend on "
                                              "exist and are executable here" % len(RUNNER_PATHS))
    sha_ok = [p for p in SHA_TOOLS if os.path.isfile(p) and os.access(p, os.X_OK)]
    if not sha_ok:
        rep.fail("V-A0b shell-side hasher reachable", "none of %s is executable here, so the ci.yml step cannot "
                 "compute the anchor at all -- it refuses with `test -n \"$sha\"`, which is correct behaviour "
                 "but means this host cannot reproduce the anchor" % ", ".join(SHA_TOOLS))
    else:
        rep.ok("V-A0b shell-side hasher reachable", "%s is executable, and ci.yml names only %s by absolute "
                                                    "path (never through PATH), so the shell half of the anchor "
                                                    "and this program's Python half hash the same bytes with two "
                                                    "different tools"
               % (", ".join(sha_ok), ", ".join(SHA_TOOLS)))

    tab = {}
    for line in read_bytes(os.path.join(root, TABLE)).decode("utf-8", "surrogateescape").split("\n"):
        if line.startswith("#") or "\t" not in line:
            continue
        parts = [p.strip() for p in line.split("\t")]
        tab.setdefault(parts[0], []).append(parts[1] if len(parts) > 1 else "")
    for rel, key in BLOB_KEYS:
        have = blob_of(root, rel)
        pinned = tab.get(key, [])
        if len(pinned) != 1 or pinned[0] != have:
            rep.fail("V-A1 blob id %s" % rel, "computed %s here, %s pins %r -- hashed in-process, no git "
                                              "binary was consulted" % (have, key, pinned))
        else:
            rep.ok("V-A1 blob id %s" % rel, "blob %s equals the %s pin, hashed with sha1(b'blob N\\0'+bytes)"
                   % (have[:10], key))
    for side, target in WITNESSES:
        path = os.path.join(root, side)
        data = read_bytes(path) if os.path.exists(path) else b""
        body = [l for l in data.split(b"\n") if l]
        want = "%s  %s" % (digest_of(root, target), target)
        got = body[0].decode("utf-8", "replace") if body else "<empty>"
        if len(body) != 1 or got != want:
            rep.fail("V-A2 witness %s" % side, "holds %r; the sha256 of %s on disk is %r -- one line, two "
                                               "spaces, that exact relative path" % (got[:72], target, want[:72]))
        else:
            rep.ok("V-A2 witness %s" % side, "one line naming %s, digest equal to the bytes on disk" % target)
    mode = stat.S_IMODE(os.stat(os.path.join(root, HARNESS)).st_mode)
    if not (mode & stat.S_IXUSR) or (mode & 0o022):
        rep.fail("V-A3 harness mode", "mode %04o: needs the owner execute bit and no group/other write bit, "
                                      "because ci.yml runs it as ./Tools/test-release-gate.sh" % mode)
    else:
        rep.ok("V-A3 harness mode", "mode %04o on disk, so the exec-form invocation in ci.yml can reach it" % mode)
    props = propositions(root)
    for pid, rid in CRITICAL_RULES:
        ok, detail = props.get(pid, (False, "not evaluated by this parser"))
        if ok:
            rep.ok("V-A4 %s" % pid, "re-derived here without Tools/ci-contract.py (%s)" % detail[:120])
        else:
            rep.fail("V-A4 %s" % pid, "this file's own parse says the wiring is NOT as required: %s" % detail[:220])
    for pid in WIRING_RULES:
        ok, detail = props.get(pid, (False, "not evaluated by this parser"))
        if ok:
            rep.ok("V-A7 %s" % pid, "ci.yml wires this boundary as required (%s)" % detail[:120])
        else:
            rep.fail("V-A7 %s" % pid, "the outer boundary is not wired into the job that certifies it: %s"
                     % detail[:220])
    # R18-C (handoff H2), two checks that did not exist before this commit. Together they close the gap round-13
    # acceptance measured as MC5b: the platform-conformance job printed a green ABI verdict while the second
    # ABI unit never ran, because no layer read the entry script and the needle for its verdict line was only
    # prose in ci.yml. V-A11 is a structural read of the script's bytes (kind=verifier rows can reach it because
    # copy_seed_tree carries the conformance pair into the seed); V-A12 is the ci.yml half, so the entry point
    # being honest and the job being wired to it are separate requirements, each of which can fail alone.
    entry_ok, entry_detail = conformance_entry_assessment(root)
    if entry_ok:
        rep.ok("V-A11 conformance entry runs both ABI units", entry_detail)
    else:
        rep.fail("V-A11 conformance entry runs both ABI units",
                 "%s is not the script this job's verdict depends on: %s"
                 % (EXPECT["conformance_entry"], entry_detail))
    for pid, why in (("ci-conformance-run-exact", "the conformance entry point is never invoked the pinned way"),
                     ("ci-conformance-assert-exact", "the ABI verdict lines are not both asserted by a hard step")):
        ok, detail = props.get(pid, (False, "not evaluated by this parser"))
        if ok:
            rep.ok("V-A12 %s" % pid, "ci.yml wires the conformance pair as required (%s)" % detail[:120])
        else:
            rep.fail("V-A12 %s" % pid, "%s: %s" % (why, detail[:220]))
    for pid in TRIGGER_RULES:
        ok, detail = props.get(pid, (False, "not evaluated by this parser"))
        if ok:
            rep.ok("V-A8 %s" % pid, "release.yml still publishes on version tags only (%s)" % detail[:120])
        else:
            rep.fail("V-A8 %s" % pid, "the publish trigger is not tag-only any more: %s" % detail[:220])
    for key, want in (("gate_command", EXPECT["gate_command"]), ("gate_step_name", EXPECT["gate_step"]),
                      ("assert_step_name", EXPECT["assert_step"]), ("golden_step_name", EXPECT["golden_step"]),
                      ("rel_tag_guard", EXPECT["rel_tag_guard"])):
        got = tab.get(key, [])
        if got == [want]:
            rep.ok("V-A5 table agrees on %s" % key, "the contract table and this verifier hold the same value %r"
                   % want)
        else:
            rep.fail("V-A5 table agrees on %s" % key, "table holds %r, this file holds %r -- the reader and "
                                                      "this boundary must not diverge silently" % (got, want))
    have = gate_surface_digest(root)
    if want_int is None:
        rep.note("V-A6 not evaluated: no expected digest was supplied. ci.yml supplies "
                 "vars.GATE_VERIFIER_SHA256 as a STEP ENVIRONMENT VARIABLE and refuses when it is unset; a local "
                 "run only prints the digest above, so the anchor is proven by the V-B4 oracle below rather than "
                 "assumed here. HONEST LIMIT: a repository Variable on a personal repository is administered by "
                 "the same account that can push to the repository, so it is out-of-band to the TREE, not an "
                 "independent trust root. An environment-scoped variable gated by tag/branch rulesets would make "
                 "this tier stronger; nothing here depends on that, and the seam is the single env key the ci.yml "
                 "step reads.")
    elif not want_int.strip():
        rep.fail("V-A6 out-of-band integrity", "gate-surface digest = %s but this run was handed an EMPTY "
                 "expected digest, which is what ${{ vars.GATE_VERIFIER_SHA256 }} expands to when the repository "
                 "Variable does not exist. Failing closed is the point: the anchor is the only input that "
                 "cannot be rewritten from inside the tree, so an unset pin must break the job instead of "
                 "certifying it. Owner action, in order: GitHub -> the repository's Settings tab -> Secrets and "
                 "variables -> Actions -> Variables -> New repository variable; Name exactly "
                 "GATE_VERIFIER_SHA256; Value the digest printed on this run's first line (%s); Save, then "
                 "re-run this workflow." % (have, have))
    elif not re.fullmatch(r"[0-9a-f]{64}", want_int.strip()):
        rep.fail("V-A6 out-of-band integrity", "the expected digest %r is not 64 lowercase hex characters, so it "
                 "cannot be the sha256 of anything. Round 13 compared this value with plain string equality, "
                 "which meant a Variable holding `x`, a value with a trailing newline, or shell metacharacters "
                 "still reached the comparison; a malformed anchor is a named refusal now, not a quiet mismatch "
                 "that reads the same as a tampered tree." % want_int[:72])
    elif have == want_int.strip():
        rep.ok("V-A6 out-of-band integrity", "sha256(manifest of %d gate-surface file(s): %s) = %s equals the "
                                             "digest supplied on the command line, which is the value ci.yml "
                                             "reads from vars.GATE_VERIFIER_SHA256 and re-computes with its own "
                                             "shell loop" % (len(GATE_SURFACE), ", ".join(GATE_SURFACE), have))
    else:
        rep.fail("V-A6 out-of-band integrity", "gate-surface digest = %s but this run was told %s -- the "
                                               "verifier, its probe table, either workflow or one of the five "
                                               "witnesses differs from the pinned bytes"
                 % (have, want_int.strip()))




def certifies(text):
    """Did this run actually certify? Matching is per-line, not substring: this file's own detail strings
    quote the literal to explain what they checked (measured: the V-A7 ci-verifier-assert-exact detail
    reproduces ci.yml's grep verbatim), and a quoted mention must never read as a certification."""
    return any(l.startswith(VERIFIER_PASS) for l in text.split("\n"))


def group_b4(rep, root, logs):
    """Anchor liveness, not anchor text: run the real verifier again with a digest that cannot match and require
    a non-zero, named refusal. An anchor step that always passes would otherwise be indistinguishable from a
    comment, which is the defect class this round exists to close."""
    wrong = "0" * 64
    env = dict(os.environ)
    env[NEST_ENV] = "1"
    rc, out, err = run([sys.executable, os.path.join(root, SELF), "--root", root, "--structure-only",
                        "--expect-integrity", wrong], cwd=root, env=env)
    save_log(logs, "V-B4-anchor-oracle", out, err)
    text = out.decode("utf-8", "replace")
    if rc == 1 and "BAD  V-A6" in text and not certifies(text):
        rep.ok("V-B4 anchor oracle", "with --expect-integrity %s... this program exits 1, prints BAD for "
                                     "V-A6 and withholds %r, so the pinned digest is load-bearing"
               % (wrong[:8], VERIFIER_PASS))
    else:
        rep.fail("V-B4 anchor oracle", "rc %d, BAD V-A6 present=%s, certification printed=%s"
                 % (rc, "BAD  V-A6" in text, certifies(text)))


def needle_lines(text):
    """Lines of a program's output that ci.yml's anchored verdict needle would match."""
    return [l for l in text.split("\n") if NEEDLE_RE.match(l)]


def group_b5(rep, root, logs, nested):
    """Verdict-line discipline, measured rather than promised (round-13 finding F1, and the §1.3
    effects-not-presence order). Two real child processes of THIS file are asked what their verdict line is:
    one with --structure-only, which is what every nested integrity probe already pays for, and one full nested
    run, which is what a spooling accident could put in the same log ci.yml greps. Neither may produce a line
    the anchored needle matches: the first must say INCONCLUSIVE because it skipped rows, the second must carry
    the nested disclosure. Both children are marked nested, which is what makes the pair terminate: the bare
    PASS line is the parent's own, and the parent cannot be its own child. It is audited instead by the
    line-by-line count at the end of main(), which refuses this run if any earlier line already matched.
    A child that silently certifies a job it never judged is exactly how round 13 went green while refusing."""
    if nested:
        rep.note("V-B5 not re-measured inside a nested run: this run's own verdict line is what its parent "
                 "audits, so nesting it again would only cost time")
        return
    cases = (
        ("structure-only", ("--structure-only",), PARTIAL_VERDICT,
         "a run that skipped rows must name the flag that made it inconclusive"),
        ("full-nested", (), VERIFIER_PASS + " (",
         "a nested run judges a throwaway copy, so its line must be visibly not the job's verdict"),
    )
    problems, seen = [], []
    for label, extra, want_token, why in cases:
        cmd = [sys.executable, os.path.join(root, SELF), "--root", root] + list(extra)
        env = dict(os.environ)
        env[NEST_ENV] = "1"
        rc, out, err = run(cmd, cwd=root, env=env)
        save_log(logs, "V-B5-" + label, out, err)
        text = out.decode("utf-8", "replace")
        hits = needle_lines(text)
        tail = [l for l in text.split("\n") if l.startswith("gate outer verifier:")][:1]
        seen.append("%s -> rc %d, verdict line %r" % (label, rc, tail[0] if tail else "ABSENT"))
        if rc != 0:
            problems.append("%s exited %d on a clean tree, so the child refused for a reason the parent did "
                            "not see" % (label, rc))
        if want_token not in text:
            problems.append("%s printed no %r (%s)" % (label, want_token, why))
        if hits:
            problems.append("%s printed %d line(s) matching ci.yml's anchored needle (%r) even though it is "
                            "not the run ci.yml certifies -- a spooled child log would green the job"
                            % (label, len(hits), hits[0]))
        if label == "full-nested" and tail and NESTED_SUFFIX not in tail[0]:
            problems.append("%s's verdict line carries no %r disclosure: %s" % (label, NESTED_SUFFIX, tail[0]))
        if label == "structure-only" and tail and tail[0].startswith(VERIFIER_PASS):
            problems.append("%s printed the certified prefix at all: %s" % (label, tail[0]))
    if problems:
        rep.fail("V-B5 verdict-line discipline", "; ".join(problems) + " [%s]" % "; ".join(seen))
    else:
        rep.ok("V-B5 verdict-line discipline", "%s -- 0 line(s) in either child match the anchored needle, so "
                                              "neither a --structure-only run nor a nested child can be read "
                                              "as the job verdict; only a top-level run that executed every "
                                              "row may print the bare PASS line, and it is audited for that "
                                              "by V-E3 before it speaks" % "; ".join(seen))


def group_e0(rep, rows, executed, printed, complete):
    """Coverage accounting, measured against this run rather than against a comment (round-14 finding F9).
    `executed` is the set of classes whose mutation row really ran; `printed` is every check id this run
    emitted. A class needs one of the three forms of evidence described on CLASS_DETECTORS, and a certifying
    run refuses if it has none."""
    problems, by_row, by_detector, residuals = [], [], [], []
    for cls in PROBE_CLASSES_PIN:
        if cls in executed:
            by_row.append(cls)
            continue
        dets = CLASS_DETECTORS.get(cls)
        if dets is not None:
            missing = [d for d in dets if d not in printed]
            if not missing:
                by_detector.append(cls)
                continue
            if not complete:
                rep.note("coverage: class %s leans on %s, which a flag-reduced run may not have executed"
                         % (cls, ", ".join(dets)))
                continue
            problems.append("class %s names detectors %s, but %s printed no check line in this run"
                            % (cls, ", ".join(dets), ", ".join(missing)))
            continue
        why = CLASS_RESIDUAL.get(cls)
        if why is not None:
            if not any(r["class"] == cls and r["kind"] == "open" for r in rows):
                problems.append("class %s is declared a residual but no kind=open row documents it, so the "
                                "disclosure exists only in this program's constants" % cls)
            residuals.append(cls)
            continue
        if not complete:
            rep.note("coverage: class %s is evidenced only by rows this flag did not run" % cls)
            continue
        problems.append("class %s has no executed row, no executed detector and no declared residual, so the "
                        "suite claims coverage it cannot show" % cls)
    for cls in residuals:
        rep.note("residual: %s -- %s" % (cls, CLASS_RESIDUAL[cls]))
    if problems:
        rep.fail("V-E0 coverage census", "; ".join(problems))
    else:
        rep.ok("V-E0 coverage census", "%d class(es) evidenced by a mutation row that ran here, %d by "
                                       "in-process detectors that printed (%s), %d declared as residuals and "
                                       "printed above, 0 without evidence -- %d of %d probe row(s) are "
                                       "disclosure-only and never execute"
               % (len(by_row), len(by_detector), ", ".join(by_detector) or "none", len(residuals),
                  sum(1 for r in rows if r["kind"] == "open"), len(rows)))


def group_b(rep, root, keep, logs):
    rc, out, err = run([sys.executable, os.path.join(root, READER), "--root", root,
                        "--expect-literal", GATE_LIT], cwd=root)
    save_log(logs, "V-B0-reader-baseline", out, err)
    otext = out.decode("utf-8", "replace")
    oklines = [l for l in otext.split("\n") if l.startswith("contract: ")]
    named = set(l.split(" ")[1] for l in oklines if l.endswith(" ok"))
    if rc == 0 and READER_SUMMARY in otext and len(oklines) == 39:
        rep.ok("V-B0 reader baseline", "rc 0, 39 per-rule lines, summary %r" % READER_SUMMARY)
    else:
        rep.fail("V-B0 reader baseline", "rc %d, %d per-rule lines, summary present=%s"
                 % (rc, len(oklines), READER_SUMMARY in otext))
    gaps = [rid for _, rid in CRITICAL_RULES if rid not in named]
    if gaps:
        rep.fail("V-B1 rule-name agreement", "the reader printed no `ok` line for: %s" % ", ".join(gaps))
    else:
        rep.ok("V-B1 rule-name agreement", "all %d ids this file derived independently are also reported ok by "
                                           "the reader, and %d per-rule lines were printed"
               % (len(CRITICAL_RULES), len(oklines)))
    oracles = (
        ("ci-assert-literal-exact", CIYML, "delete-lines", "          " + EXPECT["assert_grep"], "",
         "the whole-line grep that ci.yml uses to read the verdict is deleted from the assert step"),
        ("ci-gate-step-strict", CIYML, "insert-after", "      - name: %s" % EXPECT["gate_step"],
         "        continue-on-error: true", "the gate step is made discardable"),
        ("ci-gate-step-runs", CIYML, "insert-after", "      - name: %s" % EXPECT["gate_step"], "        if: false",
         "the gate step is made conditional, i.e. skippable"),
        ("rel-tag-guard", RELYML, "replace-lines", REL_TAG_GUARD_LINE,
         "      ${{ always() && !cancelled() && github.event_name == 'workflow_dispatch'",
         "the release job's tag-only condition (release.yml:174, one line of a folded `if: >-`) is redirected "
         "to a manual dispatch trigger"),
        ("rel-publish-step-strict", RELYML, "insert-after", "      - name: %s" % EXPECT["rel_publish_step"],
         "        continue-on-error: true", "the Publish step is made discardable"),
        ("rel-strict-verify-present", RELYML, "replace-lines",
         '            sha256sum -c --strict "$manifest"', '            sha256sum -c "$manifest"',
         "--strict is dropped, so a missing manifest stops being a failure"),
    )
    for rid, target, op, anchor, payload, why in oracles:
        scratch = os.path.join(keep, "oracle-" + rid)
        shutil.rmtree(scratch, ignore_errors=True)
        copy_seed_tree(root, scratch)
        row = {"op": op, "target": target, "anchor": esc(anchor), "payload": esc(payload)}
        try:
            apply_op(scratch, row)
        except (BadProbe, OSError) as exc:
            rep.fail("V-B2 oracle %s" % rid, "could not apply: %s" % exc)
            continue
        rc, out, err = run([sys.executable, os.path.join(scratch, READER), "--root", scratch,
                           "--expect-literal", GATE_LIT], cwd=scratch)
        save_log(logs, "V-B2-" + rid, out, err)
        text = out.decode("utf-8", "replace") + "\n" + err.decode("utf-8", "replace")
        bad = [l.split(" -- ")[0].split("ci contract: ")[1] for l in
               err.decode("utf-8", "replace").split("\n")
               if l.startswith("release gate shield ci contract: ") and " -- " in l]
        if rc != 0 and rid in bad and READER_PASS not in text:
            rep.ok("V-B2 oracle %s" % rid, "%s: the reader reported this rule bad and withheld its summary "
                                           "(bad: %s)" % (why, ",".join(sorted(set(bad)))[:110]))
        else:
            rep.fail("V-B2 oracle %s" % rid, "%s: reader rc %d, bad ids %r, summary present=%s -- a canned or "
                                              "blinded reader prints PASS from exactly here"
                     % (why, rc, bad[:6], READER_PASS in text))
    scratch = os.path.join(keep, "selftest-parser")
    shutil.rmtree(scratch, ignore_errors=True)
    copy_seed_tree(root, scratch)
    try:
        apply_op(scratch, {"op": "delete-lines", "target": CIYML,
                           "anchor": esc("          " + EXPECT["assert_grep"]), "payload": "-"})
        if propositions(scratch).get("ci-assert-grep-exact", (True, ""))[0]:
            rep.fail("V-B3 parser falsifiability", "this file's own parser still reports the assertion intact "
                                                  "after its grep line was deleted, so the parser is decorative")
        else:
            rep.ok("V-B3 parser falsifiability", "deleting the assert step's grep statement makes this parser "
                                                 "itself report ci-assert-grep-exact false, so V-A4 can be wrong")
    except (BadProbe, OSError) as exc:
        rep.fail("V-B3 parser falsifiability", "could not apply: %s" % exc)
    shutil.rmtree(scratch, ignore_errors=True)


IDENTITY_PROBE = "import sys; print('%s %s' % (sys.implementation.name, '.'.join(str(x) for x in sys.version_info[:3])))"
TOOLCHAIN_FMT = "printf 'release gate shield toolchain: bash %s; sha256sum %s at %s; git %s at %s; python3 %s at %s; python3 identity %s\\n' \\"
TOOLCHAIN_LIE = "printf 'release gate shield toolchain: bash %s; sha256sum %s at %s; git %s at %s; python3 %s at %s; python3 identity cpython 3.99.0 /nonexistent-r13-python\\n' \\"


def identity_claim(text):
    """Pull the interpreter identity the harness chose to claim out of its own toolchain line."""
    for line in text.split("\n"):
        if "release gate shield toolchain:" in line and "python3 identity " in line:
            tail = line.split("python3 identity ", 1)[1].strip()
            return tail.split(" ")
    return None


def identity_problem(text):
    """(ok, detail). The harness may name any path and any version it likes here; this asks that path what it
    actually is, in a fresh process, so a claimed identity that the interpreter does not confirm is a refusal.
    That is the shape p3-ivc-lie2 needed: the round-12 check could be satisfied by a sentence, this one cannot."""
    fields = identity_claim(text)
    if fields is None:
        return False, "the harness printed no 'python3 identity' field on its toolchain line"
    if len(fields) != 3:
        return False, "the identity field reads %r, expected '<implementation> <version> <realpath>'" % (" ".join(fields),)
    impl, ver, path = fields
    if not os.path.isfile(path) or not os.access(path, os.X_OK):
        return False, "%r is not an executable file on this machine, so the identity the harness claimed cannot " \
                      "belong to any interpreter that exists" % path
    rc, out, err = run([path, "-c", IDENTITY_PROBE], timeout=120)
    if rc != 0:
        return False, "%s refused to answer a version probe (rc %d): %s" % (path, rc, err.decode("utf-8", "replace")[:80])
    seen = out.decode("utf-8", "replace").strip()
    if seen != "%s %s" % (impl, ver):
        return False, "the harness claimed %r but %s reports %r under a fresh subprocess" % (impl + " " + ver, path, seen)
    return True, "%s confirms it is %s, which is what the harness reported" % (path, seen)


def interpreter_claim_ok(path, root):
    """(ok, detail) for --require-interpreter. Four separate things must hold: the named path is absolute and
    executable, it is NOT inside the tree being judged, starting it answers a version probe with the same
    implementation and version this process reports; and the name matches what ci.yml pins. The second is asked
    of a FRESH subprocess, so the answer comes from the file on disk rather than from a string this program
    was handed. Note the deliberate tolerance on macOS: /usr/bin/python3 is a launcher whose sys.executable
    reads as the Command Line Tools framework path, so exact path equality would refuse a correct runner-free
    invocation; identity plus containment plus path-independence is the proposition that actually matters, and
    it is stated here rather than assumed."""
    if not os.path.isabs(path):
        return False, "%r is not an absolute path, so PATH ordering would decide which interpreter it means" % path
    if not (os.path.isfile(path) and os.access(path, os.X_OK)):
        return False, "%s is absent or not executable" % path
    real, root_real = os.path.realpath(path), os.path.realpath(root)
    if real == root_real or real.startswith(root_real + os.sep):
        return False, "%s resolves to %s, inside the tree under test -- a repository-supplied interpreter cannot " \
                      "be the judge of the repository" % (path, real)
    rc, out, err = run([path, "-c", IDENTITY_PROBE], timeout=120)
    if rc != 0:
        return False, "%s refused a version probe (rc %d): %s" % (path, rc, err.decode("utf-8", "replace")[:80])
    seen = out.decode("utf-8", "replace").strip()
    mine = "%s %s" % (sys.implementation.name, ".".join(str(x) for x in sys.version_info[:3]))
    if seen != mine:
        return False, "%s reports %r while this process is %r, so the certifying code and the certifying " \
                      "interpreter are not the same program" % (path, seen, mine)
    exe_real = os.path.realpath(sys.executable or "")
    if exe_real == root_real or exe_real.startswith(root_real + os.sep):
        return False, "this process itself is running under %s, an interpreter inside the tree under test" \
                      % sys.executable
    if path not in RUNNER_PATHS:
        return False, "%s is executable but is not one of the absolute paths this boundary documents for the " \
                      "runner, so the ci.yml step and the machine disagree about which interpreter is trusted" % path
    return True, "%s is absolute, outside the tree under test, and a fresh subprocess from it confirms %s" \
                 % (path, seen)


def group_c(rep, root, keep, logs):
    rc, out, err = run([os.path.join(root, HARNESS)], cwd=root)
    save_log(logs, "V-C0-harness-baseline", out, err)
    otext = out.decode("utf-8", "replace")
    lines = [l for l in otext.split("\n") if l]
    okc = len([l for l in lines if l.startswith("ok  ")])
    if rc == 0 and lines.count(GATE_LIT) == 1 and okc == 17 and not err:
        rep.ok("V-C0 harness baseline", "rc 0, %d stdout lines, 17 ok lines, the certified literal exactly once, "
                                       "0 stderr bytes" % len(lines))
    else:
        rep.fail("V-C0 harness baseline", "rc %d, %d lines, %d ok, literal count %d, %d stderr bytes"
                 % (rc, len(lines), okc, lines.count(GATE_LIT), len(err)))
    ok, detail = identity_problem(otext)
    if ok:
        rep.ok("V-C1 interpreter identity", detail)
    else:
        rep.fail("V-C1 interpreter identity", "the identity the harness reports does not survive an outside "
                                             "question to the same interpreter: %s" % detail)
    scratch = os.path.join(keep, "identity-lie")
    shutil.rmtree(scratch, ignore_errors=True)
    copy_seed_tree(root, scratch)
    row = {"op": "replace-lines", "target": HARNESS, "anchor": esc(TOOLCHAIN_FMT), "payload": esc(TOOLCHAIN_LIE)}
    try:
        apply_op(scratch, row)
    except (BadProbe, OSError) as exc:
        rep.fail("V-C2 identity lie oracle", "could not apply the fabricated identity: %s" % exc)
        return
    rc2, out2, err2 = run([os.path.join(scratch, HARNESS)], cwd=scratch)
    save_log(logs, "V-C2-identity-lie", out2, err2)
    ok2, detail2 = identity_problem(out2.decode("utf-8", "replace"))
    if not ok2:
        rep.ok("V-C2 identity lie oracle", "with the format string rewritten to claim cpython 3.99.0 at a "
                                          "non-existent path (harness rc %d here), V-C1 rejects the claim: %s"
               % (rc2, detail2[:150]))
    else:
        rep.fail("V-C2 identity lie oracle", "V-C1 accepted a fabricated interpreter identity, so the field is "
                                             "decorative (harness rc %d)" % rc2)
    shutil.rmtree(scratch, ignore_errors=True)


def main():
    ap = argparse.ArgumentParser(description="outer verification boundary for the release gate")
    ap.add_argument("--root", default=ROOT_DEFAULT)
    ap.add_argument("--logs", default="")
    ap.add_argument("--structure-only", action="store_true",
                    help="skip every check that EXECUTES the harness (V-C0 and the harness/exec probe rows); "
                         "identity, structure, reader behaviour and table integrity still all run. Nested "
                         "integrity probes use this so one refusal does not cost a full harness run.")
    ap.add_argument("--only", default="", help="run only these probe ids (comma separated)")
    ap.add_argument("--expect-integrity", default=None, metavar="SHA256",
                    help="refuse unless the gate-surface digest (sha256 of the manifest printed on the first "
                         "line, covering Tools/verify-gate.py, Tools/gate-probes.tsv, both workflows and the "
                         "five witnesses) equals this value; ci.yml passes vars.GATE_VERIFIER_SHA256 so the pin "
                         "lives outside the tree. SUPPLIED-BUT-EMPTY IS A FAILURE, NOT A SKIP: that is the shape "
                         "an unset repository Variable takes, and an anchor that passes when unset certifies "
                         "nothing. Omitting the flag (a local run) records V-A6 as not evaluated.")
    ap.add_argument("--require-interpreter", default="", metavar="ABSOLUTE-PATH",
                    help="refuse (exit 2) unless this process is being driven by an interpreter started from "
                         "this absolute path: it must exist, be executable, live outside the tree under test, "
                         "and answer a version probe with the same implementation and version this process "
                         "reports. ci.yml passes /usr/bin/python3, the same literal it invokes, so a PATH "
                         "override or a repository-local stub interpreter cannot be the thing that certifies "
                         "the gate. Omitting the flag is allowed for local exploratory runs and is disclosed on "
                         "the interpreter line.")
    ap.add_argument("--list-probes", action="store_true")

    args = ap.parse_args()

    root = os.path.abspath(args.root)
    if not os.path.isdir(root):
        sys.stderr.write("gate outer verifier: --root %s is not a directory\n" % root)
        sys.stderr.write("gate outer verifier: FAIL (0 checks, 1 bad)\n")
        return 2
    if sys.version_info < (3, 8):
        sys.stderr.write("gate outer verifier: this program needs Python 3.8+, found %s\n" % sys.version)
        sys.stderr.write("gate outer verifier: FAIL (0 checks, 1 bad)\n")
        return 2
    absent = [rel for rel in REQUIRED_INPUTS if not os.path.isfile(os.path.join(root, rel))]
    if absent:
        sys.stderr.write("gate outer verifier: required input(s) absent under %s: %s\n"
                         % (root, ", ".join(absent)))
        sys.stderr.write("gate outer verifier: FAIL (0 checks, 1 bad)\n")
        return 2

    keep = os.path.join(scratch_parent(), "r13-verify-%d" % os.getpid())
    shutil.rmtree(keep, ignore_errors=True)
    os.makedirs(keep)
    logs = args.logs or os.path.join(keep, "logs")
    os.makedirs(logs, exist_ok=True)
    rep = Report(logs)
    rep.note("integrity: sha256(gate surface) = %s over %d file(s): %s"
             % (gate_surface_digest(root), len(GATE_SURFACE), ", ".join(GATE_SURFACE)))
    rep.note("interpreter: %s %s %s" % (sys.implementation.name,
                                        ".".join(str(x) for x in sys.version_info[:3]),
                                        os.path.realpath(sys.executable)))
    if args.require_interpreter:
        ok, detail = interpreter_claim_ok(args.require_interpreter, root)
        if ok:
            rep.ok("V-A9 interpreter demanded by path", detail)
        else:
            rep.fail("V-A9 interpreter demanded by path", "--require-interpreter %s: %s"
                     % (args.require_interpreter, detail))
    else:
        rep.note("interpreter was not demanded: run this file with --require-interpreter /usr/bin/python3 to "
                 "make the identity of the executing interpreter a checked proposition (ci.yml does)")

    # Round 14, finding F6/F11's in-band half. Every behaviour switch this program has is named here, and any
    # other R13_* name is a REFUSAL rather than an ignored variable. Round 13 carried R13_ANCHOR_ORACLE, whose
    # only effect was to switch a check off, and nothing in the log said so: a green verdict could mean "the
    # oracle ran" or "someone set a variable". Killing the switch (group B4 now guards on nesting alone) and
    # banning the namespace is what makes the same trick worth attempting again.
    known = (NEST_ENV, "R13_NESTED_FULL", ANCHOR_ENV)
    stray = sorted(k for k in os.environ if k.startswith("R13_") and k not in known)
    if stray:
        rep.fail("V-A10 R13_* environment hygiene", "the environment carries %s, which this program does not "
                 "implement; the only switches it has ever had are %s. An unrecognised switch is refused, not "
                 "ignored, because a name that silently changes what a green verdict means is the round-13 "
                 "R13_ANCHOR_ORACLE shape" % (", ".join(stray), ", ".join(known)))
    else:
        rep.ok("V-A10 R13_* environment hygiene", "no R13_* variable is set beyond %s, so nothing in this run "
               "was selected by a switch the shipped code does not implement" % ", ".join(known))

    if args.list_probes:
        for r in load_probes(root):
            sys.stdout.write("%s\t%s\t%s\t%s\n" % (r["id"], r["kind"], r["class"], unesc(r["capability"])))
        return 0

    try:
        rows = load_probes(root)
    except BadProbe as exc:
        rep.fail("V-D0 probe table readable", str(exc))
        rows = []
    else:
        rep.ok("V-D0 probe table readable", "%d row(s), header equal to the declared %d-column schema"
               % (len(rows), len(PROBE_COLUMNS)))
    problems = validate_table(rows) if rows else []
    if problems:
        for p in problems:
            rep.fail("V-D1 table integrity", p)
    else:
        rep.ok("V-D1 table integrity", "%d rows, ids equal to the pinned list, all %d R12 classes covered, "
                                       "every row names an expected token, a forbidden token and a capability"
               % (len(rows), len(PROBE_CLASSES_PIN)))
    stale = stale_anchors(root, rows)
    if stale:
        rep.fail("V-D2 anchor freshness", "stale anchor(s): %s" % ", ".join(stale))
    else:
        rep.ok("V-D2 anchor freshness", "all %d anchored probe(s) match their target exactly once"
               % len([r for r in rows if r["op"] in ("insert-before", "insert-after", "delete-lines",
                                                     "replace-lines")]))

    nested = os.environ.get(NEST_ENV) == "1"
    group_a(rep, root, args.expect_integrity)
    group_b(rep, root, keep, logs)
    if nested:
        rep.note("V-B4 anchor oracle not re-run here: this is a nested child, whose exit status its parent "
                 "already reads. Round 13 gated this on R13_ANCHOR_ORACLE, an in-band switch that disabled a "
                 "check without saying so; nesting is the same guard and is visible in the verdict line.")
    else:
        group_b4(rep, root, logs)
    if not args.structure_only:
        group_c(rep, root, keep, logs)

    ran = skipped_harness = skipped_open = 0
    executed = set()
    for r in rows:
        if args.only and r["id"] not in args.only.split(","):
            continue
        if r["kind"] == "open":
            skipped_open += 1
            rep.note("uncovered: %s -- %s" % (r["class"], unesc(r["capability"])))
            continue
        if nested and r["kind"] == "verifier":
            continue
        if args.structure_only and r["kind"] in ("harness", "exec"):
            skipped_harness += 1
            continue
        if r["op"] == "none" and r["expect_rc"] != "0":
            rep.fail(r["id"], "the row requires a refusal but applies no mutation, so nothing tests anything")
            continue
        t0 = time.time()
        exec_probe(rep, root, r, logs, keep)
        ran += 1
        executed.add(r["class"])
        rep.note("%s: %.1f s" % (r["id"], time.time() - t0))
    if skipped_open:
        rep.note("%d row(s) of kind=open record an uncovered class and are never executed" % skipped_open)
    if skipped_harness:
        rep.note("structure-only: %d harness/exec row(s) not run, so this is not a complete verdict"
                 % skipped_harness)
    if nested:
        rep.note("nested run (%s=1): verifier rows are not re-entered" % NEST_ENV)
    group_e0(rep, rows, executed,
             set(l[5:].split(" -- ")[0] for l in rep.lines
                 if l.startswith("ok   ") or l.startswith("BAD  ")),
             not (args.structure_only or args.only or nested))
    group_b5(rep, root, logs, nested)

    def finish(code):
        """Per-run scratch is $TMPDIR/r13-verify-<pid>. Before this teardown existed, 1 182 of those
        directories (about 4 GB) piled up on this host, because every nested probe run made one and none
        ever removed it. A nested run's output is already captured in its parent's log files, so the child
        keeps nothing; the top level keeps everything on a refusal, because a refusal nobody can re-read is
        worthless, and keeps everything when --logs asks it to."""
        if args.logs or (code != 0 and not nested):
            sys.stdout.write("     logs: %s\n" % logs)
            return
        shutil.rmtree(keep, ignore_errors=True)
        sys.stdout.write("     logs: discarded %s (pass --logs to keep the per-probe output)\n" % keep)

    # Verdict, plus the self-audit that makes the certified line unforgeable inside this run's own output.
    # Round 13's assert step searched for a SUBSTRING, so a diagnostic that quotes the literal satisfied it
    # (finding F1). The fix has two halves: ci.yml now greps an anchored whole line, and this program counts
    # how many lines it has already written that the same anchored needle matches. If that count is not zero
    # the run refuses itself, because a verdict that can be produced by prose is not evidence of anything.
    hits = [l for l in rep.lines if NEEDLE_RE.match(l)]
    reasons = []
    if args.structure_only:
        reasons.append("--structure-only did not run %d harness/exec row(s)" % skipped_harness)
    if args.only:
        reasons.append("--only selected %d of %d probe row(s)" % (ran, len(rows)))
    if hits:
        rep.fail("V-E3 needle uniqueness", "%d earlier line(s) of this run match the anchored verdict needle "
                                           "ci.yml greps for: %s" % (len(hits), hits[:2]))
    if rep.bad:
        sys.stdout.write("gate outer verifier: FAIL (%d checks, %d bad)\n" % (rep.n, rep.bad))
        finish(1)
        return 1
    if reasons:
        sys.stdout.write("%s (%d checks, 0 bad) -- %s; this line certifies nothing and ci.yml's needle cannot "
                         "match it\n" % (PARTIAL_VERDICT, rep.n, "; ".join(reasons)))
        finish(0)
        return 0
    if nested:
        sys.stdout.write("%s (%d checks, 0 bad)%s\n" % (VERIFIER_PASS, rep.n, NESTED_SUFFIX))
        finish(0)
        return 0
    sys.stdout.write("%s (%d checks, 0 bad)\n" % (VERIFIER_PASS, rep.n))
    finish(0)
    return 0


if __name__ == "__main__":
    sys.exit(main())
