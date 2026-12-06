# Branch Lifecycle

**Status:** permanent policy, adopted 2026-12-06. Binding for every branch created
after this document merges; existing branches are grandfathered and enter the system
through [Docs/branch-registry.tsv](branch-registry.tsv) instead of being renamed.
**Date:** 2026-12-06
**Measures:** the numbers in "The population, measured" were taken from a read-only
`git ls-remote` snapshot at 2026-12-06T00:24:46Z and from a local object walk of the
same fetch. Nothing in this document was inferred. The independent review of this PR
found four statements that the same fetch does not support and one rule the harness
does not implement; they are corrected in place, with the later snapshot recorded in
"Re-measurement" and every registry row re-checked against live remote state.

This document answers three questions: what a branch name may look like, what has to
be true before one is deleted, and how a deletion is proven to have been surgical.
The machine-readable half is [Docs/branch-registry.tsv](branch-registry.tsv).

## The population, measured

One `git ls-remote` of the default remote advertised **369 lines** (that word, not
"refs": `refs/tags/v1.0.0` is advertised twice, once as the tag object and once as its
peel, so 369 lines cover **368 distinct refs**, of which 202 are heads). The first pass of
this round read 363 lines / 200 heads; the numbers below are the 2026-12-06 re-measure taken
for this commit, reproducible with `git ls-remote origin` plus
`git for-each-ref --format='%(refname:strip=3) %(committerdate:short)' refs/remotes/origin`,
and consistent with the third capture column of *Re-measurement, 2026-12-06*:

| Namespace | Lines | Note |
|---|---|---|
| `refs/heads/*` | 202 | the number this policy governs |
| `refs/pull/*/head` | 155 | GitHub-owned, not deletable by us |
| `refs/pull/*/merge` | 9 | GitHub-owned |
| `refs/tags/*` | 2 | **one** annotated tag, `v1.0.0`, advertised twice: tag object `dde13e5c` and its peeled commit `d4e7d584` |
| `HEAD` | 1 | symbolic |

Those 202 heads carry **72 distinct first path segments**, **41 flat names** and
**161 nested names**; the longest name is 55 characters and two names embed a
version-shaped token (`v1-macos-delivery`, `w5-2.0.0-readiness`). Cluster sizes:
`windows/` 43, `preserve/` 33, `w5-*` 53 (32 flat + 21
nested under `w5-<n>/`), `docs/` 17, `r18/` 16, `r200/` 5, `ci/` 5, `feat/` 5, `fix/` 5, `reliability/` 3,
`test/` 2, `r202/` 2, plus a long tail of one-branch namespaces. By tip age, 107
heads predate 2026-11-20 and 34 have a tip from 2026-12-01 onward.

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

### Enumerating refs, and the two SHAs a tag has

`git ls-remote` prints one **line** per advertised ref, and an annotated tag is
advertised twice — once for the tag object, once for the commit it peels to. That is
why the table above has two tag lines but one tag. The release-tag gate compares
against the **peeled commit**, never the tag object; recording the object sha as if it
were a branch sha is the mistake this note exists to prevent, and the registry's tag row
carries both values for exactly that reason.

The enumeration that produced those two values, re-runnable against the live remote:

```
git ls-remote --tags origin
# dde13e5cbf33da857b9bce26753fbd9060f75d83   refs/tags/v1.0.0        <- tag object
# d4e7d584cc4244f3748536687651657a7ef9b2f0   refs/tags/v1.0.0^{}     <- peeled commit
git rev-parse 'v1.0.0^{commit}'    # d4e7d584cc4244f3748536687651657a7ef9b2f0
git cat-file -t dde13e5cbf33da857b9bce26753fbd9060f75d83   # tag
```

Measured the same way at the re-measurement below: exactly one tag ref, one object, one
peel. Any statement of the form "the repository has two tags" is a miscount of these
lines and is corrected here.

`for-each-ref` output is **not** a substitute for the remote read. On a `refs/tags/*`
line `%(objectname)` is the **tag object** and the commit only appears in
`%(*objectname)`; a listing that forgets the second field reports `dde13e5c…` where
`d4e7d584…` belongs and then matches nothing. The gate as scripted gets this right —
`precheck.sh:80` resolves `refs/tags/v1.0.0^{commit}`, which peels — but it **names the
tag instead of enumerating the namespace**, so protection extends exactly as far as one
literal string: the day a `v2.0.0` exists, a branch tip equal to its commit would pass
C1b. The enumeration form closes that hole and costs one line:

```
for t in $(git for-each-ref --format='%(refname)' refs/tags); do
  git rev-parse -q --verify "$t^{commit}" 2>/dev/null
done | sort -u          # every commit a tag points at; C1b refuses all of them
```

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

Two rules attach to this step. **A branch with no registry row is not authorised for
deletion** — the content gates protect the objects, the row protects the reason the
branch existed. **A branch that never becomes a PR must state its purpose in the
row**; `purpose: none` is the record of a branch that should not have been pushed.

The first rule is, as shipped, a policy statement rather than a mechanism: the round-202
harness never opens `Docs/branch-registry.tsv` (its only use of the file is prose), so a
head with no row was stopped only by whichever content gate happened to cover it. Of the
202 heads advertised at 16:57Z, **178 had no row** when this pass began — 173 after it
registered the
five open-PR heads that were missing. **PRE-1** in *Deletion is not authorised yet* is
the fix: the precheck must require an exact `kind=ref` row for the ref, refuse with the
reason `no registry row` when there is none, and treat a `pattern` row as the namespace
default it is, not as evidence about the ref. Absence from this file means *not yet
classified*, which is never a licence.

`parent_sha` is what makes a stale branch cheap to rebase and a lost branch cheap to
reconstruct, and it is the only field that lets a future reader tell "branched from
an old develop" apart from "branched from a sibling".

## Classification vocabulary

Four vocabularies are in use in this round and they are not interchangeable. Stating one
of them as "the" vocabulary hides the others, so all four are given here, and the
registry column remains the single place a ref's state is recorded:

