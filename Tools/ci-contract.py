#!/usr/bin/env python3
"""Tools/ci-contract.py -- the CI contract test (SEC-HYGIENE round 10, TASK #256, M2).

What this is
------------
A second reader of `.github/workflows/ci.yml` and `.github/workflows/release.yml`. It asks a semantic
question the round-10 M1 census cannot: not "does a step with this name still exist at this line", but
"could this step still fail the job for the reason it is claimed to fail it".

M1 counts steps and pins positions. A sabotage that preserves every count stays invisible to it, and
seven such sabotages were measured GREEN at the M1 head before this module was written (rows h1, h2, h4,
h5, h6, h7 and h10 of /private/tmp/rs-256-bat/logs/r10-holes/matrix.tsv): the release-gate `grep` turned
into a comment, the same grep made inert behind the shell no-op `:`, `git status --porcelain` piped into
`head -0`, the golden step's `exit 1` rewritten to `exit 0`, `|| true` appended to the version step,
`|| true` appended to the licence check, and `if [[ ! -f "$NOTES" ]]` inverted. Each of those rows is a
rule below, and each rule was checked to fail on its own row.

All expectations live in Tools/release-contract.tsv; this file holds reading logic and nothing else. The
split is deliberate: a legitimate workflow change must move the workflow *and* the table, so the semantic
edit is visible in the diff instead of being absorbed silently by a name-based reader.

Interface
---------
  python3 Tools/ci-contract.py --root DIR --expect-literal "<the line the harness prints>"
* stdout: `contract: <id> ok` per rule, then `CI CONTRACT: PASS (<n> rules, 0 bad)`.
* stderr: `release gate shield ci contract: <id> -- <detail>` per failing rule, then
  `CI CONTRACT: FAIL (<n> rules, <b> bad)`; exit 1.
* exit 2 means "could not evaluate at all" (missing table, missing workflow, interpreter older than 3.8).
  must treat 2 as a refusal. This module never exits 0 without having evaluated every rule.

Limits, stated here as well as in Docs/CI_GATES.md
--------------------------------------------------
It scans YAML *text* under the indentation the frozen workflows actually use (2-space job keys, 6-space
`- name:`, 8-space step keys, 10-space run bodies). It is not a YAML parser: a folded scalar, a flow-style
step map, or an `env:` indirection in the release-gate wiring makes a rule fail loudly rather than pass
quietly -- the safe direction, and the reason this is a second reader rather than the only one. It needs
an interpreter; Tools/test-release-gate.sh locates one (PATH `python3` first, then the absolute fallbacks
it pins) and refuses by name if no Python 3.8+ is reachable, so the contract layer cannot vanish quietly.
The floor is 3.8 because the owner's macOS `/usr/bin/python3` is 3.9.6 while ci.yml:75 guarantees >= 3.10 on
the runner: the same module has to load on both. Standard library only.
"""

import argparse
import fnmatch
import os
import re
import sys

TABLE = "Tools/release-contract.tsv"
TAG = "release gate shield ci contract"
DEFAULT_LITERAL = "release gate fixtures: PASS (17 runs, 0 bad)"


def norm(text):
    """Collapse whitespace and drop double quotes, so `"$NOTES"` and `$NOTES` compare equal."""
    return " ".join(text.replace('"', "").split())


class Step:
    """One workflow step: its name, position, gating properties and run body."""

    def __init__(self, name, line):
        self.name = name
        self.line = line
        self.uses = None
        self.if_ = None
        self.coe = None
        self.body = []
        self.with_ = []
        self.env = []

    def statements(self):
        """(live, inert, commented). Live = a shell would run it. Inert = it starts with the `:` no-op,
        which looks like a check in the diff and fails nothing. Commented = not code at all."""
        live, inert, commented = [], [], []
        for raw in self.body:
            t = raw.strip()
            if not t:
                continue
            if t.startswith("#"):
                commented.append(norm(t))
                continue
            if t.split(" ", 1)[0] == ":":
                inert.append(norm(t))
                continue
            live.append(norm(t))
        return live, inert, commented


