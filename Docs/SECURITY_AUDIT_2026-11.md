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
  the owner's personal checkout was not written to.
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


---

## Round 13 (2026-11-29) — an out-of-process verification boundary (TASK #250, `sec-hygiene-remed-r13`)

Branch tip after this commit `986c75c`+docs; start commit `b5dcc22c2542112584baa77b8e9aa68ff98c3318`, start tree
`592a57c7008e4ee4ae0dd23476edf2427c266ba2`. Worktree `/private/tmp/rs-250-remed-r13`. Nothing was pushed, merged,
tagged or released; GitHub Actions never ran any of this.

### 13.0 What Round 12 actually found, stated without the round-11 framing

`/private/tmp/rs-r12-te/logs/R12-TE-MATRIX-v2.tsv` holds 18 rows whose verdict field matched GREEN: the
refusal-free baseline `p1-baseline`, one row the log invalidates itself (`p4e-nogit` — "INVALID ROW: PATH still
contained /usr/bin, git reachable", so git was in fact reachable and nothing was proved), and **16 attacks the
in-tree gate accepted with its certified literal intact** (`literal_exact=1`, `harness_rc=0`, 33 stdout lines in
every case except `s3-inject-release` and `p5-quoted-blinded`, which printed 31 lines and still exited 0).

Two statements in the earlier entries of this file have to be corrected before that table can be read honestly.

* **Rounds 8-10 were not CI-green.** `Docs/CI_GATES.md` §4 (its lines 3389-3398) records that the harness lost its
  owner execute bit in `da45ea8` (round 8), that rounds 9 and 10 were therefore verified by invoking the harness as
  `bash Tools/test-release-gate.sh`, and that a fresh checkout at mode `100644` fails with **126**. Every green
  claim in this file for those rounds is a local `bash`-form claim; `ci.yml` runs the exec form. R12's `m1-mode644`
  is the same attack with no tracked edit at all, and the harness could not see it because it cannot see its own
  inode. Round 13 closes this twice: `V-A3 harness mode` reads the mode with `os.stat`, and `ci.yml` invokes
  `./Tools/test-release-gate.sh`, so a 644 checkout dies at the step rather than printing PASS. Two probe rows pin
  it (`harness-mode-644-detected`, `harness-mode-644-exec-form`, expected rc 126 from the `Permission denied`
  exec-form refusal).
* **The laundering floor this file priced is refuted.** Round 10 §4.4 measured u4 = 6 edits and u5 = 7, and round 11
  §6 repeated "Laundering is priced, not prevented". R12 measured the real floor: **two operations** — one inserted
  harness line plus one `sha256sum` re-signature — blind the self-census (`p3-scanner-blind`), the per-name contract
  assertion (`p3-msg-blind`), the payload-class census (`p3-class-blind`), the witness loop (`p3-witness-blind`) and
  the interpreter-vacuity guard (`p3-ivc-blind`); `p2-stub-signed` and `p2-p3f-repro` need one file write plus the
  same re-signature. The 6-7 edit estimate is superseded, not tightened, and no number of in-tree text counts
  restores it: the census only witnesses the file that carries it.

### 13.1 A printed digest is not evidence that checks executed

`Docs/CI_GATES.md:1606` tabulates "production gate code unchanged | the harness prints `release gate body digest:
sha256:8cb906b470f300f95a8e9d0583a38602c142e9259a56a507285663c3f1163da3`", and `Docs/CI_GATES.md:2813` repeats it as
"unchanged, re-printed by every run below". `Docs/CI_GATES.md:1639` already carries the right caveat — the digest is
"printed, **not asserted**" — and that caveat is the whole story: a digest that a program computes about itself, and
prints into the same stdout whose literal `ci.yml` greps, is a *claim inside the output being certified*. It proves
that the harness reached its final print. It cannot prove that any check before that print executed, because the
same single line that removes a check also recomputes whatever digest the surviving code prints. The same applies to
`release gate fixtures: PASS (17 runs, 0 bad)`: asserting that literal in `ci.yml` proves the harness finished, not
that it looked at anything. Where this file or `Docs/CI_GATES.md` has implied otherwise, read it in that narrower
sense. Digests become evidence only when something *outside* the mutated artifact compares them with an
independently stored value — which is precisely what round 13 adds, and no in-tree edit of the harness, the contract
table or the witnesses can supply it, because they are all in the same tree.

### 13.2 What was built

`Tools/verify-gate.py` (1 162 lines, stdlib only) plus `Tools/gate-probes.tsv` (38 rows, 26 classes). It is invoked
from the `platform-conformance` job **after** the harness step and prints its own literal
`gate outer verifier: PASS (N checks, M bad)`, which a later step greps. Its 83 checks decompose as 33 `V-A`
identity/mode/wiring/table/anchor propositions, 10 `V-B` propositions about the contract reader, 3 `V-C` propositions
about the executed harness, 3 `V-D` propositions about its own probe table, and 34 executed probe rows (4 further
rows are `kind=open` and declare what closes them). Nothing in it reads the harness's stdout as proof of anything
except the shape claims `V-C0` makes about the run *it* started: the boundary re-derives identity from bytes, and
every behavioural claim comes from a program it launched in a scratch copy.

* `V-A1` computes git blob ids as `sha1(b"blob %d\0" + content)` in Python and compares them with
  `Tools/release-contract.tsv`. No `git` binary is consulted for identity, which is what closes `p4g-fakegit`
  structurally: R12's shim answered `git hash-object` from the contract table while the file on disk differed, and a
  PATH shim cannot lie about arithmetic this file does itself.
* `V-A2` re-signs nothing and trusts nothing: for each of the five sidecars it requires exactly one line naming its
  target, equal to the `hashlib` sha256 of the bytes on disk. `V-A3` reads the harness mode with `os.stat`.
* `V-A7` re-parses `ci.yml` and requires this boundary to be wired unconditionally (`if:` absent,
  `continue-on-error` absent, no `|| true`/`&& true`/`; true`, the exec line exact, and a later hard `grep` of its
  literal). A boundary that is not wired is a refusal, so the section cannot rot into decoration.
* `V-A8` re-derives release.yml's `on:` block — exactly one top-level `on:`, the tag pattern `    tags: ['v*']`, and
  no `branches:`/`paths:` trigger — which is R12's `p5-quoted-blinded` shape.
* `V-B0..B4` treat `Tools/ci-contract.py` as untrusted input. `V-B1` compares the 14 rule ids this file derived from
  workflow bytes with the names the reader printed; `V-B2` mutates a scratch **workflow** six ways and requires the
  reader to report *that specific rule* bad (a reader that prints 39 `ok` lines for any tree fails here, which is the
  mechanism behind `reader-canned-faithful`); `V-B3` shows this file's own parser is falsifiable; `V-B4` shows the
  out-of-band anchor is load-bearing.
* `V-C0..C2` run the harness, check its output shape, cross-question the interpreter it selected, and require a
  rewritten identity string to be refused.
* Identity is deliberately **not** taken from the harness: `RUNNER_PATHS` (14 absolute paths `V-A0` proves present),
  `EXPECT` literals, `WITNESSES`, `BLOB_KEYS`, `CRITICAL_RULES` and the release-critical subset live in this file, so
  a contract-table rewrite cannot redefine them; `V-A5` then requires the table to agree.
* `V-D0..D2` fail if `Tools/gate-probes.tsv` is absent, header-only, shorter than the 38 ids pinned in this file,
  missing one of the 26 R12 classes, schema-invalid, or anchored on a line that no longer matches exactly once.

Every probe row copies the tree to a scratch directory, applies one anchored mutation, **seals** it (re-pinning the
blob row and re-signing the sidecars it invalidates) and then requires the mutated program to refuse with a named
token, a non-zero exit and the certified literal withheld. Sealing is what makes a row mean something: an attacker
gets re-signing for free under this repository's own rule, so a refusal caused by a stale digest would prove
nothing. `witness-lie-detected-out-of-band`, `witness-file-deleted` and `sidecars-all-deleted` show the same three
attacks being caught at the boundary even where the in-tree loop is the layer R12 blinded.

### 13.3 Trust boundary of the new layer, in three lists

**It trusts:** the runner reaching the `platform-conformance` job at all; that `GITHUB_STEP_SUMMARY`/`RUNNER_TEMP`
write targets exist; the operating system's `stat` and file bytes; the interpreter that executes it (it prints its
own identity, and `V-C1` cross-questions the harness's choice rather than assuming it); the repository **Variable**
`vars.GATE_VERIFIER_SHA256` as an out-of-band value, i.e. it trusts the access control on repo settings rather than
anything in the tree; and the harness's *exit status* only as the thing `V-C0` measures, never as a verdict.

**It verifies:** blob ids of `.github/workflows/ci.yml`, `.github/workflows/release.yml`,
`Tools/test-release-gate.sh`, `Tools/ci-contract.py`, `Tools/release-contract.tsv` (in-process sha1, no git); the
five sidecar witnesses against the bytes on disk (in-process sha256, no `shasum`); the harness's on-disk mode and
`ci.yml`'s exec-form invocation of it; the gate/assert/golden/toolchain/verifier wiring re-derived from YAML text by
its own parser; agreement between `Tools/release-contract.tsv` and the literals compiled into this file; that
`Tools/ci-contract.py` is not a canned green printer; that the harness it launches has the documented shape; and 34
mutated-copy refusals covering the R12 classes.

**It cannot prove:** anything about a GitHub run — no job of this round executed on a runner, so CI status is
**NOT VERIFIED**, and a locally green boundary is not a required status check. It cannot prove that the *harness's*
individual checks ran, only that the harness reaches its certified shape and that identity and mode hold; a check
deleted from the harness while the census, witnesses and this file's own expectations are all updated in one commit
remains invisible except through review. It cannot detect its own replacement (that is what the Variable is for, and
the Variable is only as strong as the owner's settings access — `open-self-replacement`). It leaves
`open-ivc-message-blind` (a canned refusal sentence pre-empting the child guard), `open-census-prose-blind`
(the payload-class census blinded by one inserted line) and `open-witness-loop-deleted` (the witness loop deleted in
the harness source) as declared-open rows rather than adding a self-referential check that would read as coverage.
It has never run on GNU coreutils, on ubuntu-24.04, on a `chmod`-less checkout, or on Windows: all **NOT VERIFIED**.

### 13.4 Numbers this round forced, and the one owner action

`ci.yml` changed in one controlled re-lock chain: blob `ab5080d1aa3ccd47b1087faf63e00cb3ba485176` →
`9edd9d085d4503159c69175a45cb407fbac18316` (wiring, commit `efcf4c5`) → `fa1f97710f54ada1c3cc312c45fdb2f9e0241b58`
(anchor, commit `2dca231`), sha256 `a50e21c0f46e1d066722841664b25e927e389157fa4bd7f7ea25b06a20d45f0a`. The insertion
point is after every line the harness pins by number, so `CI_ANCHOR_PIN` and the anchors
`gate-run=118 assert=123 golden=128 versions=78 licence=88` stayed byte-exact and exactly one expectation moved:
`CI_INV_PIN` `steps=56` → `steps=58`, `NEUTRAL-action=16` → `18`. The new assert step uses `grep -q`, not
`grep -qxF`, because the harness errors on two steps asserting the release-gate literal.
`.github/workflows/release.yml` is untouched: blob `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`, sha256
`fca820ca2241a9374cff70db105a0c70472984ba82d2ca3bb842828466fed344`.

Harness edits were confined to the two authorised items and one commit (`5e880e4`): a missing or non-executable
`RS_PY_OVERRIDE` now refuses by name instead of falling back silently, and the selected interpreter reports
implementation, version and `realpath`. The `# @pin` census is **250 rows, unchanged, no row added or removed**; the
`  exit 1` row necessarily moved **37 → 38** because the new override refusal is itself a `  exit 1`, and the awk
replay of the pinned census reports `rows=250 corpus=1238 mismatched=0`. Harness blob
`26fe6650210b1e7c89c4996da90405b2f7eae8db`; `Tools/test-release-gate.sha256` was re-signed in the same commit, as
were `Tools/ci-workflow.sha256` and `Tools/release-contract.sha256`. The fixture literal and its count —
`release gate fixtures: PASS (17 runs, 0 bad)`, 17 — are untouched.

Measured on the final tree: `./Tools/test-release-gate.sh` rc 0, 33 stdout lines, 0 stderr bytes, the certified
literal exactly once, 17 fixtures (`/usr/bin/time -p`: 10.76 s and 12.99 s on two runs);
`python3 Tools/verify-gate.py` rc 0 with `gate outer verifier: PASS (83 checks, 0 bad)` on two runs timed at 29 s and
`/usr/bin/time -p` 84.78 s — the spread is the 34 scratch-tree copies, and even the slow figure is inside the
three-minute budget set for this round. The four Round 12 controls are now executed as rows of this table rather
than as one-off commands: `xw-second-reader-deleted` (s1b), `witness-emptied` (s4), `empty-reader-guard-deleted`
(p3f), `rules-count-pin-deleted` (p3g) each report `harness honoured its claim (rc 1, token 'release gate shield
self-census: this script must co…' or the witness sentence present, 'release gate fixtures: PASS' absent)`.

**Owner action, and the only one:** create repository **Settings → Secrets and variables → Actions → Variables →
New repository variable** with name `GATE_VERIFIER_SHA256` and value

```
7dc618a5bf86375bed205c020eb1aeeca9f61e0eb6e2a93ae485555075acd017
```

which is `sha256(Tools/verify-gate.py || Tools/gate-probes.tsv)` — the boundary prints its current digest on every
run, and any change to either file changes it. Until that variable exists the verifier **fails closed**: `V-A6`
refuses with the exact sentence naming the settings path above, and no PASS literal is printed. Task #251 is
independently confirming GitHub's `vars.*` rendering semantics (unset `vars.X` expands to an empty string, which this
implementation already treats as absent rather than as a match); the anchor lives in its own commit `2dca231` so it
can be revised without touching the rest of the boundary.