| Where | Vocabulary | Size |
|---|---|---|
| Binding authority, `GIT-LIFECYCLE-AUTHORITY.md` §4 | `ACTIVE-WORK` `OPEN-PR-SOURCE` `MERGED` `SUPERSEDED` `UNIQUE-WORK` `PRESERVE` `BACKUP` `SAFE-TO-DELETE` `NEEDS-INVESTIGATION` | 9 |
| This document, list below | `active` `merged` `superseded` `preserved` `held` `protected` | 6 |
| Registry header (`classification`) | the six above **plus** `unclassified` | 7 |
| Registry header (`action`) | `never-delete` `keep-until-pr-closes` `delete-eligible` `owner-decision` `n/a` | 5 |
| Round ledger | `MERGED` `SUPERSEDED` `EMPTY` `CLEARED` | 4 |
| Harness sweep print | `MERGED (ancestor)` — a class plus a reason code, not an eighth class | — |

The mapping, one row per authority class. `SAFE-TO-DELETE` and `NEEDS-INVESTIGATION`
were the two classes absent from every other list, and they are the two that decide
whether this policy can be executed at all:

| Authority class | Registry `classification` | Registry `action` | Note |
|---|---|---|---|
| `ACTIVE-WORK` | `active` | `keep-until-pr-closes` | expects more commits |
| `OPEN-PR-SOURCE` | `active` | `keep-until-pr-closes` | the PR number lives in `purpose`; the registry has no separate class because a PR head is still active work |
| `MERGED` | `merged` | `delete-eligible` | head is an ancestor of a registered base |
| `SUPERSEDED` | `superseded` | `delete-eligible` | off-history with its tree on a base; weaker than `merged` — see the qualified invariant |
| `UNIQUE-WORK` | `held` | `owner-decision` | commits that exist nowhere else; **not** deletable |
| `PRESERVE` | `protected` | `never-delete` | the `preserve/**` class |
| `BACKUP` | `protected` | `never-delete` | `rescue/**`, the release namespaces, `v<digit>*` |
| `SAFE-TO-DELETE` | *(no class)* | `delete-eligible` | a derived **verdict**, not a state: `action` × unchanged sha × denylist × open-PR × sealed bundle × target-intact. Storing it as a class is how a stale verdict outlives a moved branch |
| `NEEDS-INVESTIGATION` | `unclassified` | `n/a` | a legitimate terminal state. At the re-measure **124** of the 202 heads are in it: 173 have no exact-name row, but 49 of those are classified `protected` by a `pattern` row (32 `preserve/**`, 13 `r18/**`, 3 `r200/**`, 1 `v<digit>`-shaped) and 0 more are an open-PR source. Never converted into a delete decision for convenience |

The registry header's own list is authoritative for the column's legal values; this
section explains them. `protected` and the six content classes are the vocabulary the
harness emits; `unclassified` is what a ref is when the harness emitted nothing.

Legal is not the same as used. Across the 41 rows of the registry at this head the
distribution is 19 `protected`, 15 `merged`, 6 `active` and 1 `held` — three declared
classes (`superseded`, `preserved`, `unclassified`) carry **no** row: the first because no
candidate in the validation set reached it without the tree-identity shortcut PRE-5
demands, the second because preservation is currently expressed as `protected` rows plus
the `preserve/**` pattern rather than as its own class, and the third because a row is
written only for a ref somebody classified. So a reader who searches the registry for
`superseded` or `preserved` and finds nothing has learned that no row has earned those
words, not that the vocabulary lacks them.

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

No ref is deleted while any commit reachable from it is reachable from nowhere else —
**with one stated exception**, the `superseded` class defined below. Stated without the
exception the sentence is contradicted by the harness's own witness two gates later, and
a reader who takes it literally will be surprised by a deletion that was authorised
correctly.

The enumeration is a command, not a description. It runs against a scratch store, never
the owner checkout, and the candidate's **own** ref must be excluded from the anchor set:
counting a ref as covered by itself returns 0 for every branch and is the vacuous answer
this recipe is written to avoid.

```
S=$SCRATCH          # an isolated clone; P6H_REPO=$S — see the note in Backup before deletion
SELF_REF=refs/heads/BRANCH_NAME                   # the candidate, named, not hashed
git -C "$S" fetch --no-tags origin \
    '+refs/heads/*:refs/remotes/origin/*' '+refs/pull/*/head:refs/remotes/pr/*'
git -C "$S" for-each-ref --format='%(objectname) %(refname)' refs/remotes/origin refs/tags \
  | /usr/bin/grep -v " $SELF_REF\$" | /usr/bin/awk '{print $1}' | /usr/bin/sort -u \
  > "$D/anchors-bt.txt"                           # branch tips + peeled tags
git -C "$S" for-each-ref --format='%(objectname) %(refname)' \
    refs/remotes/origin refs/remotes/pr refs/tags \
  | /usr/bin/grep -v " $SELF_REF\$" | /usr/bin/awk '{print $1}' | /usr/bin/sort -u \
  > "$D/anchors-btp.txt"                          # the same set plus the PR tips
git -C "$S" rev-list --count "$SHA" --not $(/usr/bin/tr '\n' ' ' < "$D/anchors-bt.txt")
git -C "$S" rev-list --count "$SHA" --not $(/usr/bin/tr '\n' ' ' < "$D/anchors-btp.txt")
```

Three traps in that pipeline are load-bearing, and each was hit and measured rather than
assumed. A bare `rev-list <sha> --not --remotes --tags` counts the candidate's own ref as an
anchor and answers 0 for every branch; `--not --remotes` also silently includes the local
`origin/HEAD` symbolic tip. Batch the anchors through `xargs -n 50` instead of one command
line and each batch becomes its own `rev-list`, so only the first batch answers and the count
is a lie about 50 anchors. And exclusion must be by **ref name**, never by sha: filtering the
list with `grep -v -x "$SHA"` also drops every anchor whose tip *equals* the candidate,
including a pull ref that is the other carrier of the very same commit, so the filter silently
changes the verdict. Measured on `w5-flake-control`
(`405dd7d88178d86211a775be9818c96ba65f9a36`), whose sha is shared by exactly one other ref,
`refs/pull/127/head`. The anchor set is whatever the remote advertises at the moment of the
check, so the counts below were re-measured at this file's own commit, in a fresh store built
by fetching `refs/heads/*` into `refs/remotes/origin/*` and `refs/pull/*/head` into
`refs/remotes/pr/*`: 203 remote-tracking branch lines (202 advertised tips plus the symbolic
`origin/HEAD`), 1 tag, 155 pull tips:

| anchor set | anchors, distinct shas | unique commits |
| --- | --- | --- |
| branches + tags, no exclusion | 202 | **0** — vacuous, the candidate anchors itself |
| branches + tags, candidate excluded by name | 201 | **1** |
| branches + tags + PR tips, candidate excluded by name | 220 | **0** |
| branches + tags + PR tips, candidate excluded by sha | 219 | **1** |

The anchor column moves when the remote gains or loses a branch; the verdict column does not,
and the verdict column is the one the row records.

The 0 in the middle row is **not integration**: the commit is reachable from a GitHub-owned
pull ref that points at the identical object, so no branch ever took the work. It is coverage
of a different kind, and the harness refuses the ref at the ancestry gate instead of trusting
a ref it cannot restore. The same run described in `ls-remote` lines rather than shas is 202
heads + 2 tag lines = 204 branch/tag lines, 203 once the candidate's own line is excluded, and
359 with the 155 `refs/pull/*/head` lines; the distinct-sha counts in the table are smaller
because many advertised refs share a tip.

For the never-delete table an anchor only counts if it is **a branch or a tag**.
`refs/pull/*/head` is not an anchor for that purpose: it is read-only, cannot be restored by a
push, and is not fetched by an ordinary clone (`refs/pull/*` needs an explicit refspec, which
the harness adds deliberately). `w5-flake-control` is the worked example: **1** unique commit
across the branch and tag anchors — the tip itself, the sole carrier of
`Docs/CI_WINDOWS_FLAKE_CONTROL.md`, 51 insertions, never merged into `develop` or `main` and
1 commit ahead of merge-base `11a4b8fc` — and the registry records it as `held`.