def parse_workflow(path):
    """Minimal indent scanner -> (jobs dict in declaration order, raw lines)."""
    with open(path, encoding="utf-8") as fh:
        lines = fh.read().split("\n")
    jobs, order = {}, []
    job = step = None
    collecting = None
    in_jobs = False
    for idx, raw in enumerate(lines, start=1):
        if re.match(r"^jobs:\s*$", raw):
            in_jobs = True
            continue
        if not in_jobs:
            continue
        m = re.match(r"^  ([A-Za-z0-9_-]+):\s*$", raw)
        if m:
            job = {"name": m.group(1), "line": idx, "steps": [], "if": None, "raw_if": [],
                   "needs": [], "coe": None}
            jobs[job["name"]] = job
            order.append(job["name"])
            step = None
            collecting = None
            continue
        if job is None:
            continue
        nm = re.match(r"^      - name: (.*)$", raw)
        um = re.match(r"^      - uses: (.*)$", raw)
        if nm:
            step = Step(nm.group(1).strip(), idx)
            job["steps"].append(step)
            collecting = None
            continue
        if um:
            step = Step("(uses:%s)" % um.group(1).strip(), idx)
            step.uses = um.group(1).strip()
            job["steps"].append(step)
            collecting = None
            continue
        if re.match(r"^      - ", raw):
            step = None
            collecting = None
            continue
        km = re.match(r"^        ([\w-]+):(.*)$", raw)
        if km and step is not None and collecting != "job-if":
            key, val = km.group(1), km.group(2).strip()
            if key == "run":
                if val and val not in ("|", ">", "|-", ">-", "|+", ">+"):
                    step.body = [val]
                    collecting = None
                else:
                    collecting = "run"
            elif key in ("with", "env"):
                collecting = key
            elif key == "uses":
                step.uses = val
            elif key == "if":
                step.if_ = val
                collecting = None
            elif key == "continue-on-error":
                step.coe = val
                collecting = None
            continue
        kj = re.match(r"^    ([\w-]+):(.*)$", raw)
        if kj and step is None:
            key, val = kj.group(1), kj.group(2).strip()
            if key == "if":
                folded = val in ("", ">-", ">", "|", "|-")
                job["if"] = "" if folded else val
                job["raw_if"] = [] if folded else [val]
                collecting = "job-if" if folded else None
            elif key == "needs":
                job["needs"] = [x.strip() for x in val.strip("[]").split(",") if x.strip()]
                collecting = None
            elif key == "continue-on-error":
                job["coe"] = val
                collecting = None
            continue
        if collecting == "run" and step is not None:
            if re.match(r"^          ", raw) or not raw.strip():
                step.body.append(raw)
            else:
                collecting = None
            continue
        if collecting in ("with", "env") and step is not None:
            if re.match(r"^          ", raw) or re.match(r"^            ", raw):
                (step.with_ if collecting == "with" else step.env).append(raw.strip())
            else:
                collecting = None
            continue
        if collecting == "job-if" and job is not None:
            if re.match(r"^      ", raw):
                job["raw_if"].append(raw.strip())
            else:
                job["if"] = " ".join(job["raw_if"])
                collecting = None
            continue
    for j in jobs.values():
        if not j["if"] and j["raw_if"]:
            j["if"] = " ".join(j["raw_if"])
    return jobs, order, lines


def load_table(path):
    vals = {}
    with open(path, encoding="utf-8") as fh:
        for raw in fh:
            row = raw.rstrip("\n")
            if not row or row.startswith("#"):
                continue
            parts = row.split("\t")
            if len(parts) < 2 or parts[0] == "kind":
                continue
            vals.setdefault(parts[0], []).append(parts[1])
    return vals


def one(vals, key):
    got = vals.get(key) or []
    if len(got) != 1:
        raise KeyError("%s: contract table holds %d rows for %r, expected exactly 1" % (TAG, len(got), key))
    return got[0]


def named(steps, name):
    return [s for s in steps if s.name == name]


