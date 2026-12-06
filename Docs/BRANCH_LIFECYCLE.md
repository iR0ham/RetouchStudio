# Branch Lifecycle

**Status:** permanent policy, adopted 2026-12-06. Binding for every branch created
after this document merges; existing branches are grandfathered and enter the system
through [Docs/branch-registry.tsv](branch-registry.tsv) instead of being renamed.
**Date:** 2026-12-06
**Measures:** the numbers in "The population, measured" were taken from a read-only
`git ls-remote` snapshot at 2026-12-06T00:24:46Z and from a local object walk of the
same fetch. Nothing in this document was inferred.

This document answers three questions: what a branch name may look like, what has to
be true before one is deleted, and how a deletion is proven to have been surgical.
The machine-readable half is [Docs/branch-registry.tsv](branch-registry.tsv).

## The population, measured

One `git ls-remote` of the default remote advertised **363 refs**:

| Namespace | Lines | Note |
|---|---|---|
| `refs/heads/*` | 200 | the number this policy governs |
| `refs/pull/*/head` | 153 | GitHub-owned, not deletable by us |
| `refs/pull/*/merge` | 7 | GitHub-owned |
| `refs/tags/*` | 2 | one annotated tag, `v1.0.0`, plus its peeled entry |
| `HEAD` | 1 | symbolic |

Those 200 heads carry **72 distinct first path segments**, **41 flat names** and
**159 nested names**; the longest name is 55 characters and two names embed a
version-shaped token (`v1-macos-delivery`, `w5-2.0.0-readiness`). Cluster sizes:
`windows/` 43, `preserve/` 33, `docs/` 16, `r18/` 16, `w5-*` 53 (32 flat + 21
nested under `w5-<n>/`), `r200/` 5, `ci/` 5, `feat/` 5, `fix/` 5, `reliability/` 3,
`test/` 2, `r202/` 1, plus a long tail of one-branch namespaces. By tip age, 107
heads predate 2026-11-20 and 32 have a tip from 2026-12-01 onward.

The failure mode this policy exists to stop is not clutter. It is the opposite: a
cleanup that deletes the only ref holding a commit. Round 202 measured two near-miss
shapes in this repository's own history — a branch whose single commit was never
merged (`w5-flake-control`, see *Held*), and superseded branches whose head is
off-history yet whose tree already exists on `develop`. Both look identical to a
merged branch from a `git log --oneline -1` and are only separable by the object
graph.

## Naming convention

A new branch name is `<stream>/<item>-<slug>`, optionally suffixed with `-<7 hex>`
when two branches in one round share a slug.

- `<stream>` is one of `feat`, `fix`, `docs`, `ci`, `perf`, `refactor`, `chore`,
  `exp` for work that is intended to be deleted after integration, or one of the
  protected namespaces below for anything that is not.
- `<item>` is the GitHub issue (`i159`), the round (`r202`), or a scope word
  (`gate`). `<slug>` is 1–40 characters of `[a-z0-9-]`.
