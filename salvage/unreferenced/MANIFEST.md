# Salvage: unreferenced local-only git blobs (RetouchStudio owner repository)

- Captured: 2026-12-01 by the local-work preservation campaign (read-only extraction from `/Users/roham/RetouchStudio/.git`).
- Parent commit of this salvage branch: `fd2ce021e24c1c31a15b6f5698e54ca7f77ddc3d` (`main` on GitHub at capture time).
- Provenance: these objects are `git fsck --dangling` blobs in the owner's repository. No tree, commit, stash or
  reflog entry in any local or GitHub ref references them, and none matched a dirty working file across 415 scanned
  worktrees. They are historical index snapshots left by past `git add` operations (most likely agent working trees
  that were removed). Their exact author, task and intent are UNKNOWN.
- Inference method: content signature + nearest tracked file by size window and diff-line count. The `inferred_path`
  column is a best guess of the file these bytes were staged for; it is NOT an assertion about a real tracked file.
- None of these blobs is the content of a protected owner-checkout file (CompareCanvas.swift, Tests/ModelTests.swift,
  ToastPlacement.swift, ctrl-none) - blob ids were compared and do not overlap.
- Skipped: `e69de29bb2d1d6434b8b29ae775ad8c2e48c5391` (0 bytes, the canonical empty blob, trivially reproducible).

| blob (git sha1) | size (bytes) | inferred_path | diff lines vs tracked counterpart |
| --- | --- | --- | --- |
| `01022666bcd8caee99fc0168c2f34f31349d739b` | 56590 | `Docs/MASTER_PRODUCT_COMPLETION_STATUS.md` | 1673 |
| `6cc421a971161c8709f6dc2e569b23387ae5407e` | 56434 | `Docs/MASTER_PRODUCT_COMPLETION_STATUS.md` | 1520 |
| `02d3b6645956cab65f9fa738789bf74646446557` | 58461 | `Docs/MASTER_PRODUCT_COMPLETION_STATUS.md` | 1563 |
| `44582e871e853f42a3088c3ab60281a0c2d8a38f` | 58328 | `Docs/MASTER_PRODUCT_COMPLETION_STATUS.md` | 1561 |
| `741f289986dad72efeacb35b4108dd4f9ed43b9b` | 53692 | `Docs/MASTER_PRODUCT_COMPLETION_STATUS.md` | 1613 |
| `c59565ce92e6532a127973c3beec09b96438f60e` | 178596 | `Tests/ModelStoreTests.swift` | 1983 |
| `45cd5c5f17805bae83230d23d4867b90184b7ce8` | 173752 | `Tests/ModelStoreTests.swift` | 1852 |
| `989e7d7aa0ff21d4eca9f71d3ceaa8358e6b7132` | 123269 | `Tests/ModelStoreTests.swift` | 1023 |
| `58e41e6be84e9d1eac790d19717639d06c1e39f9` | 117281 | `Windows/RetouchStudio.AI.Tests/ModelStoreChecks.cs` | 1076 |
| `4e16efd8a60560f37d5db8d5096c117cbf6f6ecc` | 155593 | `Docs/RELEASE_2.0.0_READINESS.md` | n/a |
| `8045149dcbd338dbab30fb15e46abd99abc4b4c2` | 16841 | `Windows/RetouchStudio.App/ModelManagerWindow.xaml.cs` | 14 |
| `6ac7a7b43c84b814bdf68cf9d88433af7b60176b` | 11336 | `Sources/RetouchStudio/Models/ModelManager.swift` | 50 |
| `78eae728f71d1c81f01c0cc9c3e4102c3658aeda` | 47019 | `Sources/RetouchStudio/Models/ModelStore.swift` | 51 |
| `9b68342139873e30c2953ac182ab5d56e67da9f6` | 31952 | `Docs/AI_11_MODEL_EVALUATION.md` | 32 |
| `556ff9e180cdee38e24de90c5c0bf180a12a8578` | 39878 | `Docs/AI_11_ARCHITECTURE.md` | 38 |

## Restore
```
git fetch https://github.com/iR0ham/RetouchStudio.git refs/heads/preserve/salvage-unreferenced-blobs-20261201
git show --textonly FETCH_HEAD -- 'salvage/unreferenced/*'   # or check out FETCH_HEAD
```