def case_alternatives(lines, fn_name):
    """The `case "$1" in` pattern list of a shell function, as a list of globs, or None."""
    start = None
    for i, l in enumerate(lines):
        if l.strip().startswith(fn_name + "()"):
            start = i
            break
    if start is None:
        return None
    body, depth = [], 0
    for l in lines[start:]:
        depth += l.count("{") - l.count("}")
        if depth <= 0 and l.strip() == "}" and body:
            break
        body.append(l)
    ci = None
    for i, l in enumerate(body):
        if re.match(r'^\s*case\s+"?\$1"?\s+in\b', l):
            ci = i
            break
    if ci is None:
        return None
    chunk = []
    for l in body[ci + 1:]:
        if re.match(r"^\s*esac\b", l):
            break
        chunk.append(l.strip())
    joined = " ".join(chunk).replace("\\", " ")
    out = []
    for piece in joined.split("|"):
        pat = re.sub(r"\)\s*return\s+\d+.*$", "", piece).strip().replace('"', "").replace("'", "")
        if pat:
            out.append(pat)
    return out


def upload_sha_baselines(steps):
    """Basenames of every `*.sha256` path an upload-artifact step publishes."""
    out = []
    for s in steps:
        if not (s.uses or "").startswith("actions/upload-artifact@"):
            continue
        for w in s.with_:
            base = os.path.basename(w)
            if base.endswith(".sha256"):
                out.append(base)
    return out