- Lowercase ASCII only, exactly one `/`, total length ≤ 60, no spaces, no `~^:?*[\`,
  no date in the name — dates belong to the registry row, not the ref.
- A name must **not** start with `v` followed by a digit. A release is a tag plus a
  `preserve/` backup, never a branch that looks like a version.

Existing names (`w5-200-*`, `sec-hygiene-*`, `m5-*`) are legacy: they are never
renamed, because a rename destroys the association with the PR that carries the same
name. They are retired by deletion once classified.

## At creation: register parent, target and purpose

Before pushing a branch, write its registry row. A row is one line of
`Docs/branch-registry.tsv` and must carry, at creation time:

| Field | Value |
|---|---|
| `kind` | `ref` |
| `name` | the branch name without `refs/heads/` |
| `parent_ref`, `parent_sha` | what it was cut from, in words and in hex |
| `target_ref` | the branch it is meant to merge into (`develop`, or `main` for a release fix) |
| `classification` | `active` |
| `purpose` | the PR number once it exists, otherwise the document that states the deliverable |
| `created_utc` | timestamp |

Two rules attach to this step. **A branch with no registry row cannot be deleted
without writing one first** — the content gates below protect the objects, the row
protects the reason the branch existed. **A branch that never becomes a PR must
state its purpose in the row**; `purpose: none` is the record of a branch that
should not have been pushed.

`parent_sha` is what makes a stale branch cheap to rebase and a lost branch cheap to
reconstruct, and it is the only field that lets a future reader tell "branched from
an old develop" apart from "branched from a sibling".

## Classification vocabulary

The vocabulary is the one the harness emits; the registry stores it verbatim.

- `active` — expects more commits. Never deletable, whatever the object graph says.
- `merged` — the head is an ancestor of a registered base (`git merge-base
  --is-ancestor <sha> <base>`). Deleting loses no commit.
- `superseded` — the head is off-history but its **tree** is already a tree of a
  commit on a base, and no commit unique to it exists. The content is on the base;
  only the commit message and authorship are not. This is the SUPERSEDED proof the
  release-gate work already used for `make-dmg.sh` and the fixture blobs.
- `preserved` — carried by a `preserve/`, `rescue/` or `v*`-tag ref. The branch is
  redundant; the class is what matters.
- `held` — unique commits exist and are integrated nowhere. **Not deletable.**
  Requires an owner decision: merge, document, or accept the loss in writing.
- `protected` — never-delete by class (see below), independent of content.

## Unique-work preservation rule

No ref is deleted while any commit reachable from it is reachable from nowhere else.
The enumeration is `git rev-list <sha> --not <every other ref>` over remote heads,
`refs/pull/*/head`, tags and local refs together.

An anchor only counts if it is a **branch or a tag**. `refs/pull/*/head` is excluded
as an anchor for this purpose: it is read-only, cannot be restored by a push, and is
not fetched by an ordinary clone (`refs/pull/*` needs an explicit refspec, which the
harness adds deliberately). `w5-flake-control` is the worked example — its unique
commit count across all refs is 0 because `refs/pull/127/head` carries it, yet it is
1 commit ahead of its merge-base and that commit — `Docs/CI_WINDOWS_FLAKE_CONTROL.md`,
51 insertions — was never merged into `develop` or `main`. The harness refuses it at
the ancestry gate rather than trusting a GitHub-owned ref, and the registry records
it as `held`.

So C5 counts a PR-carried commit as covered, which is deliberate: C5 is the belt and
C3/C4 is the braces. Remove either gate and the answer changes. The dry run pins the
pair with two opposite witnesses: a synthetic branch whose tree is already on `develop`
while its single commit is unique (C4 passes, C5 refuses), and `w5-flake-control`
(C3/C4 refuse, C5 would pass). Do not "simplify" one of them out.

Two further consequences of the same rule: **`git gc`, `git prune` and
`git push --prune` are banned anywhere in this workflow** — deleting the last ref is
the moment objects become collectable, and a bundle is the only intended recovery
path; and **deleting a branch never authorises deleting its bundle** until the
registry row for that ref is closed with a postcheck result.

## Backup before deletion

A bundle, not a second branch, is the recovery vehicle. One bundle per ref:

```
git bundle create <slug>.bundle refs/heads/<ref>      # a ref NAME, never a bare SHA
shasum -a 256 <slug>.bundle > <slug>.bundle.sha256    # the seal
git bundle list-heads <slug>.bundle                   # must be exactly "<sha> refs/heads/<ref>"
git bundle verify <slug>.bundle                       # structural check only
# restore proof: fetch into an EMPTY bare store, then compare sha AND tree
```

Three measured facts drive this format. `git bundle create` rejects a bare SHA
("ambiguous argument"), so the ref must exist locally under its real name — the
harness materialises it from the remote sha and removes it at exit. A bundle with one
extra byte appended still passes `git bundle verify` (measured: rc 0 on the corrupted
file), which is why every bundle carries a `sha256` sidecar and the precheck re-runs
`shasum -a 256 -c`. And comparing the **tree** as well as the commit catches the class
of failure where a ref is restored to an object that exists but whose content is not
what was deleted.

**Duplicate backups are banned.** If a ref's objects are already covered by an
existing `preserve/*` branch, an existing tag, or an existing bundle for the same
sha, no new backup may be created for it; the registry row records the covering
ref or bundle in `evidence` and the deletion proceeds. A per-round
`*-backup-<date>` branch converts one recoverable commit into a permanent ref that
then needs its own classification, its own bundle and its own never-delete entry —
the 33 `preserve/*` heads in the census above are the cost of not applying this rule
consistently, and each one that duplicates an already-covered sha is a permanent
liability rather than a safety margin. Before adding to `preserve/`, run the
uniqueness enumeration and record the answer.

## Never-delete registry

These classes are refused by name, before any content is examined, because a content
check on the wrong ref is meaningless. The list is mirrored in the harness's C1 gate.

| Pattern | Reason | Clearable? |
|---|---|---|
| `main`, `develop` | permanent integration branches | never |
| any `refs/tags/*`, and any branch whose sha a release tag points at | a release is a promise | never |
| `preserve/**` | the never-delete preservation class | never |
| `rescue/**` | the never-delete emergency class | never |
| `release/**`, `releases/**`, `milestone/**`, `backup/**`, `hotfix/**` | release namespaces | never |
| `v<digit>*` as a branch name | version-shaped names are treated as release backups | never |
| `r18/**` | round evidence; that round's refs were never classified | only by a policy change in this file |
| `r200/**` | conditional class — round 200 evidence, individually releasable | yes, exact ref name in the clearing allowlist |
| any ref named as the `headRefName` of an open pull request | deletion closes the review | until the PR is closed |

Clearing semantics are deliberately narrow: clearing is **per exact ref name**, never
per prefix, and the clearing record lives in the registry row
(`classification: cleared-for-deletion` plus the decision that produced it). The
harness reads a local file (`cleared-refs.txt`) that is a projection of that row;
adding a prefix there changes nothing, because C1 matches on the full
`refs/heads/<ref>` string. A cleared ref still has to pass every content gate —
clearing removes the name ban, not the safety analysis. That layered case was
exercised against `r200/c-close-record`: uncleared it refuses at C1, cleared it
refuses at C2 because PR #151 is open.

## Deletion procedure

Five scripts, one ref per invocation, each independently re-checkable:

| Step | Script | Contract |
|---|---|---|
| 1 | `backup-bundle.sh <ref>` | bundle + sidecar + `list-heads` equality + `verify` + restore into an empty store with sha **and** tree equality |
| 2 | `precheck.sh <ref>` | read-only; re-derives every fact from the remote and the object graph (C0–C6); writes the `before` snapshot |
| 3 | `delete-one.sh <ref>` | runs step 2 again **at delete time**, then `git push <remote> --delete refs/heads/<ref>` |
| 4 | `postcheck.sh <ref> <sha>` | P1 ref absent, P2 the before-line carried that sha, P3 count moved by exactly −1, P4 every other advertised line byte-identical, P5 `main`/`develop` sha and tree unchanged, P6 the bundle restores sha and tree |
| 5 | ledger append | one dated row: ref, sha, tree, classification, bundle path + digest, precheck rc and printed reason, delete rc, postcheck result, timestamp |

The precheck gates, in the order they run:

- **C1 name rules** — before anything else, so a mistyped control name cannot report
  "ref absent" instead of "protected".
- **C0 remote truth** — the sha comes from `git ls-remote <remote> refs/heads/<ref>`,
  never from a local branch that may be stale, and the ref must exist.
- **C1b release-tag identity** — the sha must not be the commit `v1.0.0` points at.
- **C2 open-PR source** — the live open-PR list, paged; an unparseable remote or a
  failed API call is a **refusal**, not a skip.
- **C3 ancestry** against each registered base, with **C4 tree-identity** as the
  fallback that produces `superseded`.
- **C5 unique commits** — non-zero list ⇒ refuse. An empty *exclusion* set also
  refuses, because a uniqueness test against nothing is vacuously true.
- **C6 bundle** — present, `verify`s, head list equals `"<sha> refs/heads/<ref>"`,
  and the sidecar digest matches.

Deletion is further held behind two explicit environment gates:
`P6H_ALLOW_REMOTE_DELETE=1` for any remote, and a second
`P6H_ALLOW_GITHUB_DELETE=1` that no scripted stage sets when the target URL contains
`github.com`. Argument validation precedes both: a name containing `refs/`, `..`, a
leading `-`, whitespace, or a glob character exits 2 before a write is reachable, so
`--all`, `--prune` and refspec forms cannot be passed by accident. A `PASS` from an
earlier run never authorises a later delete; the delete script re-derives the sha,
re-runs the precheck, and aborts if either the rc or the before-snapshot is missing.

## Cleanup as a closing step of every round

A round is not closed until it has produced:

1. the list of refs it created, each with a classification and an intended action;
2. a bundle for every ref it asks to delete, with its digest recorded;
3. the deletions themselves, one `delete-one.sh` per ref, each followed by
   `postcheck.sh` in the same sitting;
4. a ledger block containing one row per operation and one row per refusal, including
   refusals produced by controls;
5. the ref count before the round and after it, so the ceiling below is measurable
   rather than rhetorical.

Deleting is optional; **classifying is not.** A round that leaves branches
unclassified is what produced the 107 pre-2026-11-20 heads.

## Ref-count ceiling

Measured against `git ls-remote --heads`, on the default remote:

- **60 heads — maintenance trigger.** The round's closing step must include a cleanup
  evaluation of every non-`active` head, before new branches are cut.
- **80 heads — hard ceiling.** No new branch may be pushed until the count is below
  60. The only exception is a release branch under a protected namespace.
- **200 heads — breach state.** This is where the repository is now, 3.3× the trigger,
  and it is why the policy sets the trigger "long before" the observed number rather
  than at it.

Adoption therefore ships with a remediation plan, not an immediate purge: classify
every head into the registry (the object-graph work is mechanical and read-only),
bundle and delete the `merged` and `superseded` rows one at a time under the
procedure above, hold the `held` rows for owner decisions, and re-measure. The
count to reach is 60.

## Reference implementation and what it has not been shown to do

The scripts named above were built and exercised in the round-202 scratch harness
(not vendored here; a follow-up PR can move them under `Tools/branch-lifecycle/`,
which touches no GATE_SURFACE member and no sidecar-described tool). Their verified
and unverified surface, stated plainly:

- **Proven against a throwaway mirror** built to look like GitHub (200 heads, 153
  `refs/pull/*/head`, 2 tags): full bundle → precheck → delete → postcheck → restore,
  with the mirror returning to a byte-identical snapshot (356 → 355 → 356, 0 diff
  lines) and the restored ref equal in sha **and** tree.
- **Proven negative controls**: the protected classes refuse with their named reason,
  an uncleared and a cleared `r200/*` both refuse (C1 then C2), a tampered bundle
  refuses at C6 while `git bundle verify` alone accepts the same file, a branch with
  unique work refuses at C3/C4, an off-history branch whose tree is on `develop`
  passes via C4 with a PR-carried commit and is then deleted, postchecked and
  restored, and a collateral ref created after the snapshot makes postcheck **fail**
  P3 and P4 — so the "nothing else moved" claim is not vacuous.
- **Proven read-only against GitHub**: 16 candidate prechecks plus 9 controls with the
  before/after `ls-remote` snapshots byte-identical (363 lines, 0 diff).
- **NOT VERIFIED**: no branch has ever been deleted from the real remote by this
  harness, so the delete/postcheck write path is proven only on a mirror; CI for this
  document's PR is reported by run id and not waited on; `refs/pull/*/merge`
  reachability is not modelled by C5 (it fetches `head` refs only); C2 depends on an
  authenticated `gh` and therefore refuses, not passes, when the API is unreachable;
  nothing here exercises Windows-host behaviour, packaged inference, MSI install,
  signing or notarisation.

## Changing this policy

Edit this file and the registry in one PR against `develop`, and re-run the negative
controls in the same sitting: a deny-list entry that no control exercises is an
unverified claim. The composite gate anchor
(`GATE_VERIFIER_SHA256`) covers eleven members and no `Docs/` path, so a Docs-only
change here must leave all eleven blobs and the anchor digest unchanged — that
equality is part of the PR's evidence, not an assumption.