## Round 14 (2026-11-30) — the finding was the job, not the tool (TASK #260, `sec-hygiene-remed-r13`)

Round 13's boundary failed independent acceptance, and almost none of the must-fix findings were inside
`Tools/verify-gate.py`'s own logic. They were in the six `ci.yml` lines that invoke it — a substring needle, a PATH
lookup, an interpolated `${{ }}`, a `set` flag that was carrying the exit status — and in two published numbers the
tree did not support. Round 14 therefore added no second mechanism: it made the entry point itself a checked
proposition, made the anchor cover what the verdict describes, and turned the coverage prose into data the boundary
reads. `Docs/CI_GATES.md` §"Outer-boundary remediation (SEC-HYGIENE round 14, TASK #260)" carries the commands, exit
codes and the full class table; this section records the finding dispositions and corrects §13.

### 14.1 Must-fix dispositions

Findings are named with the identifiers that reached this round's brief; nothing else is claimed as fixed. Every
"measured" cell below is a command that ran in `/private/tmp/rs-250-remed-r13` on macOS 27.2 arm64 with Command Line
Tools only, at or before head `9131f57`.

| finding | attack round 13 permitted | what refuses it now | measured evidence |
| --- | --- | --- | --- |
| **F1** (fatal) | the assert step matched a **substring**, so any line quoting `gate outer verifier: PASS (` — including the verifier's own diagnostics and a probe's expected-token detail — satisfied a red run | `ci.yml` greps an anchored whole line, and `V-E3` counts needle-matching lines in its own output *before* it prints a verdict | a real refused log (`--expect-integrity 0000…0`) still contains `gate outer verifier: PASS (` at lines 141 and 160: `grep -q 'gate outer verifier: PASS ('` → **rc 0** (round 13's needle accepts a FAIL run), `grep -qE '^gate outer verifier: PASS \([0-9]+ checks, 0 bad\)$'` → **rc 1**; rows `ci-verifier-assert-unanchored`, `assert-grep-deleted` |
| **F2 / Y2 / C-A2b2 / X3** | nothing was a proposition over the verifier's own step: delete `set -euo pipefail`, add `continue-on-error`, unwire or condition the step, and the job goes green while the tool lies | nine whole-body `V-A7` rules over both steps, and a status carried by **data** (`rc=0; … \|\| rc=$?` then `exit $rc`) instead of by a flag one deletion removes | stub tree whose verifier prints the certified line and exits 1, witnesses re-signed, Variable set to that tree's own digest: round-13 body without `pipefail` → run **rc 0**, assert **rc 0** = **JOB GREEN**; round-14 body with the same line removed → run **rc 1**, same log, assert **rc 0** = **JOB RED**. Rows `ci-verifier-pipefail-deleted`, `ci-verifier-step-continue-on-error`, `ci-verifier-assert-continue-on-error`, `ci-verifier-step-unwired`, `gate-step-made-conditional` |
| **F3** | `python3` resolved off `PATH`, so whatever stood ahead of it decided what "the verifier" meant | the step invokes `/usr/bin/python3`, demands `--require-interpreter /usr/bin/python3`, `RUNNER_PATHS` names the binary, and `V-A9` checks the interpreter that actually ran | row `ci-verifier-path-python` → **rc 1**, `BAD  V-A7 ci-verifier-abs-interpreter`. Honest weakening: on this host `/usr/bin/python3` is a launcher whose `sys.executable` is the CLT framework build, so `V-A9` checks absoluteness, executability, containment outside the tree, fresh-subprocess agreement and `RUNNER_PATHS` membership rather than literal string equality |
| **F4** | `${{ vars.GATE_VERIFIER_SHA256 }}` sat inside `run:`, and Actions expands `${{ }}` **before** the shell starts — a Variable holding `x; curl …` became script text | the Variable is step `env` only, so it can only be data, and `V-A7 ci-verifier-anchor-env` pins that mapping | row `ci-verifier-anchor-interpolated` → **rc 1**, `BAD  V-A7 ci-verifier-anchor-env` |
| **F6 / F11** | a partial run printed the certified literal, and an unrecognised `R13_*` switch (round 13's `R13_ANCHOR_ORACLE`) silently changed what a green verdict meant | partial runs print `INCONCLUSIVE`, nested children print a `NESTED` suffix, the oracle switch is retired, and `V-A10` **refuses** any `R13_*` name it does not implement | `--structure-only` → `INCONCLUSIVE (84 checks, 0 bad) -- … did not run 16 harness/exec row(s)`; rows `verifier-unknown-switch`, `verifier-oracle-switch-retired` → **rc 1**, `BAD  V-A10 R13_* environment hygiene`, PASS line absent |
| **F7 / H-2** | the anchor covered 2 of the files the verdict describes, and witness liveness was incidental prose | `GATE_SURFACE` is 9 files (verifier, table, both workflows, both witness *targets*, all five sidecars), reproduced by a **different** mechanism — the `ci.yml` shell for-list — which `V-A7 ci-gate-surface-list` forces to equal the Python tuple | row `ci-gate-surface-narrowed` (drop `ci.yml` and `release.yml` from the for-list while re-signing everything) → **rc 1**, `BAD  V-A7 ci-gate-surface-list` |
| **F9** | four classes were declared and never executed | `V-E0` refuses a certifying run in which a pinned class has no executed row, no printed detector from `CLASS_DETECTORS`, and no `CLASS_RESIDUAL` entry backed by a `kind=open` row | printed on every certifying run: `32 class(es) evidenced by a mutation row that ran here, 1 by in-process detectors that printed (p3-ivc-lie2), 3 declared as residuals and printed above, 0 without evidence` |
| **§1.3** (B01, B02, B05, B06, C2) | checks proved the **presence** of text, not its effect | B01 executes as `reader-right-shape-wrong-names` → `BAD  V-B1 rule-name agreement`; B05 as `stub-python-on-path`; **C2 now executes as `anchor-covers-harness-body`** | C2 copy: `Tools/test-release-gate.sh` still printed `release gate fixtures: PASS (17 runs, 0 bad)` (rc 0, 0 `BAD`) and `Tools/ci-contract.py` still printed `CI CONTRACT: PASS (39 rules, 0 bad)` while the boundary printed `BAD  V-A6 out-of-band integrity` and `gate outer verifier: FAIL (54 checks, 1 bad)`, **rc 1**; the unmutated control handed the same digest printed `ok V-A6 out-of-band integrity` |
| **F12** | per-process scratch leaked (round 13 counted 1 182 directories ≈ 4 GB) | `finish()` removes the run's `/private/tmp/r13-verify-<pid>` tree, and keeps it on a top-level refusal or with `--logs` | the final CI-form run printed `logs: discarded /private/tmp/r13-verify-80712` and that directory is absent afterwards. **This is teardown, not a leak fix**: 1 543 such directories totalling 6 556 MB remained on this host, all with mtimes inside the previous 24 h, and only 20 of them hold a `logs/` tree — the rest are partial, which is what survives a process that died before or during teardown (§14.5) |

B06 could not be made a harness-refusal row: measured, mutating only the disclosed identity string leaves the harness
green once its sidecar is re-signed, so the class is carried by detectors `V-C1`/`V-C2` and `V-E0` says so rather than
pretending a row exists. B02 stays `open-census-prose-blind` deliberately — this boundary reads no harness prose as a
guarantee, so the class is unreachable from here.

### 14.2 Corrections to §13 — dated 2026-11-30; nothing above is deleted

- **`SECURITY_AUDIT_2026-11.md:495`** — "(1 162 lines, stdlib only) plus `Tools/gate-probes.tsv` (38 rows, 26 classes)"
  and its 83-check decomposition were round 13's. At this head: **1 592** lines, **49** rows (45 executable, 4
  `kind=open`), `PROBE_CLASSES_PIN` **36**, and **102** checks in a plain local run / **105** under the CI-form flags.
  Decomposition of the 103 measured mid-round: 40 `V-A`, 11 `V-B`, 3 `V-C`, 3 `V-D`, 1 `V-E0`, 45 probe rows. Note the
  published 1 162 was already stale at the commit it described: `ad613c6` held 1 162 lines, the round-13 head
  `ca7887f` held **1 174**.
- **`SECURITY_AUDIT_2026-11.md:548`** — "34 mutated-copy refusals" is now **45** executed rows.
- **`SECURITY_AUDIT_2026-11.md:568-570`** — "**exactly one expectation moved**: `CI_INV_PIN` `steps=56` → `58`" is
  **false**. Two moved, in two commits, and the second was the harness's own `  exit 1` census row (37 → 38), added by
  round 13's override refusal. Round 14 changes neither: 58 steps, platform-conformance 12, `SELF_CENSUS_ROWS_PIN`
  still `"250"` at harness line 182, and no `# @pin` row was added or removed.
- **`SECURITY_AUDIT_2026-11.md:585`** — "`python3 Tools/verify-gate.py` rc 0 with `gate outer verifier: PASS (83
  checks, 0 bad)` … 29 s and `/usr/bin/time -p` 84.78 s" was superseded twice over; the round-14 figures are in
  `Docs/CI_GATES.md` §7 and §14.4 below. The `83` inside `UPDATE NETWORK TESTS: PASS (83 checks)` at `ci.yml:249` is a
  **different, frozen** literal: round 14 did not touch it and does not get to set it — Phase 4 does, once, after
  independent accounting.
- **`SECURITY_AUDIT_2026-11.md:596`** — the owner-action value `7dc618a5bf86375bed205c020eb1aeeca9f61e0eb6e2a93ae485555075acd017`
  and the two-file formula quoted above (`verify-gate.py` then `gate-probes.tsv`, concatenated) are **superseded**: the anchor is a
  nine-file digest and ships as §14.4's value. The neighbouring claim that renewing it "takes seconds" via
  `--structure-only` is false as measured — that run took **44.90 s**, because structure-only still executes groups A,
  B and C. Use the shell loop in §14.4, measured at **0.02 s**.
- **Commit-message defect, disclosed rather than amended:** the body of `27963e9` abbreviates the then-current digest
  as `baf71a392926…`; what that commit actually shipped is `baf71a3929e65235e4145b2834f3ed7792199777fe9394b1e9aba4a6ce52b6b4`.
  Commits are not rewritten on this branch, so this line is the correction.
- **Two briefing inaccuracies, recorded so nobody chases them:** `Tools/ci-contract.py:309` does **not** parse a
  `selfTest` field at this head (no such string exists in that file), and an expectation named `harness_exec_flagless`
  does **not** exist anywhere in the repository. Neither was used as evidence here.

### 14.3 What the layer proves now, in three measured sentences

The certified line is unique by construction inside the run that prints it, because the program counts its own needle
matches and refuses if that count is not zero. The exit status reaches the job because it travels in a shell variable
and an explicit `exit $rc`, demonstrated against a stub that prints a perfect verdict and exits 1 — old body green,
new body red, same log. The anchor reaches the harness body, a file it does not even name: the digest handed to the
nested run comes from the *unmutated* tree, so inserting an inert `:` statement into the harness and re-sealing every
witness and blob pin keeps both in-tree tools green while only the boundary refuses, which is the property §13.3
argued for and could not show.

### 14.4 Owner action, revised — one Variable, nine files

The value this head publishes, reproducible without running the verifier:

```
sha=""; for c in /usr/bin/sha256sum /sbin/sha256sum; do if [ -x "$c" ]; then sha="$c"; break; fi; done
test -n "$sha"
manifest="$(for f in Tools/verify-gate.py Tools/gate-probes.tsv .github/workflows/ci.yml \
  .github/workflows/release.yml Tools/test-release-gate.sha256 Tools/ci-contract.sha256 \
  Tools/release-contract.sha256 Tools/ci-workflow.sha256 Tools/release-workflow.sha256; do
  printf '%s  %s\n' "$("$sha" "$f" | /usr/bin/cut -d' ' -f1)" "$f"; done)"