def evaluate(vals, ci_steps, ci_job, rel_job, rel_all_steps, rel_lines, expect_literal):
    """Return [(rule_id, ok, detail), ...]. Absence is always a failing rule, never a skipped one."""
    r = []

    def add(rid, ok, detail=""):
        r.append((rid, bool(ok), detail))

    gate_name = one(vals, "gate_step_name")
    assert_name = one(vals, "assert_step_name")
    golden_name = one(vals, "golden_step_name")
    log = norm(one(vals, "ci_log_file"))
    soft = [norm(x) for x in vals.get("soft_fail", [])]

    gate = named(ci_steps, gate_name)
    ast = named(ci_steps, assert_name)
    golden = named(ci_steps, golden_name)
    ver = named(ci_steps, one(vals, "version_step_name"))
    lic = named(ci_steps, one(vals, "licence_step_name"))
    tool = named(ci_steps, one(vals, "toolchain_step_name"))

    add("ci-gate-step-exists", len(gate) == 1,
        "found %d steps named %r in job %r" % (len(gate), gate_name, one(vals, "ci_job_conformance")))
    if not gate:
        add("ci-gate-step-strict", False, "no gate step to check")
        return r
    g = gate[0]
    glive, ginert, gcom = g.statements()

    add("ci-gate-step-strict", g.coe != "true" and (ci_job or {}).get("coe") != "true",
        "step continue-on-error=%r, job continue-on-error=%r -- either one discards a refusal"
        % (g.coe, (ci_job or {}).get("coe")))
    add("ci-gate-step-runs", not g.if_, "step if=%r -- a condition can make the gate never execute" % g.if_)
    add("ci-gate-step-pipefail",
        any(norm(one(vals, "gate_pipefail")) == l for l in glive),
        "no bare %r among the executable statements: %s" % (norm(one(vals, "gate_pipefail")), glive))
    add("ci-gate-step-tees-log",
        any(norm(one(vals, "gate_command")) in l for l in glive)
        and any(norm(one(vals, "gate_tee")) in l for l in glive),
        "the harness must run and append to %r; statements: %s" % (log, glive))

    add("ci-assert-step-exists", len(ast) == 1, "found %d steps named %r" % (len(ast), assert_name))
    if ast:
        a = ast[0]
        alive, ainert, acom = a.statements()
        add("ci-assert-step-executable", bool(alive),
            "%d executable, %d `%s`-no-op, %d comment-only line(s): an inert body cannot fail a job "
            "and no file changes, so the tree-clean step cannot see it either (inert=%s commented=%s)"
            % (len(alive), len(ainert), one(vals, "inert_statement"), len(acom), ainert, acom))
        want = "%s %s '%s' %s" % (one(vals, "assert_verb"), one(vals, "assert_flag"), expect_literal, log)
        hit = [l for l in alive if l == norm(want)]
        add("ci-assert-literal-exact", len(hit) == 1,
            "expected exactly one statement equal to %r, found %d of %d executable line(s): %s"
            % (norm(want), len(hit), len(alive), alive))
        flags = re.findall(r"-\w+", " ".join(alive))
        add("ci-assert-flag-anchored", bool(hit) and
            any(all(c in f.lstrip("-") for c in "qxF") for f in flags),
            "the assertion must be whole-line and fixed-string (-qxF); flags seen: %s"
            % re.findall(r"-\w+", " ".join(alive)))
        add("ci-assert-step-hard", not any(s in l for l in alive for s in soft),
            "a soft-fail token in an asserting step body means the verdict cannot fail the job")
        add("ci-assert-after-gate", a.line > g.line,
            "assert step at line %d is not after the gate step at line %d" % (a.line, g.line))

    add("ci-golden-step-exists", len(golden) == 1, "found %d steps named %r" % (len(golden), golden_name))
    if golden:
        s = golden[0]
        slive, sinert, scom = s.statements()
        gtest = norm('if [ -n "$(%s)" ]; then' % one(vals, "golden_test"))
        hits = [l for l in slive if l == gtest]
        add("ci-golden-test-live", len(hits) == 1,
            "expected exactly one bare test %r (a pipe into head/tail/grep voids it); executable: %s"
            % (gtest, slive))
        add("ci-golden-refusal-reachable",
            any(norm(one(vals, "golden_refusal")) == l for l in slive)
            and not any(re.search(r"\bexit\b", l) and not re.search(r"\bexit 1\b", l) for l in slive),
            "the golden step must refuse with `exit 1` and contain no other exit status; statements: %s" % slive)
        add("ci-golden-after-gate", s.line > g.line,
            "golden step at line %d is not after the gate step at line %d" % (s.line, g.line))

    for rid, found, cmd in (("ci-version-step-live", ver, one(vals, "version_command")),
                            ("ci-licence-step-live", lic, one(vals, "licence_command"))):
        add(rid + "-exists", len(found) == 1, "found %d steps" % len(found))
        if found:
            slive, sinert, scom = found[0].statements()
            exact = [l for l in slive if l == norm(cmd)]
            offenders = [l for l in slive if any(s in l for s in soft)]
            add(rid, bool(exact) and not offenders,
                "expected a bare statement %r; exact matches %d, soft-fail lines %s"
                % (norm(cmd), len(exact), offenders or [s for s in soft if any(s in l for l in slive)]))

    add("ci-toolchain-gates-python", bool(tool)
        and any(one(vals, "toolchain_guard") in l for l in tool[0].statements()[0]),
        "the %r step must assert %r, because the contract layer needs an interpreter"
        % (one(vals, "toolchain_step_name"), one(vals, "toolchain_guard")))

    # ---------------- release.yml ----------------
    steps = (rel_job or {}).get("steps", [])
    rgate = named(steps, one(vals, "rel_gate_step_name"))
    add("rel-gate-step-exists", len(rgate) == 1, "found %d steps named %r in job %r"
        % (len(rgate), one(vals, "rel_gate_step_name"), one(vals, "rel_job")))
    if rgate:
        s = rgate[0]
        # Every structural rule below reads *executable statements*, never the raw body. Measured reason:
        # the gate step's own comments at release.yml:201/:213/:253 quote `sha256sum -c --strict`, so a body
        # wide substring search reports the flag is present after row x10 deletes it from the only line that
        # runs it. This is round 9's corpus rule (Docs/CI_GATES.md, "code corpus excludes comments") applied
        # to the workflow: prose is not evidence.
        slive, sinert, scom = s.statements()
        body_all = " ".join(slive)
        add("rel-gate-step-strict", s.coe != "true" and not s.if_
            and norm(one(vals, "rel_gate_pipefail")) in body_all,
            "step continue-on-error=%r if=%r pipefail=%s" % (s.coe, s.if_,
                                                            norm(one(vals, "rel_gate_pipefail")) in body_all))
        add("rel-strict-verify-present", norm(one(vals, "rel_strict_verify")) in body_all,
            "the release gate must verify with %r; without --strict a missing file exits 0"
            % one(vals, "rel_strict_verify"))
        add("rel-manifest-glob-computed",
            norm(one(vals, "rel_manifest_glob")) in body_all
            and norm(one(vals, "rel_manifest_count")) in body_all,
            "the manifest set must be globbed (%r) and measured (%r), never enumerated"
            % (one(vals, "rel_manifest_glob"), one(vals, "rel_manifest_count")))
        nums = re.findall(r"\$\{#manifests\[@\]\}\s*-eq\s+(-?\d+)", " ".join(s.body))
        add("rel-manifest-count-not-hardcoded", all(n == "0" for n in nums) and bool(nums),
            "manifest array compared against literal(s) %s; only emptiness (0) is computed-safe" % nums)
        alts = case_alternatives(rel_lines, one(vals, "rel_allow_fn"))
        want = int(one(vals, "rel_allow_count"))
        add("rel-allow-list-count", alts is not None and len(alts) == want,
            "%s() holds %s pattern(s), contract says %d: %s"
            % (one(vals, "rel_allow_fn"), "unreadable" if alts is None else len(alts), want, alts))
        # The upload steps live in the BUILD jobs (arm64 :55-61, x86_64 :85-91, windows :154-162), not
        # in the release job, so the sync check must read every job in the file. release.yml:294 says the
        # same thing in prose: "Keep these four patterns in sync with the upload globs in this file".
        uploads = upload_sha_baselines(rel_all_steps)
        if alts is not None:
            uncovered = sorted(a for a in alts if not any(fnmatch.fnmatchcase(a, u) for u in uploads))
            unlisted = sorted(u for u in uploads if not any(fnmatch.fnmatchcase(a, u) for a in alts))
            add("rel-allow-list-matches-uploads", not uncovered and not unlisted,
                "allow-listed patterns no upload step publishes: %s; uploaded *.sha256 sidecars absent "
                "from the allow-list (the gate would refuse them as unlisted): %s" % (uncovered, unlisted))
        else:
            add("rel-allow-list-matches-uploads", False, "allow-list unreadable")
        add("rel-manifest-emptiness-refusal",
            any("contains no *.sha256 manifest" in l for l in slive)
            and len([l for l in slive if re.match(r"^exit 1$", l)]) >= 4,
            "the gate must refuse an empty artifacts/ directory and keep at least four bare exit-1 refusals "
            "(found %d)" % len([l for l in slive if re.match(r"^exit 1$", l)]))
    jif = norm((rel_job or {}).get("if") or "")
    add("rel-tag-guard", norm(one(vals, "rel_tag_guard")) in jif,
        "job %r condition lacks %r, so a dispatch or branch push could publish: %s"
        % (one(vals, "rel_job"), one(vals, "rel_tag_guard"), jif[:200] or "no condition"))
    needs = sorted((rel_job or {}).get("needs") or [])
    add("rel-result-and-cancel-guards",
        norm(one(vals, "rel_cancel_guard")) in jif and norm(one(vals, "rel_result_guard")) in jif
        and needs == sorted(one(vals, "rel_needs").split()),
        "needs=%s; condition must carry %r and %r" % (needs, one(vals, "rel_cancel_guard"),
                                                      one(vals, "rel_result_guard")))
    rver = named(steps, one(vals, "rel_version_step_name"))
    add("rel-version-step-exists", len(rver) == 1, "found %d steps named %r"
        % (len(rver), one(vals, "rel_version_step_name")))
    if rver:
        slive, sinert, scom = rver[0].statements()
        add("rel-version-step-live",
            any(l == norm(one(vals, "rel_version_command")) for l in slive)
            and not any(x in l for l in slive for x in soft),
            "the release job must run %r as a bare statement; executable: %s"
            % (norm(one(vals, "rel_version_command")), slive))

    pub = named(steps, one(vals, "rel_publish_step_name"))
    add("rel-publish-step-exists", len(pub) == 1, "found %d steps named %r"
        % (len(pub), one(vals, "rel_publish_step_name")))
    if pub:
        slive, sinert, scom = pub[0].statements()
        add("rel-publish-step-strict", pub[0].coe != "true" and not pub[0].if_,
            "Publish step continue-on-error=%r if=%r -- either one turns a failed publish into a green job"
            % (pub[0].coe, pub[0].if_))
        guard = norm(one(vals, "rel_notes_guard"))
        pos = [i for i, l in enumerate(slive) if l == guard]
        add("rel-notes-guard-negative", len(pos) == 1,
            "expected exactly one statement equal to %r; a reversed or deleted guard turns the missing-notes "
            "refusal into a silent pass; executable: %s" % (guard, slive))
        if pos:
            nxt = slive[pos[0] + 1:pos[0] + 3]
            add("rel-notes-refusal-reachable", any(norm(one(vals, "rel_notes_refusal")) == l for l in nxt),
                "no bare `exit 1` inside the notes guard block; next statements: %s" % nxt)
        else:
            add("rel-notes-refusal-reachable", False, "guard absent, so its refusal is unreachable")
        add("rel-publish-command", any(norm(one(vals, "rel_publish_command")) in l for l in slive),
            "the Publish step must still run %r" % norm(one(vals, "rel_publish_command")))
    # The table is data this reader owns and the shell reads for a different purpose: Tools/release-contract.tsv
    # carries the git blob ids of both workflow files, which Tools/test-release-gate.sh re-derives with
    # `git hash-object`. Pinning the SHAPE of those rows here means deleting them to evade the shell check
    # makes this reader refuse as well -- the two readers watch each other's input instead of both trusting
    # one file to stay intact.
    for kind, rule_id in (("ci_blob", "table-pins-ci-blob"), ("rel_blob", "table-pins-rel-blob")):
        got = vals.get(kind) or []
        v = got[0] if len(got) == 1 else None
        add(rule_id, bool(v is not None and re.fullmatch(r"[0-9a-f]{40}", v)),
            "%s must be exactly one 40-hex git blob id row in Tools/release-contract.tsv, found %d (%r)"
            % (kind, len(got), v))
    return r


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", default=".")
    ap.add_argument("--expect-literal", default=DEFAULT_LITERAL)
    args = ap.parse_args()

    if sys.version_info < (3, 8):
        sys.stderr.write("%s needs Python 3.8+, found %s\n"
                         % (TAG, ".".join(map(str, sys.version_info[:3]))))
        return 2
    tpath = os.path.join(args.root, TABLE)
    if not os.path.isfile(tpath):
        sys.stderr.write("%s: %s is missing, so no contract rule can be evaluated\n" % (TAG, TABLE))
        return 2
    try:
        vals = load_table(tpath)
        cip = os.path.join(args.root, norm(one(vals, "ci_file")))
        relp = os.path.join(args.root, norm(one(vals, "release_file")))
    except Exception as exc:  # noqa: BLE001
        sys.stderr.write("%s: %s is unreadable: %s\n" % (TAG, TABLE, exc))
        return 2
    for p in (cip, relp):
        if not os.path.isfile(p):
            sys.stderr.write("%s: %s is missing, so the contract cannot be evaluated\n" % (TAG, p))
            return 2
    ci_jobs, _, _ = parse_workflow(cip)
    rel_jobs, _, rel_lines = parse_workflow(relp)
    conf_name = norm(one(vals, "ci_job_conformance"))
    conf = ci_jobs.get(conf_name)
    if conf is None:
        sys.stderr.write("%s: job %r is absent from %s, so nothing runs %r\n"
                         % (TAG, conf_name, one(vals, "ci_file"), one(vals, "gate_command")))
        return 1
    rel_job = rel_jobs.get(norm(one(vals, "rel_job")))
    if rel_job is None:
        sys.stderr.write("%s: job %r is absent from %s\n" % (TAG, one(vals, "rel_job"), one(vals, "release_file")))
    rel_all_steps = [st for j in rel_jobs.values() for st in j["steps"]]
    results = evaluate(vals, conf["steps"], conf, rel_job, rel_all_steps, rel_lines, args.expect_literal)
    bad = [x for x in results if not x[1]]
    for rid, ok, detail in results:
        if ok:
            sys.stdout.write("contract: %s ok\n" % rid)
        else:
            sys.stderr.write("%s: %s -- %s\n" % (TAG, rid, detail))
    if bad:
        sys.stderr.write("CI CONTRACT: FAIL (%d rules, %d bad)\n" % (len(results), len(bad)))
        return 1
    sys.stdout.write("CI CONTRACT: PASS (%d rules, 0 bad)\n" % len(results))
    return 0


if __name__ == "__main__":
    sys.exit(main())
