# [M23] DiskUsage pin flake — mechanism probe (run 2026-12-30, PR #177 remediation)

Observed during this remediation: two pre-existing model-store pins failed in one
capture and passed in the next, with no source change between the runs:

    FAIL [M23] documented: DiskUsage beside flat residue counts versioned trees only - 1024   (expected 1025)
    FAIL [M23] documented: install-over-legacy DiskUsage counts the version only - 505         (expected 506)

(The same family flakes run to run with no source change in between: eight
default-suite runs on this branch gave five green and three red, and two
inpaint-suite captures gave one red capture (`flake-inpaint-1.log`, both pins)
and one red capture (`flake-inpaint-2.log`, one pin) against otherwise identical
binaries — see the sampling table in `runs-summary.txt`. The three retained red
captures are `flake-default-1.log`, `flake-default-2.log`, `flake-default-3.log`.
Nothing under Windows/RetouchStudio.AI.Tests/ModelStoreChecks.cs or
Windows/RetouchStudio.AI/Models/ModelStore.cs was touched by this PR, and the
same exe alternated green/red, so the code state is not the variable.)

Cause, read from the code:
  * ModelStore.cs:564 and :1076 write the manifest field
    `InstalledAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0` — a
    double number of seconds, so its digits depend on the wall-clock millisecond.
  * ModelStore.cs:393 / :1268 compute `InstalledBytes = DirectorySize(directory)`,
    i.e. the sum of real file lengths in the version tree, manifest included.
  * ModelStore.cs:459 `DiskUsage()` sums those `InstalledBytes`.
  * The pins assert exact totals (1025, 506), so they hold only when the install
    lands on a millisecond whose shortest JSON form is the longest one.

Probe (System.Text.Json, .NET 10, throwaway console project outside the repo):

    long[] samples = { 1798599073000, 1798599073100, 1798599073776, 1798599073500,
                       1798599073250, 1798599073024, 1798599073128 };
    foreach (var ms in samples) { double v = ms / 1000.0;
        var json = JsonSerializer.SerializeToUtf8Bytes(new { installedAt = v });
        Console.WriteLine($"{ms} -> {v} json={json.Length} B"); }

Output:

    1798599073000 -> 1798599073       json=26 B
    1798599073100 -> 1798599073.1     json=28 B
    1798599073776 -> 1798599073.776   json=30 B
    1798599073500 -> 1798599073.5     json=28 B
    1798599073250 -> 1798599073.25    json=29 B
    1798599073024 -> 1798599073.024   json=30 B
    1798599073128 -> 1798599073.128   json=30 B

So a single manifest's serialized length moves by 1-4 bytes purely with the
clock. That is the whole ±1 discrepancy, and it is why the pin is flaky rather
than wrong: `DiskUsage` itself is behaving as documented (versioned trees only).

Consequence for this PR: no code change is due here. The pin belongs to the
model-store suite; making it robust means asserting the total modulo the
manifest, or pinning InstalledAt (e.g. an injected clock) instead of a byte
count. Reported to the Test Engineer as a follow-up; PR #176's DiskUsage work is
the branch that already touches this area, so this file is the evidence that the
flake is independent of #177.