test -n "$manifest"
printf '%s\n' "$manifest" | "$sha" | /usr/bin/cut -d' ' -f1
```

→ `a33179887fb98f1bce97bc711fdfc940bedcdfa958ad58c805d3817e183159ca`, to be set at **Settings → Secrets and variables
→ Actions → Variables → `GATE_VERIFIER_SHA256`**. The leader re-pins it once, at convergence; until it exists the
boundary fails closed and prints no PASS literal (an unset Variable renders empty, and empty is treated as absent, not
as a match). CI-form confirmation at the committed tree:
`/usr/bin/python3 Tools/verify-gate.py --expect-integrity a33179887fb98f1bce97bc711fdfc940bedcdfa958ad58c805d3817e183159ca --require-interpreter /usr/bin/python3`
→ **rc 0**, `gate outer verifier: PASS (105 checks, 0 bad)`. Same tree: `./Tools/test-release-gate.sh` → **rc 0**,
3.30 s, the release-gate literal on exactly **1** line, 17 `ok`, 0 `BAD`, 0 stderr bytes;
`/usr/bin/python3 Tools/ci-contract.py` → **rc 0**, `CI CONTRACT: PASS (39 rules, 0 bad)`.

Round-14 code delta `ca7887f..9131f57` is six files, `+548/−84`: `ci.yml` 27/2, `Tools/verify-gate.py` 493/75,
`Tools/gate-probes.tsv` 15/4, `Tools/release-contract.tsv` 11/1, `Tools/ci-workflow.sha256` 1/1,
`Tools/release-contract.sha256` 1/1. `Tools/test-release-gate.sh` (blob `26fe6650210b1e7c89c4996da90405b2f7eae8db`),
`Tools/ci-contract.py` (blob `e4caa8dfd6e8212e2db86e219ebccf55bedc3e36`) and `.github/workflows/release.yml`
(blob `3a74d70973469896f1f8e34ac6a7be7aa73a8f74`, sha256 `fca820ca2241a9374cff70db105a0c70472984ba82d2ca3bb842828466fed344`)
are untouched by round 14; `Sources/**`, `Tests/**` and `Tests/run.sh` were never opened.

**Trust root, stated plainly:** a repository Variable on a personal repository is edited by the same account that can
push, so it is *out-of-band to the tree* and **not** an independent trust root. What the layer buys is narrower and
still worth having: an attacker who controls only the repository cannot pass, and anyone who controls both has to make
two changes that a reviewer sees in two different places. The seam to a stronger tier already exists — point the step's
`env` key at an **environment**-scoped variable whose deployment is guarded by branch/environment rulesets, or at a
digest published outside GitHub, and no line of `ci.yml` or `Tools/verify-gate.py` has to change. That is an owner
settings action on an authenticated session, so it is not taken here.

### 14.5 NOT VERIFIED (round 14)

- **No CI exists for this branch and none is claimed.** No round-14 job ran on a GitHub runner; the CI-form emulation
  above is a local shell. `RUNNER_PATHS`, the 45 rows and both step shapes are **NOT VERIFIED on ubuntu-24.04 with
  GNU coreutils**, on a `chmod`-less checkout, or on Windows — and on this host `/usr/bin/sha256sum` does not even
  exist, which is why the candidate loop and `test -n "$sha"` are load-bearing rather than decorative.
- **Self-replacement** stays a declared residual: a replaced verifier cannot catch itself being replaced.
- **V-E1 guard-adjacency windows were not built.** The per-guard class around the harness guards is the largest
  remaining piece of this boundary; `anchor-covers-harness-body` covers the C2 shape at the anchor layer only.
- **Teardown under a kill is not proven.** `finish()` was observed to remove a clean run's tree, and the residue
  figures in §14.1 show a killed child still leaves its copy. The contained fix — parent-side `rmtree` of the exact
  child-pid directory, idempotent, no new switch, no verdict change — is described in `Docs/CI_GATES.md` §8.7 and was
  deliberately not invented into a second mechanism here. A start-of-run sweep of stale trees was rejected because it
  would delete a directory another live run owns. **The existing residue was not removed either**: a sweep of
  `/private/tmp/r13-verify-*` was refused by this environment's deletion policy, so 6 556 MB of regenerable scratch is
  still on disk pending an explicit owner decision (`Docs/CI_GATES.md` §8.8).
- **Probe-table schema extensions** (a pre-state `sha256` column, a `detector` attribution column) were not built;
  rows still depend on `V-D2` anchor freshness.
- **The owner's personal checkout** (this repository's owner working clone, four pre-existing dirty entries) was never written to, read
  as evidence, or used to run anything; `/private/tmp/rs-r12-te` was treated as read-only.

## Round 14 continued (2026-11-30) — closure sub-round, TASK #263, same branch, append-only

Nothing above is rewritten. This section records what the closure delta changed, which of §14.4's and §14.5's
sentences it supersedes, and the one finding (#265a) that the delta could not close in-tree.

### 14.6 What moved, and the corrected anchor value

Eight gate-surface-adjacent files, `+103/−22` on top of `d8dbe919019dad399f6c3c919ace16383f61b095`
(tree `9a5cbd324aa0d7be10831fdebe10302be1810ba3`): `.github/workflows/ci.yml` 21/1, `Tools/verify-gate.py` 17/2,
`Tools/gate-probes.tsv` 4/3, `Tools/test-release-gate.sh` 57/12, and the four one-line witness/contract pins
(`Tools/ci-workflow.sha256`, `Tools/release-contract.sha256`, `Tools/test-release-gate.sha256`,
`Tools/release-contract.tsv` row 38 → ci blob `2bdc68d1ce05ee0a3b6667db32308412dafe5462`).

**The §14.4 procedure now yields a different digest, and §14.4's number is not wrong — it belongs to the commit it
names.** At `d8dbe91` the loop returns `a33179887fb98f1bce97bc711fdfc940bedcdfa958ad58c805d3817e183159ca`; the
closure tree returns
**`a43c0fa738826e2a7213aa7e979715c9d9d8e374336438137e8740dd98e68dab`**, computed twice by independent mechanisms as
§14.4 requires: the shell loop above (0.02 s, no verifier run) and the verifier's own
`integrity: sha256(gate surface) = a43c0fa7… over 9 file(s)` line, emitted by `V-A6` inside
`/usr/bin/python3 Tools/verify-gate.py --expect-integrity a43c0fa7… --require-interpreter /usr/bin/python3`
→ **rc 0**. The owner re-pins `GATE_VERIFIER_SHA256` to the value the leader accepts, which does not exist yet; until
it does, the boundary fails closed.

Three sentences above are superseded for this tree, and only for it:

- §14.4's `Tools/test-release-gate.sh` is *no longer* untouched. It is now sha256 `891015e6237be8856d55641db4c22ee01a690cd2d0dd4db9ba27150a02556c4b`,
  blob `b3af3aca7794d673aff9b2c57482e7b879ba2dab`, 2 306 lines. It is still not in `GATE_SURFACE` (it never was — the
  *witness* `Tools/test-release-gate.sha256` is), so editing it moves the digest only through that witness, which is
  re-signed in the same commit.
- §14.4's `PASS (105 checks, 0 bad)` is now `PASS (106 checks, 0 bad)`. 106 stays a **derived** count (`rep.n`), never
  a literal: the probe table went 49 → **50 rows** (`29 verifier + 16 harness + 1 exec + 4 open`), with
  **36 classes** and **50 capabilities** unchanged in kind count, verified by the verifier's own `V-D1` line rather
  than by a hand census. `Tools/ci-contract.py` still reports `CI CONTRACT: PASS (39 rules, 0 bad)`;
  `./Tools/test-release-gate.sh` still reports `release gate fixtures: PASS (17 runs, 0 bad)` on exactly one line with
  17 `ok`, and its `# @pin` self-census passes at a pinned total that moved **250 → 254**: four new fragments were
  added (`pub_first_code="$(/usr/bin/awk`, `for gate_opt in errexit nounset pipefail; do`,
  `case ":${SHELLOPTS:-}:" in *":$gate_opt:"*) ;; *) gate_opts_missing="$gate_opts_missing $gate_opt" ;; esac`,
  `release gate shield live shell options:`) and one pre-existing row's count moved (`exit 1; }` 30 → 31, because the
  live-options guard is a new `exit 1; }`).  Those rows are anti-tamper for the new code, not the detector: the
  detection of the briefed mutation is the live `SHELLOPTS` test, whose executed refusal text is quoted in
  `Docs/CI_GATES.md` §9.8 and whose B07 capture comparison against the unmutated head is in the same section.
- §14.5's "the 45 rows" is 50 rows for this tree; everything else in §14.5 still stands, including the residue figures.

### 14.6.1 D3b is OPEN, and the reason is structural, not unfinished work

`continue-on-error` neutralisation cannot be closed inside this repository. Executed at this head, through the
behavioural CI simulator rather than by reading the YAML: case **`A06-coe-all-four-with-forge`** — the forged
conformance entry script plus `continue-on-error: true` on all four release-gate steps — ends
**`job=success` at both trust tiers while `Run release gate fixtures`, `Assert the release gate verdict`,
`Run the outer gate verifier` and `Assert the outer gate verifier verdict` all exit 1**; the recomputed tier even
prints `gate outer verifier: FAIL (106 checks, 20 bad)` with 10 named refusals, and the job is still green
(refusal volume is not delivery). At `d8dbe91` the strongest tree-side construction #265a could land — a conclusion
escalation step, re-pinned census, re-signed witnesses — was defeated by one line in each of three ways:
**`E03-defeat-coe-on-escalation`** (`continue-on-error` on the escalation step itself),
**`E04-defeat-absent-escalation`** (delete the step), **`E05-defeat-false-if`** (`if: false`) — GREEN at both tiers in
all three, while **`E02`** (construction + the same discard attack) is RED and **`E06`** (construction modelled without
trusting the `conclusion`/`outcome` split) stays RED. So the construction has real value against an *incomplete* attack
and none against an *aware* one.

Re-executed at this closure tree rather than at `d8dbe91`, same simulator, same fixtures, witnesses re-signed per
shape, and the three defeats reproduce with the mechanism visible step by step. `E03` carries
`continue-on-error: true` on the escalation step itself (`fai1` with `coe=true`), `E04` has no escalation step at all
(seven steps instead of eight), `E05` skips it (`if: false`, one skipped step) — and in all three the four gate steps
still exit 1, `verifier.log` still holds `gate outer verifier: FAIL (106 checks, 20 bad)`, and the job is still green.
`E02` and `E06`, where the escalation step is present and not discardable, are red at both tiers with
`first_bad=Fail the job on a discarded gate step`. This is why the closure is out of tree: the gate already names the
defect in 20 rules and four non-zero exit codes; only the translation of those exit codes into the job conclusion is
outside the repository's reach.

What the same runs cost in tree, measured rather than estimated: the escalated shapes are not free to land here. The
construction's own builder re-pins the step census (`CI_INV_PIN`, `Tools/test-release-gate.sh:588`, `steps=58` plus
the three per-job counts) the way a merged PR would, but not the numeric line anchors (`CI_ANCHOR_PIN`, `:589`,
`gate-run=118 assert=123 golden=128 … job-continue-on-error=1`), and inserting a step into the gate window moves
those. So the anchor guard is what fires: the harness exits 1 with 593 bytes reading
`release gate shield ci inventory: the release-gate wiring reads [gate-run=118 assert=125 golden=132 …] where this
script pins […]`, and 20 outer rules then go bad in cascade. Landing an escalation step
therefore means re-pinning both constants, which is an anchored-file change, which means a new nine-file digest and a
fresh owner re-pin. That is a decision for the next round, not something this sub-round could fold in without
destroying the attribution of every row in this section.

**Out-of-tree requirement, stated without inventing a settings dependency:** the property "no gate step may be
discarded" must be enforced by something the workflow text cannot weaken — the mapping from step outcomes to the job
conclusion is owned by the runner, and the adversary in this model edits the same YAML file that would contain the
defence. What GitHub can actually enforce there is being enumerated separately; this document claims no branch
protection, required-reviewer, ruleset or environment capability, and `ci.yml` gains no dependency on one.

### 14.6.2 NOT VERIFIED (round 14 continued)

- **Still no CI.** Every number in this section comes from local execution on macOS: bash 3.2.57 (arm64),
  CLT Python 3.9.6, `/sbin/sha256sum` because `/usr/bin/sha256sum` does not exist here. The job has never run on
  `ubuntu-24.04` with GNU coreutils, and the SIGPIPE class this sub-round removes is a load-and-kernel-buffer
  phenomenon, so its *absence* is proven locally only up to the sample: 500 whole-harness runs at `jobs=8` with
  0 events, plus a 256 KiB-padded harness 8/8 green.
- **Simulator, not runner.** `continue-on-error`, `if:` and the conclusion→outcome mapping are modelled by
  #265a's `job17.run_job`, which was patched in *my copy of the pack* to take the certified anchor and the subject
  base from the environment (`R14_CERTIFIED_ANCHOR`, `R14_SUBJECT_BASE`, `R14_SUBJECT_HEAD`) so the same shape could be
  run against two trees. The pack itself was left untouched; its instruments were hashed before use.
- **Instrument caveat worth carrying into the next round:** `job17` derives `needle_new`, `needle_old`,
  `verdict_lines` and `refusal_lines` from `conformance.log` only. Since the shipped assert step now reads
  `verifier.log`, those four fields describe the *old* assert target on this tree; job outcome, step exit codes,
  `verifier_log_bytes` and the captured logs are unaffected, and only the outcome columns are used as evidence here.

### 14.7 Dated correction (2026-11-30, TASK #270 accepted-as-recorded, TASK #279 writing it)

Independent acceptance #270 executed the closure head `64a9909` (tree `8207f8f4…`, anchor `a43c0fa7…`) and returned
**NOT ACCEPTED**. The case-by-case evidence, the tester's severities and the reclassification argument belong to
`Docs/CI_GATES.md` §9.12-§9.15 and are not duplicated here. What *this* document has to carry is one correction to
§14.4, because §14.4 states a security property in threat-model terms:

> What the layer buys is narrower and still worth having: an attacker who controls only the repository cannot pass, and
> anyone who controls both has to make two changes that a reviewer sees in two different places.

Read that as **cannot print an undetected PASS**, which is what the evidence supports. It does not mean *cannot get a
green job*: with repository write alone -- no Keychain, no API, no Variable edit, no admin -- three one-for-one line
substitutions in `.github/workflows/ci.yml` give **job success at both trust tiers** while the verifier prints
`gate outer verifier: FAIL (106 checks, 11 bad)` *including* `BAD V-A6 out-of-band integrity`, i.e. with the
repository Variable correctly set and correctly detecting the tamper. So the second clause ("two changes a reviewer
sees in two different places") is the operative one: the layer's real product is a *named, reviewable refusal*, not a
blocked merge. #270's T270-F2 states the same limit from the other direction: because `continue-on-error` also throws
away the certified-tier anchor refusal (measured at 294 B of the red step's own output and a 108 B `verifier.log`),
the out-of-band Variable protects the **log**, not the **outcome**.

Three consequences, stated in this document's terms:

- **§14.6.1 is not merely still true; it now covers a second shape of the same class.** "A broken
  `continue-on-error` neutralisation cannot be closed inside this repository" was argued from step discard
  (`E03`/`E04`/`E05`, `A06`). #270 adds the *verdict-delivery* shape -- rewriting the asserting step's own body -- and
  the reason is identical: the mapping from step outcomes to the job conclusion is owned by the runner and expressed
  in the file the adversary edits. Detection of that rewrite is real (`V-A7 ci-verifier-body-exact`,
  `ci-verifier-assert-body-exact`, `ci-verifier-status-propagated`, `V-D2`, `V-A6` all go bad); enforcement is not in
  the tree's reach.
- **The out-of-tree requirement §14.4 and §14.6.1 both declined to invent now has a name, and it is still an owner
  settings action.** #267a enumerated what GitHub actually provides and returned M11 ("forbid `continue-on-error` /
  step `if:` natively") as **NOT AVAILABLE** on any plan, with **M3** (branch ruleset on the merge path: PR required,
  restrict update/creation/deletion, no force push, linear history) and **M10** (an external GitHub App whose required
  status is bound by `integration_id`) as the only mechanisms that bind, and **M4**/**M7** (tag ruleset, environment
  protection) as the release-anchor layer. Nothing in `ci.yml`, `release.yml` or `Tools/verify-gate.py` depends on
  any of them, and this document continues to claim no branch-protection, ruleset or environment capability for the
  tree.
