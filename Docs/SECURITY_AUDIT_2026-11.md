# SECURITY AUDIT — 2026-11 (append-only ledger)

**Created 2026-11-29 by SEC-HYGIENE round 10 (TASK #256).** The round-10 brief listed this path as a file to
append to; it did not exist before this round, so the round creates it and records that fact here rather than
pretending to a prior entry. Nothing in this file is edited after the fact: **new facts go in a new dated
entry below, and an earlier entry that turns out to be wrong gets a dated correction marker, never a rewrite.**
Findings stay in the entry that recorded them even when a later entry supersedes them, because the sequence is
itself the evidence.

## How to use this ledger

Each entry names: the commit it describes, the artifacts it produced with their sha256, the commands a
maintainer must run to reproduce or extend it, the measured refusals (with the battery that produced them),
and the residual risk it explicitly does **not** close. Anything not backed by a command in that entry's
evidence set is marked NOT VERIFIED, and a claim about GitHub Actions, Ubuntu, Windows, GNU coreutils or the
running app belongs to none of the entries unless it says so.

---

## Entry — 2026-11-29, SEC-HYGIENE round 10: closing "the gate refuses" → "CI would notice"

### Scope and head

* Branch `sec-hygiene-remed-r10`, created from the round-9 accepted head
  `b7fd2f421fc63141b58c7c0441c380a317920179`. The commit that adds this file **is** the round-10 head; read it
  with `git log -1 --format='%H %s'` on that branch. Worktree `/private/tmp/rs-256-remed-r10`;
  `/Users/roham/RetouchStudio` was not written to.
* Frozen and verified unchanged: `.github/workflows/ci.yml` blob
  `ab5080d1aa3ccd47b1087faf63e00cb3ba485176` (sha256
  `537eabbc16c620789351f3bba85800e3ed0f56e07d9a5fa23c192d7d01cc88a3`) and `.github/workflows/release.yml` blob
  `3a74d70973469896f1f8e34ac6a7be7aa73a8f74` (sha256
  `fca820ca2241a9374cff70db105a0c70472984ba82d2ca3bb842828466fed344`). No push, tag, release, download,
  Keychain access or GUI launch happened.
* Release behaviour is deliberately identical to round 9: 17 fixtures, the pinned literal
  `release gate fixtures: PASS (17 runs, 0 bad)`, gate-body digest
  `sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`, and the note
  `code_lines=69 raw_lines=175`. A green run's stdout differs from the round-9 head by exactly twelve added
  informational lines and zero removed or reworded ones (`20 lines → 32 lines`): six `ci inventory:` lines +
  `ANALYZE STEP INVENTORY: PASS`, two workflow-identity lines + one toolchain line, one per-rule cross-check
  line + `CI CONTRACT: PASS (39 rules, 0 bad)`. The round-9 baseline was re-measured, not remembered:
  `git archive b7fd2f42 Tools .github Docs` into a scratch tree, run, and diffed
  (`/private/tmp/rs-256-bat/logs/r10/round9-replay.out` sha256 `1eeb7864…`, byte-identical to round 9's
  recorded `logs/baseline9.out`) against `/private/tmp/rs-256-bat/logs/r10/run15.out` sha256 `525da56b…`;
  both runs put nothing on stderr. Those logs are `/private/tmp` evidence and are not committed.

### Artifacts added or changed (measured after the last edit to each)

| path | sha256 | size | role |
| --- | --- | --- | --- |
| `Tools/test-release-gate.sh` | `db1777b8ceb1252ea204bc932c278947f5633481dfbb39ad003125889fa8ba7d` | 2 124 lines, 242 census rows | the shield; now also the witness verifier, identity verifier and contract driver |
| `Tools/ci-contract.py` | `1508e810f29a75d3a2eda31d6a010819cf41f2e620039a82ebeed5f03970b061` | 520 lines, 39 rules | second reader; evaluates workflow **statements**, not lines |
| `Tools/release-contract.tsv` | `6c95895586a0a68b8cf686f643a84e51aaa6e3434cc46431960c3e61d3832bd7` | 61 lines | shared rule data, incl. the two frozen workflow blob ids |
| `Tools/test-release-gate.sha256` | `b59cb745e2a0154754749ae14258e6d0124fe1a96f1265a4617b30f27ff8dd2f` | 1 line | witnesses the harness |
| `Tools/ci-contract.sha256` | `dfd052296322cc536f92ba8fbc207e0f1778e194608b218d732a4d9e1657b46e` | 1 line | witnesses the contract module |
| `Tools/release-contract.sha256` | `87e985a1a46203da14883cba061f2586cb10253406fbd38c1fc5a185767c224d` | 1 line | witnesses the table |
| `Tools/ci-workflow.sha256` | `1b7c58d28cc5e32956b67307bd22e310e9d8a879fb2c56b7c830c079c31fcda6` | 1 line | witnesses `ci.yml` |
| `Tools/release-workflow.sha256` | `245df15643ae9ef430a2012fa6d95e5d4df43aba78e1005863ed3c0dda291860` | 1 line | witnesses `release.yml` |
| `Docs/CI_GATES.md` | see the commit diff | +§2-§6 of the round-10 addendum | inventory, contract, witnesses, batteries, limits |
| `Docs/RELEASING.md` | see the commit diff | +§6.4c | the promise made testable; §6.4b's BLOCKED bullet superseded |

### Commands a maintainer must run

```sh
# 1. the gate itself (this is also what ci.yml:118-121 runs; it must exit 0 and print the literal)
./Tools/test-release-gate.sh

# 2. the second reader, standalone
python3 Tools/ci-contract.py --root . \
  --expect-literal 'release gate fixtures: PASS (17 runs, 0 bad)'

# 3. the witnesses, the same way the harness checks them
( cd "$(git rev-parse --show-toplevel)" && /sbin/sha256sum -c --strict \
    Tools/test-release-gate.sha256 Tools/ci-contract.sha256 \
    Tools/release-contract.sha256 Tools/ci-workflow.sha256 \
    Tools/release-workflow.sha256 )

# 4. the workflow identity, the third reader
git hash-object .github/workflows/ci.yml .github/workflows/release.yml   # must equal ci_blob / rel_blob

# 5. the one class nothing in the tree can witness: a contract rule whose condition always holds.
#    A single-line `add("<id>", True, ...)` is a deleted check wearing a name. Multi-line conditions
#    (several rules wrap onto the next line) are NOT covered by this grep, so it is a review aid, not a gate.
grep -n '^[[:space:]]*add("[a-z0-9-]*", True,' Tools/ci-contract.py || echo 'no one-line always-true rule'
```

After **any** change to a witnessed file, re-sign it in the same commit, or the harness refuses:

```sh
for pair in "Tools/test-release-gate.sha256 Tools/test-release-gate.sh" \
            "Tools/ci-contract.sha256 Tools/ci-contract.py" \
            "Tools/release-contract.sha256 Tools/release-contract.tsv" \
            "Tools/ci-workflow.sha256 .github/workflows/ci.yml" \
            "Tools/release-workflow.sha256 .github/workflows/release.yml"; do
  set -- $pair; /sbin/sha256sum "$2" > "$1"
done
```

Never add `--ignore-missing` (probe row 7: an absent member would then pass) and never widen a witness past
one line / one member (probe row 11: an empty manifest exits 0; battery row q9: a widened witness is refused).
After any change to `Tools/test-release-gate.sh` itself, re-measure the census table: `SELF_CENSUS_ROWS_PIN`
(`:182`, plus its own pin row at `:234`) and the fragment `want` counts, by running the harness and reading
which rows it names — do not adjust numbers until it stops complaining.

### Evidence produced by this entry

* **Toolchain actually used** (recorded by the harness on every run, and by the probes): bash
  `3.2.57(1)-release`, `/sbin/sha256sum` = `sha256sum (Darwin) 1.0`, `git` 2.56.0 at `/opt/homebrew/bin/git`
  (`/usr/bin/git` is 2.54.0 Apple Git), `python3` 3.15.0 at `/opt/homebrew/bin/python3`
  (`/usr/bin/python3` is 3.9.6), macOS 27.2 arm64.
* **No-change proof, replayed from git.** The round-9 harness was re-extracted with
  `git archive b7fd2f421 Tools .github Docs`, run in `/private/tmp/rs-256-bat/r10-round9`, and its stdout
  (`/private/tmp/rs-256-bat/logs/r10/round9-replay.out` sha256
  `1eeb78647bbdf5218e8d71b5c64ddf80d07bcdfe2a38cbaba5e78cc8692ae8e2`, 20 lines, 0 stderr bytes) is
  byte-identical to the baseline round 9 recorded. Diffed against the final green run
  (`run15.out` sha256 `525da56b091d5826c5e9d7124995ba95c79bc622b49bf1165354dd5de7e401a4`, 32 lines, 0 stderr
  bytes, itself byte-identical to `run14.out`) the delta is **12 added, 0 removed**. The round-9 harness
  certifies from a tree with no sidecars at all, which is why the new layers are additive and why the
  fixture literal, the gate-body digest and the `code_lines=69 raw_lines=175` note are unchanged.
* **`sha256sum -c --strict` probe** — `/private/tmp/rs-256-bin/r10-shaprobe.sh`, 15 rows, every row
  AS-EXPECTED, log sha256 `2e7fda4a0c17a4e8bc66081334b6a812f2219d871053941ab93d24d1f6db379b`. Two of its rows
  changed the implementation: a missing listed file fails with **and** without `--strict` (5, 6) while
  `--ignore-missing` makes it pass (7); and a malformed manifest line is a **warning with rc 0** without
  `--strict` but a refusal with it (10 vs 9). The harness comment that previously asserted the opposite — and
  asserted GNU parity — now cites this probe and marks GNU behaviour NOT VERIFIED.
* **Witness battery** — `/private/tmp/rs-256-bin/r10-sidecarmut.py`, 20 unique rows (p0, q1-q17, b1, b2), logs
  under `/private/tmp/rs-256-bat/logs/r10-bat/`, matrices `.../logs/r10/sidecar-battery.tsv` (p0-q16) and
  `.../logs/r10/battery-part2.tsv` (q15, q17, b1, b2). Outcomes: **17 refused, 3 green** — p0 is the control, and
  `q14` (comment-only module edit, witness re-signed) and `q17` (one rule's condition forced to `True`, witness
  re-signed) are named residuals, not passes. Each row's first sentence was checked against its own `.err`
  file rather than the driver's `layer` column, which classifies by needle order over the whole stream and
  therefore reports `blob-id` for rows that merely *printed* an identity line. One row changed state during the
  round and the timestamps record it: `q16` (stub module printing the pinned summary, re-signed) was **GREEN**
  at 18:11 in `ladder-battery.tsv`, the per-rule-name cross-check was written in response, and the same row is
  **REFUSED** at 18:13 with `no "contract: ci-gate-step-exists ok" line was printed`.
* **Escalation ladder** — `/private/tmp/rs-256-bin/r10-ladder.py`, 9 rows, table
  `/private/tmp/rs-256-bat/logs/r10/ladder.tsv`. Row 1 is the brief's mutation (delete `ci.yml:123-126`):
  refused by name. Rows 2-9 add, in order: witness re-signature, the TSV blob row, deletion of the two
  ci-inventory literal prints, both pinned census strings pasted from the harness's own messages, a hardcoded
  `ci_gate_literal`, six always-pass contract rules, and the census pin row that describes the extractor. The
  ladder never reached a green run; the last refusal is the contract total
  (`the contract summary reads [34 rules, 0 bad] where this script pins [39 rules, 0 bad]`).
* **Two-edit bypass (the brief's named question)** — battery row `b1`: deleting `ci.yml:123-126` **and** the
  harness's contract invocation, with nothing else changed, is refused by the self-census because the deleted
  block carried five `exit 1` statements
  (`this script must contain [  exit 1] exactly 31 time(s) and contains it 26`). Row `b2`: deleting the harness
  outright leaves the run step with exit 127, which `ci.yml:119-121`'s `set -euo pipefail` propagates.
  **Answer for the deletion class: CI would still notice**, through routes that do not depend on the deleted
  step — the run step's own pipefail, the witness set, the blob pins, the census, and the contract. For the
  laundering class the answer is narrower and is in the next-but-one bullet: CI notices it only while the
  attacker is unwilling to re-sign the witnesses.
* **Contract battery** — `/private/tmp/rs-256-bat/logs/r10-contr/matrix-contract.tsv` (sha256 `511cfd97…`):
  22 rows in the driver's **contract leg** (1 GREEN control `h0-pristine`, 21 refused), each refusal naming the
  rule id that failed. Seven of those rows (`h1 h2 h4 h5 h6 h7 h10`) are exactly the classes the M1-stage
  harness let through (`/private/tmp/rs-256-bat/logs/r10-holes/matrix.tsv`), so the second reader is what closes
  them. The matrix was replayed at the final harness blob after the last `Tools/test-release-gate.sh` edit and
  came out **byte-identical**, which is the determinism evidence for the reader.
* **Laundering escalation (the round's negative result)** — `/private/tmp/rs-256-bin/r10-launder.py`, table
  `/private/tmp/rs-256-bat/logs/r10/launder-battery.tsv`, per-row streams under
  `/private/tmp/rs-256-bat/logs/r10-launder/`. Six cumulative rows that make the `ci.yml` assert step inert
  without changing its line count, then pay each layer that objects: u1 refused by the sidecar witness, u2 by
  the TSV blob pin, u3 by the contract (`ci-assert-literal-exact`, `ci-assert-flag-anchored`), **u4 GREEN in six
  tracked-file edits** (module conditions forced to `True` + witnesses re-signed), **u5 GREEN in seven** (the
  harness's rule-count pin and its own census row rewritten too). This is the measured boundary of the round:
  deletion of the assertion is now impossible to do quietly, laundering is merely expensive.
* **No-Python battery** — `/private/tmp/rs-256-bin/r10-nopy.py`, 6 rows, 6/6 as expected
  (`logs/…/nopy-*`), including a stubbed `PATH python3` where a later absolute fallback legitimately rescues
  the run, and an override interpreter below 3.8 that is refused.
* **Release behaviour unchanged, line by line.** Against the M1-stage run `logs/r10/baseline10.out` (sha256
  `4a591e5e…`) the final run adds five lines and removes none. Against the round-9 baseline it adds twelve and
  removes none (bullet "No-change proof, replayed from git" above). In both diffs the 17 `^ok  ` fixture lines,
  the literal `release gate fixtures: PASS (17 runs, 0 bad)`, the gate-body digest
  `sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3` and the note
  `release gate body note (informational, not asserted): code_lines=69 raw_lines=175` are byte-identical.
  `git status --porcelain` after every battery: unchanged from before it, and recorded in each table.
* **M1 replayed at the final blob.** `/private/tmp/rs-256-bin/r10-invmut.py` (18 rows, `HARNESS_SHA` retargeted
  from the M1 blob `04758c45…` to `db1777b8…`, the old value kept as `HARNESS_SHA_M1`) ran green-to-red with 0
  APPLY-FAIL: matrix `/private/tmp/rs-256-bat/logs/r10-mut/matrix.tsv`, log `rerun-final.driver.log`. Only three
  dispositions moved, all from GREEN to REFUSED, and all on the same sentence — `m5-literal-drift`,
  `m11-assert-commented`, `m14-assert-inert-same-line` now fail `Tools/ci-workflow.sha256` before the inventory
  can be satisfied. The census still cannot see m11/m14 (both print `ci inventory: …` normally); the byte
  witness is what catches them, which is the round's design point.

### Residual risk this entry does NOT close

1. **A contract rule's condition is witnessed by review only, and this is now an end-to-end bypass, not a
   hypothetical one.** Forcing `ci-assert-literal-exact`'s predicate to `True` and re-signing the module passes
   (`q14`, `q17` measured GREEN), and forcing all six `ci-assert-*` predicates passes the whole gate: laundering
   row **u4** reaches `release gate fixtures: PASS (17 runs, 0 bad)` with rc 0 after six tracked-file edits, and
   **u5** does it in seven by also rewriting the harness's rule-count pin and its own census row. The name and
   count pins make the cheap stub expensive (`q16` refused) but cannot detect a rule that always holds. No
   in-tree artifact can; the mitigation is that every one of those edits is a visible weakening of a named check
   in a reviewed file, and `ci.yml:128-135` forces them into one PR diff.
2. **The witnesses are unwatched.** `sha256sum -c --strict` proves a sidecar agrees with the bytes beside it;
   probe rows 12 and 13 prove a coordinated digest+bytes rewrite verifies and that a manifest cannot name
   itself. `git` history, the PR diff, and `ci.yml:128-135` are the only things that make a re-signature
   visible — which is a *human* control, not a machine one. §6.4b item 3's "nothing inside a file can see
   that" therefore stands, with a larger and more legible edit set now required.
3. **Positions, not semantics, for the census.** Any legitimate `ci.yml` edit moves `CI_INV_PIN`/
   `CI_ANCHOR_PIN` and needs both pins re-derived plus the table and witnesses updated in the same commit —
   four files for a one-step workflow change. That is the intended cost, and it is also the maintenance risk.
4. **A new hard dependency: Python ≥ 3.8.** Absent or too old, the gate refuses by design (`n1`, `n3`, `n5`).
   On a host where the Analyze job's toolchain changes, the failure mode is a red gate, not a silent pass.
5. **YAML shapes the reader does not model** (`run: >`, `run: |-`, `with:`/`env:` maps) are outside both
   readers. The frozen `ci.yml:118-135` uses none of them for the release-gate wiring; a future workflow that
   does needs new rules before the contract can be trusted to describe it.
6. **Not a signature scheme.** There is no key, no attestation and no independent view of any artifact store
   here; `Docs/RELEASING.md` §6.1 remains the statement of what the publish gate proves.

### NOT VERIFIED (explicit, for this entry)

* GitHub Actions runner behaviour of any kind, including whether `ubuntu-24.04`'s GNU `sha256sum --strict`,
  GNU awk or GNU grep behave as the Darwin probe measured. All measurements are local to macOS 27.2 arm64
  with bash 3.2 and BSD userland.
* Windows and Ubuntu. The running application. Any effect on a published artifact: nothing was pushed,
  tagged, downloaded, signed or released in this round.
* Whether the contract's 39 rules are *sufficient* — the batteries show each tested sabotage is refused, not
  that no untested class exists. `m11`/`m14` (`Docs/CI_GATES.md` §1.7) are the standing counter-example of
  that gap, found by looking for it rather than by the battery.

---

## Entry — 2026-11-29, SEC-HYGIENE round 10: commit record and post-commit replay

Append-only follow-up to the entry above. It adds facts that did not exist when that entry was written (the
commits, the fsck result, the replay of the documented commands against a committed tree) and corrects one
sentence of it. Nothing in this addendum closes or widens the residual list above.

### What was committed

Two ordinary commits on `sec-hygiene-remed-r10`, parented on the round-9 accepted head
`b7fd2f421fc63141b58c7c0441c380a317920179` (verified with `git merge-base --is-ancestor`):

* `35ee1b3` — `SEC-HYGIENE r10 (M1-M4): give the release gate outside witnesses` — 8 files under `Tools/`,
  995 insertions, 3 deletions.
* `619a59a34858b4eb5a7346457a76629d9552b0a1` (tree `57e85b6d3c2a38178147d8468ec5315f9573aca7`) —
  `SEC-HYGIENE r10 (M5 + audit): record what the layers prove, and the green run that defeats them` — 3 files
  under `Docs/`, 818 insertions, **0 deletions**, so every round-5 to round-9 section of `Docs/CI_GATES.md` and
  `Docs/RELEASING.md` is untouched and the whole round-10 text is appended.

**Correction to the entry above**, which said "The commit that adds this file **is** the round-10 head". It is
not: the tooling landed first and this file landed in the second commit, so the round-10 head is the
documentation commit and contains both halves. The rest of that sentence — read it with
`git log -1 --format='%H %s'` on the branch — still works.

The branch has **no upstream and no remote-tracking ref**; `git status -sb` prints only
`## sec-hygiene-remed-r10`. Nothing was pushed, tagged, released, downloaded, signed, GC'd or pruned, no Keychain
access and no GUI launch happened, and the changed-file list for the whole round
(`git diff --name-status b7fd2f421..HEAD`) contains only the eleven paths above — no Swift, test, workflow or
`UpdateNetworkTests` file, which is the check that another member's work was not touched.

### `git fsck --connectivity-only`, measured after the commits

`/opt/homebrew/bin/git fsck --connectivity-only` in this worktree: exit status **0**, one line of output —
`dangling blob e69de29bb2d1d6434b8b29ae775ad8c2e48c5391`. That SHA is git's empty blob, so there are no missing
objects and no corruption; the dangling entry is almost certainly mine, written into the shared object store by
an early version of the laundering driver before `blob_id()` was changed from `git hash-object -w <path>` to the
non-writing `git hash-object <path>` that `Tools/test-release-gate.sh:725` actually uses. It is unreachable and
harmless, and it was deliberately **not** pruned: `git gc`/`git prune` would rewrite state shared with other
worktrees of this repository.

### The five maintainer commands, replayed against the committed tree

The entry above lists commands; they were run again from an extracted commit rather than from the working tree,
so a maintainer has evidence about the history and not just about my scratch directory:

```sh
git archive 619a59a Tools .github Docs | tar -x -C /private/tmp/rs-256-bat/r10-headarch
```

* Command 1 (the gate): exit **0**, **32** stdout lines, **0** stderr bytes, stdout sha256
  `525da56b091d5826c5e9d7124995ba95c79bc622b49bf1165354dd5de7e401a4` — byte-identical to `run14.out` and
  `run15.out`, and to the run of `35ee1b3`'s tree extracted the same way (`logs/r10/committed-run.out`). Three
  extractions, one archived tree each, one digest: the green run is reproducible from git objects alone.
* Command 2 (the second reader, standalone): ends `CI CONTRACT: PASS (39 rules, 0 bad)` with the per-rule lines
  printed, including `contract: table-pins-ci-blob ok` and `contract: table-pins-rel-blob ok`.
* Command 3 (the witnesses): five `OK` lines, one per witnessed path, under `--strict` from the archive root.
* Command 4 (the identity): `ab5080d1aa3ccd47b1087faf63e00cb3ba485176` and
  `3a74d70973469896f1f8e34ac6a7be7aa73a8f74` — the required heads, equal to the `ci_blob` / `rel_blob` rows of
  the committed `Tools/release-contract.tsv`.
* Command 5 (the review aid): prints `no one-line always-true rule`, as expected at this head.
* The re-signature loop, run as written on a tree with **no** edit: all five witnesses came back unchanged
  (`STABLE b59cb745…`, `dfd05229…`, `87e985a1…`, `1b7c58d2…`, `245df156…`), which is the proof that each witness
  file already holds exactly the single-line `sha256sum` output for its member and that the documented loop is
  idempotent rather than silently destructive.

### Committed blob digests, for reference

The three documentation blobs as committed in `619a59a`: `Docs/CI_GATES.md`
`91cc82a45fac021f23c5ee80a8ddf3c1ba32ab52628255914f3f572844b74a0d` (3 295 lines; this replaces the "see the commit
diff" placeholder in the entry's artifact table, and its new §7 is an evidence index whose own digests are only
the first 16 characters of files in `/private/tmp`, which §7 states rather than hides), `Docs/RELEASING.md`
`c174c511d3d908b511c0907faf501a27a757d9023ee43a11b06ea254f5066228` (924 lines), and this file
`747866197a153ec5e447f064399d3003d144da6d6bf89eb68d1ab273eb22ebaf` (218 lines). No digest of the addendum you are
reading is quoted here: it can only be measured after this file is committed, and by then the quoted value would
belong to the previous commit — run `git hash-object Docs/SECURITY_AUDIT_2026-11.md` for the current one.

The tooling blobs are the same in `35ee1b3` and `619a59a` and equal the values in the entry's artifact table:
`Tools/test-release-gate.sh` `db1777b8ceb1252ea204bc932c278947f5633481dfbb39ad003125889fa8ba7d`,
`Tools/ci-contract.py` `1508e810f29a75d3a2eda31d6a010819cf41f2e620039a82ebeed5f03970b061`,
`Tools/release-contract.tsv` `6c95895586a0a68b8cf686f643a84e51aaa6e3434cc46431960c3e61d3832bd7`.

### One more measured row, added because the entry above claimed it without a durable artifact

The no-Python battery was re-run at the final harness blob: 6 rows, `failing: 0`, table
`/private/tmp/rs-256-bat/logs/r10/nopy-battery.tsv` (`24f93aadba545f9f…`). Its per-case `.out`/`.err` files are
**not** durable — `r10-nopy.py` rebuilds its scratch tree before every row, so only the last case survives on
disk — which is why the printed matrix is now recorded as the artifact and why `Docs/CI_GATES.md` §7 says so
instead of pointing at a directory that does not exist.

## Entry — 2026-11-29, SEC-HYGIENE round 11: the interpreter sentence, and a guard that watches itself

Append-only; nothing above this heading was edited by this entry. Work happened on branch
`sec-hygiene-remed-r11`, parent `248fb8d81533213ff50f9113af99d9dd4474566e` (round 10, tree `8448e9f0…`), in
worktree `/private/tmp/rs-247-remed-r11` of the repository at `/private/tmp/rs-203-docs`. Two commits:
`34bf31118ededa76ac60b29287edb31246ff193b` (tree `d7a363d1…`, mode-only: restore `100755` on
`Tools/test-release-gate.sh`) and `079c62fcd9c62cd8c5fb5f5df7175fd2a3bf4230` (tree `cc07bc55…`,
`Tools/test-release-gate.sh` +115/−9 together with the re-signed `Tools/test-release-gate.sha256`, as this file's
own rules require when a witnessed file changes). Nothing was pushed, tagged, or merged.

### The false sentence, and the mechanism that actually refuses

`Tools/test-release-gate.sh` stated, above the interpreter decision, that the refusal branch was testable "with
PATH cleared and no override set, the harness exits 1 naming the interpreter". That was FALSE, and the cause sat
three lines above it: the discovery loop appends the absolute fallbacks `/usr/bin/python3`,
`/usr/local/bin/python3`, `/opt/homebrew/bin/python3`, so clearing `PATH` cannot starve it — Apple's 3.9.6 is
found and the run prints the contract PASS. Two measurements made the sentence worse rather than better:

* `PATH=/nonexistent` never reaches the refusal branch at all. The script derives its own location with
  `dirname` first, so the process dies with **127** on the `SELF` assignment. Observed, not inferred.
* The branch *is* reachable and *does* fail closed, through a different mechanism than the comment described: a
  `python3` that answers the version/probe invocations and then prints **nothing** for the contract pass makes
  the harness exit **1** with the sentence naming the empty reader.

The comment now states that, with the reproduction spelled out as the stub-interpreter case, and the property is
executed rather than promised (next section). This ledger did **not** repeat the false sentence — its round-10
"No-Python battery" row already recorded a stubbed `PATH python3` "where a later absolute fallback legitimately
rescues the run"; the defect lived only in the in-file comment, which is what the correction targets.

### The vacuity guard tests itself, and the fixture count stays 17

Round 10 added a guard so the contract step could not pass vacuously, and proved it by mutating the reader. That
is external proof of a self-testing rule — but the rule itself was untested. Round 11 makes the harness spawn a
child copy of itself (`--interp-child`) with `PATH` pointed at a stub `python3` that passes the probe and prints
nothing, and refuse unless the child (a) exits non-zero, (b) prints the empty-reader sentence *verbatim*, (c)
does **not** print the certified verdict line even as a substring, and (d) names the stub on its toolchain line.
The result is one new printed census line, not an eighteenth fixture.

Why a census line and not a `run_guard_case`, stated rather than assumed: `run_guard_case` drives the *extracted
release.yml gate body* against fixture manifests. The property under test belongs to the shield script itself, so
the only fixture-shaped expression of it would be a nested run of the shield — which moves the literal from
`PASS (17 runs, 0 bad)` to `18 runs` and would require editing `ci.yml:126`, byte-locked for this work. The
chosen line is therefore not weaker than a fixture for this property (it executes the real discovery, contract and
refusal path of a complete second harness process); it is weaker in exactly one way, which is that a maintainer
counting `ok` lines still sees 17 and must read the census line to know a fourth refusal path exists.

Timing cost, measured on this host: **8.49 s** at `248fb8d8` → **11.52 s** at `079c62f` (`/usr/bin/time -p`,
one run each, child included). The extra ~3 s is the second full pass.

### Falsification, executed at the committed head

Driver `/private/tmp/rs-247-bin/r11-falsify.py` (sha256 `6c2c7248…`), scratch trees under
`/private/tmp/rs-247-fals/`; mutating cases re-sign the witness so only the intended property is under test.

| case | edit | result | first refusal |
| --- | --- | --- | --- |
| c0-control | none | GREEN, 33 lines, literal present | — |
| c1-guard-inert | empty-summary condition made inert + its `@pin` row rewritten (2 lines) | REFUSED | `interpreter vacuity: … exited 1 without naming the empty-reader refusal` |
| c2-stub-prints-summary | stub heredoc made to print a canned `CI CONTRACT: PASS (39 rules, 0 bad)` | REFUSED | same sentence (child now refuses on the missing per-rule line) |
| c3-all-contract-guards-inert | all five contract-step conditions made inert (10 lines) | REFUSED | `interpreter vacuity: a child harness whose python3 printed nothing exited 0` |
| c4-operator-override-set | `RS_PY_OVERRIDE=/usr/bin/python3` in the parent env | GREEN | — |
| p1 assertion shape | — | substring `-qF` matches **1** child line (the inventory echo of the literal); whole-line `-qxF` matches **0** | why the check uses `-qxF` |
| p3f reader floor | every rule reports ok regardless (1 line + re-sign) | **GREEN** | nothing — the residual floor, unchanged from round 10 |
| p3e rule-count shift | one always-true rule added to `ci-contract.py` + re-sign | REFUSED | `the contract summary reads [40 rules, 0 bad] where this script pins [39 …]` |
| p3g real refusal | one release-critical rule forced false | REFUSED | `the contract test refused (exit 1)` + `rel-tag-guard` named |
| p2 / p2b injected arg | `--interp-child` appended to `ci.yml:121` | REFUSED twice | sidecar witness, then the TSV `ci_blob` pin |
| p4 Apple toolchain | `PATH=/usr/bin:/bin` only | GREEN, 33 lines | — |

The load-bearing number is c3's output: **31 lines, zero occurrences of `release gate fixtures: PASS (17 runs,
0 bad)`**. Silencing the contract guards used to be a quiet operation; it now deletes the only line `ci.yml`
greps, so the step fails for the reason an operator can see.

### Threat-model boundary, measured

**Refused and named (a single edit, loud in stderr):** deleting one guard (`ci.yml:123-126` assert step), deleting
a witness file (p3a: "is absent, so there is no committed digest witness"), tampering a witnessed file without
re-signing (p3b/p3c: `sha256sum -c --strict` FAILED), injecting a `# @pin` row or dropping one (census count),
making the second reader vacuous or shape-shifted (p3e, p3g, c1–c3).

**Survives, at a price (coordinated multi-edit laundering):** re-signing the witness in the same change as the
edit, rewriting the rule-count pin together with its own census row (round 10 measured **u4 GREEN in 6 tracked-file
edits**, **u5 GREEN in 7**), and the always-inert-module floor **p3f, GREEN in 1 line + re-sign**. Round 11 moves
the boundary for the *self-test's* own layer: neutralising the vacuity guard now costs ≥2 coordinated edits and is
caught, and the always-inert-contract path that round 10 left open costs 10 edits and is caught (c3). What still
survives untouched is a reader whose every rule is vacuously true while printing the pinned shape (p3f): that
child behaves exactly as the parent expects, so the new check passes.

**Why this is the floor, not a round away from closure.** Every layer above lives in the same editable tree as the
checks it supervises, so a sufficiently coordinated change can re-sign itself. Three of the four things that would
make laundering impossible are outside the tree and owner-side: branch protection on `main`/`develop`, required
status checks that must be green before merge, tag protection so no `v*` ref is movable, plus digests published
out of band (signed, or in the release notes rather than in `Tools/release-contract.tsv`). All four were blocked
for this round by design: `ci.yml` is byte-locked, nothing may be pushed, and changing the enforcement policy is
not an engineer's decision. Recorded as the remaining work rather than implemented locally.

### Maintainer commands at this head, with what they returned

The follow-up documentation commit changes no `Tools/` or `.github/` blob, so these values are also the values at
the branch head; `git diff --name-only` between the two commits must list only `Docs/` paths.

```sh
git archive --format=tar 079c62f | ( mkdir -p /tmp/r11 && tar -x -C /tmp/r11 )
cd /tmp/r11 && /bin/bash Tools/test-release-gate.sh          # rc 0, 33 lines, 0 stderr bytes
python3 Tools/ci-contract.py --root .                        # CI CONTRACT: PASS (39 rules, 0 bad)
for s in Tools/*.sha256; do ( cd /tmp/r11 && sha256sum -c --strict "$s" ); done   # 5 x OK
git rev-parse HEAD:.github/workflows/ci.yml HEAD:.github/workflows/release.yml
```

Extracted mode `-rwxr-xr-x`; stdout sha256 `ed2ab571049da9948c5b27d4c6eeec421d81648522eed2dcefe1752196c7d510`;
**33** lines against `248fb8d8`'s 32, a diff of **1 added / 0 removed / 0 reworded** (`/private/tmp/rs-247-probe/r11-stdout.diff`
sha256 `2b09e0b3…`); 17 `^ok  ` fixture lines; blobs `ab5080d1aa3ccd47b1087faf63e00cb3ba485176` and
`3a74d70973469896f1f8e34ac6a7be7aa73a8f74` equal to the TSV pins; gate-body digest
`sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3` and note `code_lines=69 raw_lines=175`
unchanged; census `rows=250` (was 242) and the `  exit 1` row deliberately raised 31 → 37 — the six new refusals of
the child block, counted under the census rule itself (the fragment is two-space-indented and the corpus excludes
comment-leading lines; an independent `awk` replay of that rule returns 31 at `248fb8d8` and 37 at `079c62f`, so a
loose `grep -c "exit 1"` returning 66 / 72 is not the quantity this row pins). Committed digests:
`Tools/test-release-gate.sh` blob `16ecfbeecf126d528d20a7fbe2cdef61981dde8a`,
sha256 `df7ae0b7f90faa2da1b0de9338a2ba02c21585a72dbef38824ca6fd40d633788` (2 230 lines);
`Tools/test-release-gate.sha256` sha256 `1c60c5049de15a545e6af5b32706996b44d325bd6d812297a9dab7aafe6e2b94`.
No digest of this addendum is quoted here, for the reason the round-10 entry gives: measure it after the commit
with `git hash-object Docs/SECURITY_AUDIT_2026-11.md`.

### NOT VERIFIED (round 11)

GitHub Actions never ran this file: the harness is on `sec-hygiene-remed-r11`, which exists only locally and was
not pushed, so every statement about CI is about what `ci.yml`'s text *would* grep, not about an observed run.
Runner-side behaviour on a `chmod`-less checkout, GNU `sha256sum` (coreutils) versus this host's
`sha256sum (Darwin) 1.0`, the Ubuntu/macOS runner images, and Windows are NOT VERIFIED. No live-app, release or
packaging path was exercised: `release.yml` and its extracted gate body are byte-identical to round 10, so release
behaviour is unchanged by construction rather than re-tested end to end.