Two more refs were run through the same pair, because a rule with one example is an
anecdote. `w5-200-truthful-docs` (`a51a92359a9ba131c1c12d7e669af12febea7f4f`, the head of
open PR #141, whose base is `main`) answers **0** unique commits against the branch and tag
anchors and **0** with the PR tips — yet it is integrated in neither base: 24 ahead of `main`
with `main` as its merge-base, and against `develop` 2 ahead / 156 behind with merge-base
`4a5f3b2a`. The coverage comes from one sibling ref, `refs/heads/r18/docs-4cd0742b`
(`df635d23598f40db5c4123e9a3239adc7d6575e4`): `for-each-ref --contains` on the candidate names
exactly three refs — the candidate itself, `refs/pull/141/head`, and that sibling — so among
branches the sibling is the only other carrier, and the sibling's own tip is carried by nothing
but itself. C5 therefore raises no objection to this ref — its recorded verdict is the
quotation "nothing is lost by deleting this" — while C3 says "this work is integrated
nowhere"; and the two are reconciled only because the ref is the source of an open
PR, which is what `active` / `keep-until-pr-closes` means. The pair is load-bearing in a way the
first reading missed. Excluding **both** refs by name from the branch and tag anchors, the
sibling answers **9** unique commits and the candidate **2** — the same nine objects, the two
overlapping — so if the `r18/**` namespace rule ever stopped protecting that sibling, or a
future pass treated it as clutter, nine commits would stop being reachable from any branch or
tag: seven carried only by `refs/heads/r18/docs-4cd0742b` and two (`a51a9235…`, `03818d7b…`)
that reach `w5-200-truthful-docs` only through it. Measured `--contains` over the 155 fetched
pull tips then leaves **seven of the nine advertised by nothing at all** on the remote, pull
refs included; only those two survive in the PR namespace. None of the nine is contained in any
of the **33** `refs/heads/preserve/*` branches either — each of the 33 live tips was asked
directly, six more than the 27 the round mirror held — so the earlier round's preservation sweep does not cover them. That is the
strongest argument this section has for treating a namespace rule as protection rather than
housekeeping, and it is why deleting one ref of a carrying pair is not a reversible tidy-up.
This branch's own starting head
`07e4b881…` is the opposite shape and a warning: `develop` is its merge-base with **behind 0**,
so the branch is a clean fast-forward over the integration line, yet it holds **2** unique
commits against the branch and tag anchors, carried elsewhere only by `refs/pull/161/head`.
Until PR #161 merges, this branch is the sole carrier of the policy this file states.

`sec-hygiene-shell-digest` (`82b3b09fbc671088aa2d74afd7babcf7549e7295`, open PR #142, base
`main`) is the mirror image. Against `develop`, `rev-list --count develop..82b3b09f` = 0 and
`merge-base --is-ancestor 82b3b09f develop` returns rc 0, so C3 calls it `merged` — into the
other branch than the one the PR targets, which is 175 commits ahead of it — while
`for-each-ref --contains` finds the commit on 46 refs (31 branches or tags and 15 pull tips). Against
its own base `main` the same two calls read 3 ahead and rc 1, so the ancestry answer depends
entirely on which base is in the registered list.
C2 still pins the row to `keep-until-pr-closes` because the review is open. A row is never one
gate's answer; the `reason_code` column records which gate produced the action that binds, and
a base list containing only `develop` would mis-classify anything aimed at `main`.

So C5 counts a PR-carried commit as covered, which is deliberate: C5 is the belt and
C3/C4 are the braces. Take either gate away and the answer changes — the same branch
answers 1 and 0 depending on the anchor set, which is why the anchor set belongs in the
record, not the count alone. The dry run pins the pair with two opposite witnesses: a
synthetic branch whose tree is already on `develop` while its single commit is unique
(C4 passes, C5 refuses), and `w5-flake-control` (C3/C4 refuse, C5 passes on the
PR-inclusive count). Do not "simplify" one of them out.

**The `superseded` exception, stated precisely.** A ref whose head is off-history but
whose **tree** equals a tree reachable from a base is classified `superseded`, and C4
lets it through even though a unique commit exists. What is retained is the **content**
— the paths, byte-identical, on the base. What becomes unreachable is the **commit
object**: its message, its authorship, its parents. That is not nothing; it is the part
of history that records *why* the work existed. So a `superseded` row may be executed
only once its `evidence` field names the orphaned commit sha and the digest of the bundle
that covers it, sealed and restore-proved like any other. The author's own witness
`dryrun/superseded` (`96cf7ff266e4530bef8653b55e5aec40685f661a`, tree `cfdcd552…` — the tip
tree of `develop`) passed C4 and C5 and was deleted in the harness's **local** mirror, which is
what makes the sentence safe to write: no GitHub ref was touched. Its `delete.log` and
`post.log` records show `git push <mirror> --delete` rc 0, ref count 360 → 359, every other ref
byte-identical, and the bundle restoring the same sha and tree. One caveat those same records
make unavoidable: before the delete the commit was carried by **two** refs, `refs/heads/dryrun/superseded`
and a synthetic `refs/pull/999/head`, and the pull ref is still in the after-snapshot — so C5's
"0 commits unique across 359 other refs" passed partly because a fixture PR ref held the commit.
A real `superseded` execution must reproduce that result with no such carrier. The absolute
sentence at the top of this section does not describe that deletion; this paragraph does.

**What C4 does not prove.** The authority requires `SUPERSEDED` to be tree-identity
**plus per-path accounting of the relevant work**; the harness implements tree-identity
only, and it reads the base's trees from a **linear** log (`git log --format=%T`), so a
tree that exists only on a side branch counts as "already on the base". Two commits can
share a tree and differ in history — merge parents, revert chains, submodule gitlinks.
Until per-path accounting exists (**PRE-5**), a `superseded` verdict is weaker than a
`merged` verdict, must be recorded as weaker in the ledger, and must never be described
as "the work is on develop".

Two further consequences of the same rule: **`git gc`, `git prune` and
`git push --prune` are banned anywhere in this workflow** — deleting the last ref is
the moment objects become collectable, and a bundle is the only intended recovery
path; and **deleting a branch never authorises deleting its bundle** until the
registry row for that ref is closed with a postcheck result.

## Backup before deletion

A bundle, not a second branch, is the recovery vehicle. One bundle per ref:

```
# P6H_REPO must point at a scratch store. Run from the owner checkout, the harness
# materialises refs/heads/<ref> there, rewrites refs/remotes/* and removes the ref at
# exit — a write inside the one location this project declares strictly read-only.
P6H_REPO=$SCRATCH git bundle create <slug>.bundle refs/heads/<ref>   # a ref NAME, never a bare SHA
shasum -a 256 <slug>.bundle > <slug>.bundle.sha256                   # the seal
P6H_REPO=$SCRATCH git bundle list-heads <slug>.bundle   # must be exactly "<sha> refs/heads/<ref>"
P6H_REPO=$SCRATCH git bundle verify <slug>.bundle       # structural check ONLY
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
| `r202/**` | current-round PR sources and close records; the authority pre-seeds this namespace | yes, exact ref name in the clearing allowlist, once the round closes |
| any ref named as the `headRefName` of an open pull request | deletion closes the review | until the PR is closed |

Eleven `pattern` rows in the registry carry these rules (`main` and `develop` are one
line here and two rows there). Naming is **additive protection only** — it can never
remove protection, and it is not the mechanism the authority asks for. The authority
requires an immutable, digest-pinned denylist file (`BRANCH-DENYLIST.tsv`, columns
`ref sha reason evidence-id`, its sha256 recorded in the ledger header at batch start).
That file does not exist: a `find` over the round's scratch tree returns no match, and
this PR's tree contains only the two `Docs/` files. So protection today is a name pattern
in a script plus the eleven `pattern` rows — one edited line removes a class, and per-ref
or owner-reserved protection cannot be expressed at all. That gap is **PRE-4**, and until
it is closed this table is a description of intent, not an enforcement point.

The `r202/**` row is added by this pass because the namespace was missing here while the
authority pre-seeds it, and the script gap behind it was real rather than clerical:
`precheck.sh:50` lists `r18/*|r200/*|r202/*` in one pass-through case commented
"evaluated below", but only `r18` and `r200` *are* evaluated further, so an `r202` ref
reaches the `C1 deny-list: PASS` line (`:71`) with no class refusal. That is specific to
`r202`, not to the table as a whole — `main`/`develop` fail at `:47`, `preserve/*` at
`:48`, `rescue/*` at `:49`, the release namespaces at `:51`, version-shaped names at `:55`,
`r18/*` at `:60` and `r200/*` conditionally at `:67` — and today it is invisible, because
the one live `r202` head is carried by open PR #160 and C2 refuses it. The moment that PR
closes, the ref becomes a `develop` ancestor with 0 unique commits and only C1 stood
between it and `delete-eligible`, while the authority calls the class owner-only. The
script rule is **PRE-10**; this table and the registry `pattern` row are the Docs half.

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

Four scripts and a ledger append, one ref per invocation, each independently
re-checkable. The order is not cosmetic: steps 1–3 are the only ones that run before a
write is reachable, which is why the ledger row is step 3 and not step 6.

| Step | Script | Contract |
|---|---|---|
| 1 | `backup-bundle.sh <ref>` | bundle + sidecar + `list-heads` equality + `verify` + restore into an empty store with sha **and** tree equality |
| 2 | `precheck.sh <ref>` | read-only; re-derives every fact from the remote and the object graph (C0–C7); writes the `before` snapshot |
| 3 | ledger **INTENT** append | written and `fsync`ed **before** step 4 runs, never after it: ref, row id, classification, registry sha, live sha, tree, bundle path + digest, precheck rc and printed reason, timestamp. This is the crash-safety record — see *Crash safety* below |
| 4 | `delete-one.sh <ref>` | runs step 2 again **at delete time**, then `git push <remote> --delete refs/heads/<ref>` |
| 5 | `postcheck.sh <ref> <sha>` | P1 ref absent, P2 the before-line carried that sha, P3 count moved by exactly −1, P4 every other advertised line byte-identical, P5 the `main`/`develop` **shas** unchanged (the scripted `at` term is aliased to the before-tree, so today P5 proves one fact and not two — the tree claim needs `at="$(git rev-parse "$as^{tree}")"`, **PRE-7**), P6 the bundle restores sha and tree |
| 6 | ledger **RESULT** append | one dated row **whatever steps 4 and 5 return**, including a failure or a refusal: delete rc, postcheck verdict, timestamp. A run that appends only on PASS leaves no trace of the run that crashed |

The precheck gates, in the order they run:

- **C1 name rules** — before anything else, so a mistyped control name cannot report
  "ref absent" instead of "protected". One exception is recorded in *Never-delete
  registry*: the `r202/*` case at `precheck.sh:50` is a pass-through that no later line
  turns into a refusal, so this class is protected by policy and by this table, not yet
  by the script (**PRE-10**).
- **C0 remote truth** — the sha comes from `git ls-remote <remote> refs/heads/<ref>`,
  never from a local branch that may be stale, and the ref must exist.
- **C1b release-tag identity** — the sha must not be a commit a release tag points at.
  Measured form: the remote advertises **one** tag, `refs/tags/v1.0.0`, as two lines —
  tag object `dde13e5cbf33da857b9bce26753fbd9060f75d83` and peeled commit
  `d4e7d584cc4244f3748536687651657a7ef9b2f0` — and the gate compares branch shas against
  the **peeled commit**. Reproduce with `git ls-remote --tags origin` (both lines) or
  `git for-each-ref refs/tags --format='%(refname) %(objectname) %(*objectname)'`.
  Naming the tag, which `precheck.sh:80` does, is correct while one tag exists and blind
  to the next one; enumerate the namespace instead.
- **C2 open-PR source** — the live open-PR list, paged; an unparseable remote or a
  failed API call is a **refusal**, not a skip.
- **C3 ancestry** against each registered base, with **C4 tree-identity** as the
  fallback that produces `superseded`.
- **C5 unique commits** — non-zero list ⇒ refuse. An empty *exclusion* set also
  refuses, because a uniqueness test against nothing is vacuously true.
- **C6 bundle** — present, `verify`s, head list equals `"<sha> refs/heads/<ref>"`,
  and the sidecar digest matches.
- **C7 registry row and SHA-drift** — required by this policy, **not implemented** in the
  round-202 scripts (they never read `Docs/branch-registry.tsv`): the ref must carry an
  exact `kind=ref` row, and the row's `sha` must equal the sha C0 just advertised from
  the remote. Any inequality is a stale classification and must refuse, with **both**
  shas logged. See PRE-1 and PRE-2. The witness is not hypothetical: the review's own
  registry row for `r202/issue-159-deterministic-cancel` pinned `f40a388b3bf8…` / tree
  `2bd79fba7395…` at 00:24:46Z, and the remote advertised `f63ab173d8d6…` /
  `981dddc96f4d…` seven hours later — same name, same classification, two new commits.
  C0 would have deleted against the live sha while the row that justified the deletion
  described a different commit. That single row is why C7 compares the row and the remote
  rather than trusting either.

### Crash safety

Gates decide whether a delete may start; they say nothing about what survives a crash
halfway through. Three rules close that hole, and none of them is implemented in the
scratch scripts, where the only ledger line is written by `postcheck.sh` **on a PASS**:

- **INTENT before the push.** Step 3 appends the row to the ledger and `fsync`s it
  before `git push --delete` is reachable. A crash between the push and the postcheck
  then leaves a named, dated record of a ref that vanished, instead of silence.
- **RESULT always.** Step 6 appends in every outcome, refusal and failure included, so
  the ledger is a complete history of the batch and not a list of its successes.
- **Reconcile first.** Before any further delete in the same registry generation, the
  ledger is compared against the live `ls-remote` output: an INTENT row with no RESULT
  row is resolved by proving where the ref went (restored, deleted and postchecked, or
  unaccounted) and only then may the batch continue. Nothing may be deleted "blindly" —
  that is the whole reason the ledger is the pre-check's input and not its afterthought.

Those words — `INTENT`, `fsync`, `crash`, `resume`, `reconcile`, `blindly` — do not
occur in the round-202 scripts at all. The first real deletion needs the ledger to
exist before the push, not after it (**PRE-3**).

Deletion is held behind explicit environment gates. Measured in `delete-one.sh`, both are
equality tests read before any network command, so an unset variable is a refusal and not
a default:

- `P6H_ALLOW_REMOTE_DELETE` must equal `1`, or the script prints "REFUSE: the deletion
  gate is closed" and exits 1 (`:26`, `${P6H_ALLOW_REMOTE_DELETE:-0}` — unset behaves like
  off, and so do `0`, `yes` and an empty value).
- `P6H_ALLOW_GITHUB_DELETE` must additionally equal `1` when the resolved remote URL
  contains `github.com`, with the refusal naming the target (`:32`). No scripted stage of
  this round sets it.

**Status, stated as fact:** in this round neither variable was ever exported, no
`--delete` was executed against GitHub, and all **202** branch refs are still advertised —
the reviewer's before/after snapshots differ by additions only, and the ledger's clearing
file holds comments plus one isolated control (`cleared-refs.txt` is 5 lines, all `#`;
`cleared-control.txt` names the single `r200/c-close-record` control). What the two
variables do **not** provide is a gate that cannot be satisfied by a keystroke: `=1` is
one shell assignment away, and a log line saying "the gate was open" proves only that
someone typed 1. **PRE-8** is the upgrade: a third variable holding a literal token the
operator supplies, compared for equality before the delete path is reachable, with the
comparison outcome recorded in the ledger row so the evidence names *which* authorisation
was honoured. It is not implemented, it is not set, and nothing in this repository sets
`P6H_ALLOW_REMOTE_DELETE` either.

Argument validation precedes the gates in the delete path: a name containing `refs/`, `..`,
a leading `-`, whitespace, a `$`, or a glob character exits 2 before a write is reachable,
so `--all`, `--prune` and refspec forms cannot be passed by accident. That sentence
describes `delete-one.sh:25`. `precheck.sh:33` validates a narrower set (no glob test), so
`precheck.sh w5-*` classifies the wrong ref set while printing a clean verdict — the read
path cannot write, but its output must not be read as a ref-set guarantee (**PRE-9**). A
`PASS` from an earlier run never authorises a later delete; the delete script re-derives
the sha, re-runs the precheck, and aborts if either the rc or the before-snapshot is
missing.

## Deletion is not authorised yet

This section exists because a policy that lists gates can be read as a policy whose
gates exist. It is not. The scripts described above live in the round-202 scratch harness
and are **not vendored into this repository**: `Tools/` holds 36 paths, five of which
mention bundles, and all five of those are worker-payload tooling
(`Tools/bundle-worker.sh`, `Tools/validate-bundle.sh`, `Tools/audit-bundle-notices.sh`,
`Tools/test-bundle-notices.sh`, `Tools/test-bundle-runtime.sh`) — none is branch
lifecycle. Everything this document says about the harness is therefore a description
backed by measured evidence, not an enforcement point, and a follow-up PR that moves the
four scripts under `Tools/branch-lifecycle/` touches no GATE_SURFACE member and no file
the sidecar contracts describe. Until the eleven preconditions below are closed, **no ref
in this repository is authorised for deletion**, including the 15 rows whose `action`
reads `delete-eligible`: that column states what a *future* harness may conclude once the
preconditions hold, and nothing else.

| # | Precondition | Why it is open, measured |
|---|---|---|
| PRE-1 | `precheck.sh` must require an exact `kind=ref` registry row for the ref and refuse with reason `no registry row` when none exists | neither `precheck.sh` nor `delete-one.sh` reads `Docs/branch-registry.tsv`; the registry is referenced only in comments |
| PRE-2 | The row's `sha` must be compared with the sha C0 advertises, both logged, and any inequality must refuse | C0 derives the live sha and never compares it to a stored one; `LEDGER.md` has one sha column. One drifted row was observed during this review, so the gap is not theoretical |
| PRE-3 | An `INTENT` row appended and `fsync`ed **before** the destructive push, a `RESULT` row appended in every outcome, and a reconcile pass before the next delete | the only ledger line is `postcheck.sh:102`, written on PASS. `INTENT`, `fsync`, `crash`, `resume`, `reconcile`, `blindly` do not occur in the scripts |
| PRE-4 | Protection read from a digest-pinned `BRANCH-DENYLIST.tsv` whose sha256 the ledger header records; naming may add protection, never remove it | no file of that name exists anywhere in the round's evidence tree or in this PR's tree |
| PRE-5 | `superseded` must add per-path accounting to tree-identity, and account against every ref of the base rather than its linear log | C4 compares trees from `git log --format=%T`; the authority requires the accounting step and the scripts do not have it |
| PRE-6 | `P6H_REPO` must be required, with a non-scratch or unset value exiting 2 | the harness falls back to `pwd`; run from the owner checkout it writes refs there. This round ran against `$SCRATCH` and left the checkout byte-identical, by discipline rather than by code |
| PRE-7 | `postcheck.sh` P5 must derive its after-tree from the after-sha | `at="$bt"` aliases it; the same sha implies the same tree, so the check as written overstates itself rather than breaking |
| PRE-8 | A third delete gate holding an operator-supplied token, compared for equality before the delete path | `delete-one.sh:26,32` implement the two `=1` gates; no token variable exists |
| PRE-9 | `precheck.sh`'s argument validator must reject glob characters, like `delete-one.sh:25` | `precheck.sh:33` omits the glob test, so `precheck.sh w5-*` classifies the wrong ref set and still prints a clean verdict |
| PRE-10 | C1 must refuse `r202/*` by class, as it refuses `r18/*` | `precheck.sh:50` mentions `r202/*` in a pass-through case commented "evaluated below", but only `r18` and `r200` are evaluated, so an `r202` ref reaches the PASS line at `:71`. Today the one live `r202` head is caught by C2 (PR #160, open); the moment that PR closes it becomes a `develop` ancestor with 0 unique commits and C1 no longer stands in the way. The Docs half of this item is closed: the never-delete table and the registry both carry `r202/**` now |
| PRE-11 | Classification evidence must be sealed and re-derivable, in the repository or in a manifest that ships with the ledger | the registry's `evidence` column names scratch-local files (`control_*.log`, `uniq_*.txt`, `05_w5-flake-control_probe.txt`) and bundle digests, and 0 of the harness `bundles/` files appear in the round's two sealed manifests. Nothing here is at risk of being lost — step 1 re-bundles before any deletion — but after scratch cleanup none of the 25 classifications is re-derivable from the repository alone |

Closing any of PRE-1…PRE-10 in code is a separate, GATE_SURFACE-neutral PR under `Tools/`;
closing PRE-11 is an evidence task. None of them is closed by this document, and this
document does not claim otherwise.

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
- **80 heads — the ratchet.** A round may push the ordinary `feat/*`, `fix/*`, `docs/*`,
  `ci/*`, `exp/*` branches its work needs, but it may not **end** above the head count it
  started: the ratchet is measured against the count recorded in that round's opening
  ledger line, and a round that cannot close what it opened has to say so rather than add
  to the pile. Protected namespaces (`preserve/`, `rescue/`, `r*/`, release namespaces)
  still need a closing plan before their first push. The as-written form of this bullet —
  "no new branch may be pushed until the count is below 60" — is unenforceable at the
  current count, would have forbidden this very PR's own branch, and is replaced.
- **200 heads — breach state.** 202 at the 2026-12-06T16:57Z re-measure, 3.4× the trigger.
  In the breach state the ratchet still binds, and the only way out is the remediation
  plan below, not a pause in feature work. Nothing enforces any of these three numbers
  yet: they are policy until the precheck prints the count and the ledger keeps it.

Adoption therefore ships with a remediation plan, not an immediate purge: classify
every head into the registry (the object-graph work is mechanical and read-only),
bundle and delete the `merged` and `superseded` rows one at a time under the
procedure above, hold the `held` rows for owner decisions, and re-measure. The
count to reach is 60.

## Reference implementation and what it has not been shown to do

The scripts named above were built and exercised in the round-202 scratch harness (not
vendored here — see *Deletion is not authorised yet* for the measured statement and the
follow-up that can move them under `Tools/branch-lifecycle/`, which touches no
GATE_SURFACE member and no sidecar-described tool). Their verified and unverified
surface, stated plainly:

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
- **Proven read-only against GitHub**: 16 candidate prechecks plus 9 controls, with the
  before/after `ls-remote` snapshots byte-identical (363 advertised lines, 0 diff).
- **NOT VERIFIED**: no branch has ever been deleted from the real remote by this
  harness, so the delete/postcheck write path is proven only on a mirror; CI for this
  document's PR is reported by run id and not waited on; `refs/pull/*/merge`
  reachability is not modelled by C5 (it fetches `head` refs only); C2 depends on an
  authenticated `gh` and therefore refuses, not passes, when the API is unreachable;
  nothing here exercises Windows-host behaviour, packaged inference, MSI install,
  signing or notarisation.

## Re-measurement, 2026-12-06 (later the same day)

The review pass above is not the last word on these numbers, and a policy that quietly
keeps a stale census teaches the wrong lesson, so the same read-only commands were run
again between 2026-12-06T16:30Z and 16:57Z. Three captures now exist, and the difference
between them is the drift C7 is meant to catch:

| Quantity | 00:24:46Z (harness) | 04:32Z (`lsremote_live.txt`) | 16:57Z (this pass) |
|---|---|---|---|
| advertised lines | 363 | 366 | **369** |
| `refs/heads/*` | 200 | 201 | **202** |
| `refs/pull/*/head` | 153 | 154 | **155** |
| `refs/pull/*/merge` | 7 | 8 | **9** |
| tag lines | 2 | 2 | 2 |
| `HEAD` | 1 | 1 | 1 |

The 00:24:46Z capture survives only as counts in `01_ref_census.txt`, so the name-level
comparison is made against the 04:32Z file, which is kept whole. As sets it differs from
this pass by **3 added lines and 0 removed lines** — the new head
`r202/issue-157-licence-digest-enforcement` plus PR #162's `head`/`merge` pair — and by
**two branch shas that moved**, each a fast-forward of the earlier value with its own
`refs/pull/*` pair: `r202/issue-159-deterministic-cancel` `f40a388b…` → `f63ab173…`
(2 commits, `merge-base --is-ancestor` rc 0) and `r202/issue-157-licence-digest-enforcement`
`0b86ff65…` → `ac7afd3d…` (rc 0). Nothing was deleted and nothing was rewritten; a name-set
difference, not a count, is the only honest way to say that. Both moves are other workstreams
pushing their own integration branches, which is exactly why a row's `sha` is a timestamped
measurement rather than a fact about the world.

Per-row verification against this pass: the 25 `kind=ref` rows the review left were
re-derived, and **24 match in sha and tree, 1 drifted** (the branch above; its row carried
`f40a388b…` / tree `2bd79fba…` and is corrected in place with the superseded value
retained), **0 rows point at a ref that is no longer advertised**, and 0 disagree with a
recomputation of the class from the policy's own rules. Four open-PR heads had no row at
all and are added by this change, together with this branch's own row, which is the
registry half of findings F-1 and F-3. The tally after the additions is 15
`delete-eligible`, 5 `keep-until-pr-closes`, 9 `never-delete` by class, 1 `owner-decision`
— 30 `ref` rows over 29 heads plus the release tag, against 202 advertised heads.
Re-verified against the live listing: **29 MATCH, 0 true drift, 0 absent**, where the one
row that is not a plain match is `docs/r202-branch-lifecycle` itself, described next. A tag
row counts as a match when its `sha` equals **either** advertised line — see the next
section.
Three of the five new rows are `protected` rather than `active`: `r18/i-fix2-witness-6a8c640` and
`r18/i-fix2-witness2-6a8c640` sit inside the `r18/**` namespace, so C1 refuses them by name
even though they are also the heads of open PRs #146 and #147, and `r200/d-doc-truth` (PR
#153) is an uncleared `r200/**` conditional — the layering the never-delete table claims.
Nothing became deletable because of this pass.

One row is stale by construction and says so in its own `evidence` field:
`docs/r202-branch-lifecycle` pins `07e4b881…`, the head **before** the commit that adds the
row. A ref cannot record the sha of the commit that records it, so C7 must special-case the
row of the branch it is reading, and a verification pass run after this commit merges will
rightly report that one row as drift until the registry catches up.

`w5-flake-control` was re-derived with both anchor sets. Across the branch and tag anchors
(201 distinct shas, from 203 advertised branch and tag lines once its own line is excluded) it
answers **1** unique commit — itself. Adding the PR tips gives **0**, but only because
`refs/pull/127/head` points at the identical object, which is coverage by a GitHub-owned ref
rather than integration, so the first number is the one the policy acts on; exactly as
*Unique-work preservation rule* now states. It stays `held` / `owner-decision`.

### Verified ancestry facts

The registry's `parent_ref` / `parent_sha` columns are mostly `-` because legacy rows were
measured, not traced. The facts any future row can be checked against, from a full
non-shallow store of this repository:

```
git rev-list --max-parents=0 --all   # 1d44b149… and 45274b4c… — two roots (the history has
                                     # an imported first commit, so a single-root assumption is wrong)
git rev-list --max-parents=0 refs/remotes/origin/develop   # 45274b4c314222b6e2acc55d75433e3665d0b45e
git rev-list --count refs/remotes/origin/develop           # 1033 commits
git rev-list --count refs/remotes/origin/main              # 855 commits
find "$R202_WORK" -maxdepth 4 -name shallow   # 0 hits — no graft or stub in this round
```

A store that reports a different root, or a commit count far below these, is shallow and
its ancestry answers are graft artifacts, not history — `git log` in such a store stops
at the grafted commit and can make an ordinary merge (for instance the PR #96 merge
`44647b00199560b37a844adf603c9a904d65a59c`, a normal ancestor of `develop`) look like a
root. Re-fetch fully before drawing any lineage conclusion from a registry row.

### Recorded corrections

Four claims circulated with this PR's remediation before they were measured. They are
recorded here, with the command that settles each, rather than quietly dropped — including
corrections of this document's own earlier drafts.

- Three commits were named as an already-written fix. Only one of them resolves.
  `03818d7b172050236beeeda1cba6e0fc34f6d300` is real: `gh api
  repos/iR0ham/RetouchStudio/git/commits/03818d7b172050236beeeda1cba6e0fc34f6d300` answers
  200, its subject is `docs(2.0.0): close the five open PR #141 review findings`, it appears
  in `pulls/141/commits`, and it is the direct parent of #141's live head `a51a9235…` — one
  commit behind, and an ancestor of neither `develop` nor `main`. So it is a superseded
  revision of a *different* pull request, not a fix for this one; nothing on this branch was
  recovered from it. `cb82c021…`, `3f47e598…`, `f51e2305…` and `4992231e…` expand to no object
  anywhere this round can reach, and four independent probes with controls say so:
  `git rev-parse <prefix>` fails in every store this round uses;
  `git cat-file --batch-all-objects --batch-check` matches **none of their ids** in either store
  while a control sha of the same prefix length matches exactly 1; no line of `git ls-remote`
  (369 advertised lines) carries them; and the two REST routes disagree in a way that is
  itself evidence — `git/commits/<sha>` needs a full 40-character id and answers **404 to every
  abbreviated probe whether or not the commit exists** (`fd2ce021` → 404 while
  `45274b4c314222b6e2acc55d75433e3665d0b45e` → 200), whereas `commits/<sha>` resolves prefixes
  and answers **200 for a real commit and 422 for anything that does not resolve**, an
  all-zero sha included. An earlier draft of this section was right that the first route's 404
  proves nothing, and wrong to stop there: the prefix-capable route plus the object-store scan
  do discriminate. The verdict is therefore **not present in anything the remote publishes**,
  with one honest residual — a commit that lived only in an unpushed local store on another
  machine is invisible from here, and no such store is part of this round. The work is
  therefore authored on this branch, not recovered.
- A tag pair (`f51e2305…` object, `4992231e…` peel) and two protection lists
  (`p6-protected-names.csv`, `p6-c161-protected-names.csv`, 33 and 39 names) were cited as
  artifacts to reconcile. This repository advertises exactly one tag
  (`dde13e5c…` → `d4e7d584…`, measured above), and `find` over the round's whole evidence
  tree returns **zero** files named `*.csv`. The only files anywhere in the round whose text
  contains those two names are this document and the copy of it in the evidence directory, so
  the grep proves only that nothing *else* mentions them; neither is an artifact. There is no
  unanimous-versus-union set to fix here; the namespace rules that do exist are the eleven
  `pattern` rows and the never-delete table above, and they agree.
- Two class tokens (`G_CINNOVATION_PROTECTED`, `C_MERGED_PROTECTED`) and `MANUAL_REVIEW` were
  reported as rows missing from the vocabulary. `git grep` over this head finds them in exactly
  one place — this sentence, quoting the brief — and in no script, registry row or workflow, and
  the script's own classifier emits the seven classes in the table above. The real gap was that this document listed **seven** classes while the
  harness and registry use that same seven with three additional *reason* codes that had no
  row of their own; those are now mapped, not invented.

- Claims this document made about itself turned out to be one round stale, and they were
  corrected the same way as claims inherited from the brief. An earlier draft said the PR refs
  "would still advertise" the nine commits in the carrying-pair counterfactual above. That is
  false for seven of them: `--contains` over 155 fetched pull tips answers 1 pull ref for
  `a51a9235…` and `03818d7b…` and **0** for the other seven, and 0 of the nine are contained in
  any of the **33** live `refs/heads/preserve/*` branches (the round mirror held 27). A second draft cited the store it
  was measured in — "364 refs", "7,646 objects" — numbers that moved because the verification
  fetches themselves grew the store, so those sentences now cite a control object of the same
  kind instead of a total. The reachability table in *Unique-work preservation rule* carried
  anchor counts from a fetch taken before two branches appeared (200 / 227 / 226); re-measured
  against the remote at this commit they are 201 / 220 / 219, the verdict column is unchanged,
  and the `ls-remote` line total in the same paragraph is 359, not 358. None of these moves a
  classification: the drift was in the population, not in the gates, which is exactly the
  distinction the file insists on.

All of the above came from running the commands, not from re-reading the brief, which is the
point of C0 — and the third bullet's first two clauses are the rare case where the brief was
right that something was missing and wrong about what. The fourth bullet is a correction of
this document by itself, three rounds into the same PR.

## Changing this policy

Edit this file and the registry in one PR against `develop`, and re-run the negative
controls in the same sitting: a deny-list entry that no control exercises is an
unverified claim. The composite gate anchor
(`GATE_VERIFIER_SHA256`) covers eleven members and no `Docs/` path, so a Docs-only
change here must leave all eleven blobs and the anchor digest unchanged — that
equality is part of the PR's evidence, not an assumption.

The proof is cheap and must be run, not asserted. The anchor hashes eleven members, and
the list is the literal composition at `Tools/verify-gate.py:106` — four paths
(`SELF`, `PROBES`, `CIYML`, `RELYML` from `:64-67`), the five witness sidecars
(`:83-89`) and the conformance pair (`:95`):

```
Tools/verify-gate.py  Tools/gate-probes.tsv
.github/workflows/ci.yml  .github/workflows/release.yml
Tools/test-release-gate.sha256  Tools/ci-contract.sha256  Tools/release-contract.sha256
Tools/ci-workflow.sha256  Tools/release-workflow.sha256
Tests/Conformance/run-conformance.sh  Tests/Conformance/conformance.py
```

Two checks, in this order. First compare the eleven **blob ids** between the base commit
and this head — if all eleven pairs are equal the digest cannot have moved, and nothing
needs to be rehashed. Only then rebuild, in the shape `verify-gate.py:368` hashes: one
`<sha>  <path>` line per member, in that order, **written to a file and hashed once**.
Per-line command substitution across eleven separate invocations produced a false digest
in an earlier round and is not the recipe.

```
for f in "${MEMBERS[@]}"; do /usr/bin/shasum -a 256 "$f" | /usr/bin/awk -v p="$f" '{print $1"  "p}'; done > .anchor-manifest
/usr/bin/shasum -a 256 < .anchor-manifest          # 11 lines in, one digest out
```

Measured by this pass: `421454af` (the base), `07e4b881` (the reviewed head) and the head
this commit produces agree on all eleven blob ids, and hashing the eleven members out of
each one's object store — `git cat-file blob <ref>:<path> | shasum -a 256`, eleven lines in
a file, one digest out — reproduces
`a0e32b7f088c2cc31d255ef2f392ea75024572f73acc5b58e8e2e69673347cfc` identically on all three.
`.github/workflows/ci.yml` is blob `d55c93434a96e5427bd92da0cb51112eed15eb80` at 32,365 bytes
and 679 lines at all three. `main` is deliberately not in that list: at `fd2ce021` only four
of the eleven paths exist (`ci.yml`, `release.yml` and the conformance pair), its `ci.yml` is
blob `b7ef521a941fa25e522ff7a6194748165d794d30` at 597 lines, and seven members are absent, so
no comparable eleven-member digest exists there at all and a mismatch against `main` would not
be evidence about a change on an integration head. Both checks here are re-runnable from this
section alone, which is also why the change stays Docs-only: a vendored script would be a
twelfth member, and this pass's evidence is the transcript of running the two commands, not a
new tool.

The registry is data, so it follows the same rule: change a row only when the remote
disagrees with it, keep the superseded value in the row's own text so a reader can see
what moved, and never restate a number in this file that the registry does not carry.