- **What did not move, and was confirmed by execution rather than by my word:** the nine-file anchor procedure of
  §14.4 and §14.6 (the tester reproduced `a43c0fa7…` and explicitly did not use the pack's stale `a3317988…`), the
  `PASS (106 checks, 0 bad)` count and its derivation from `rep.n`, `SELF_CENSUS_ROWS_PIN 250 -> 254`,
  `PROBE_IDS_PIN 49 -> 50`, AC-TIER's byte figures, and §14.5's and §14.6.2's "no CI ran" -- #270's work is local
  macOS execution (bash 3.2.57, BSD userland) exactly like mine, so hosted `bash` 5.x behaviour, the runner's literal
  shell invocation, `$GITHUB_PATH`/`$GITHUB_ENV` hand-off and 256 KiB behaviour on `ubuntu-24.04` remain **NOT
  VERIFIED** on this branch.

Round 14 therefore does **not** satisfy the release precondition "the gate decides" in-tree. Publication stays frozen
until the owner answers the three-way question recorded in `Docs/CI_GATES.md` §9.14 -- (A) re-scope acceptance to
in-tree detection plus an external checklist, (B) make the gate advisory and enforce with M3+M10, (C) keep it blocking
-- and `guard-tautology`, T270-F4 and T1-b are batched into a single future digest move so the anchor is not churned
twice for one class of defect.

## Round 17-E3 (2026-12-01) — the out-of-band anchor, re-measured (TASK R17-E3, documentation truth sweep)

Append-only entry: not one character above this heading was edited, and the sweep's only in-place edits to this
ledger are none — the corrections landed in `Docs/CI_GATES.md`, which is where the anchor's operative record lives.
This entry exists because round 14 and round 17 wrote forward-looking sentences about a repository Variable, and a
reader in December is entitled to know what it actually holds.

**Measured 2026-12-01T06:36:39Z, read-only** (`gh api repos/iR0ham/RetouchStudio/actions/variables`): the repository
has exactly one Actions Variable, `WINDOWS_APP_READY=true`. `GET …/actions/variables/GATE_VERIFIER_SHA256` returns
**404 Not Found**. §14.4's "until it exists" and §14.6.2's "which does not exist yet" therefore remain true; what was
**not** true is the pair of sentences in `Docs/CI_GATES.md` that claimed the Variable "still holds" `a43c0fa7…`. It
never held anything. The owner action is a **create**.

**The §14.4 procedure still works, and every value this ledger names reproduces.** Executing the loop at
`§14.4:684-691` against committed blobs rather than a working tree — the same operation, because the loop's inputs are
file contents:

| head | §14.4's nine-member digest | this ledger's claim | result |
|---|---|---|---|
| `d8dbe91901` | `a33179887fb98f1bce97bc711fdfc940bedcdfa958ad58c805d3817e183159ca` | `:753` | **MATCH** |
| `64a9909746` | `a43c0fa738826e2a7213aa7e979715c9d9d8e374336438137e8740dd98e68dab` | `:755`, `:843`, `:879` | **MATCH** |
| `6607c1db9b` | `4a732abc64749b91393c3c56aa9a25e39954b9de553671b47631a08d897b1bbe` | `Docs/CI_GATES.md:4602`, `:4738` | **MATCH** |
| `addba1f26a` | `38bb237de60fb589b7ec16289c274a508aac108ad31516979379f4e23c3896c0` over **eleven** members | `Docs/CI_GATES.md:4602`, `:4739` | **MATCH** |

The fourth row is the state change since §14.6: the member list grew from nine to eleven when `ci.yml:185` added
`Tests/Conformance/run-conformance.sh` and `Tests/Conformance/conformance.py`. §14.4's heading ("one Variable, nine
files") stays correct for the heads it names and is now head-scoped history; the enumeration itself belongs to
`ci.yml:185`, and `Docs/CI_GATES.md`'s Round 17-E3 addendum §A carries the eleven-row table and both reproductions.
One measured trap belongs here too: today's eleven-name list applied to `6607c1db` hashes to `da745a4820ca…`, not to
`38bb237d…`. An anchor is a property of a head, so a re-pin value must be computed from the tree a run checks out —
never from the current convention.

**Reachability, which no entry above this one established:** the anchor step does not exist on any ref GitHub is
currently serving. `main` = `fd2ce021`, PR #141's head `4a5f3b2a` and PR #142's head `82b3b09f` each carry a 597-line
`ci.yml` containing `GATE_VERIFIER_SHA256` **zero** times, and `git merge-base --is-ancestor` reports the introducing
commit `2dca231` (2026-11-29) as outside `main`'s ancestry. Consequences, stated carefully:

* No run recorded in this ledger was red because of the missing Variable, and none could have been. §14.5's,
  §14.6.2's and §9.14's "no CI ran" claims about the *gate* remain as written.
* The boundary has therefore **never been exercised on a runner**. §14.6.1's conclusion — enforcement of this class
  lives outside the tree — is not weakened by that, but the out-of-band value's operational behaviour is still known
  only from the local simulations in `Docs/CI_GATES.md:3847-3849` and from reading `ci.yml:179-193`, not from a log.
* Because `ci.yml:179-180` maps the Variable into the step environment, absence arrives as the **empty string**: the
  step prints `… holds [<unset>]` and dies at `:190`'s equality test under its own `set -euo pipefail`. A future
  reader looking in a log for a stale hex will find none.

**NOT VERIFIED after this entry.** Whether the owner will create the Variable, with which value, and in which order
relative to merging a head that carries the eleven-member loop; whether hosted `bash` 5.x renders `[<unset>]` as the
local `bash` 3.2.57 witness did; whether the eleven-member surface is the tier the owner wants at all — that is still
the unanswered three-way question recorded in `Docs/CI_GATES.md` §9.14, and this sweep changed no gate file.
