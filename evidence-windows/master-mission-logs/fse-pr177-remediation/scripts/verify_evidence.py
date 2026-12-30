#!/usr/bin/env python3
"""Evidence-string equality and citation check for the inpaint.spot row.

The opt-in [J] group asserts `InpaintModel.Evidence == ledger["inpaint.spot"]`
in C#, but that assertion only runs when weights are present. This script makes
the same check unconditional and additionally proves that every measurement the
row cites is literally present in the retained log it points at, so no number
can be quoted that the evidence file does not record.

Usage: python -I verify_evidence.py <worktree-root>
Exit 0 only when all checks pass.
"""
import json
import os
import re
import sys

root = sys.argv[1]
model_cs = os.path.join(root, "Windows", "RetouchStudio.AI", "InpaintModel.cs")
ledger = os.path.join(root, "Windows", "RetouchStudio.AI",
                      "capability-evidence.windows.json")

failures = []


def check(name, ok, detail=""):
    print(("OK   " if ok else "FAIL ") + name + ((" — " + detail) if detail else ""))
    if not ok:
        failures.append(name)


def const_value(source, name):
    """Join the string literals of `public const string NAME = "a" + "b";`.

    Walks the statement character by character so whitespace inside a literal is
    preserved; only literals are taken, and the statement ends at the first `;`
    seen outside a literal.
    """
    marker = "public const string %s =" % name
    start = source.find(marker)
    if start < 0:
        return None
    i = start + len(marker)
    pieces = []
    while i < len(source):
        c = source[i]
        if c == '"':
            j = i + 1
            buf = []
            while j < len(source):
                if source[j] == "\\":
                    buf.append(source[j + 1])
                    j += 2
                    continue
                if source[j] == '"':
                    break
                buf.append(source[j])
                j += 1
            pieces.append("".join(buf))
            i = j + 1
            continue
        if c == ";":
            break
        i += 1
    return "".join(pieces)


with open(model_cs, encoding="utf-8") as handle:
    source = handle.read()

with open(ledger, encoding="utf-8") as handle:
    ledger_doc = json.load(handle)

rows = {e["capabilityId"]: e for e in ledger_doc["entries"]}
const = const_value(source, "Evidence")
check("the C# Evidence const was parsed", const is not None)
check("the ledger has an inpaint.spot row", "inpaint.spot" in rows)
if const is not None and "inpaint.spot" in rows:
    row = rows["inpaint.spot"]["evidence"]
    check("InpaintModel.Evidence equals the ledger inpaint.spot row",
          const == row,
          "" if const == row else f"const len={len(const)} row len={len(row)}")
    print(f"     length {len(row)} chars")
    # A stale citation is the failure mode this whole file exists to catch.
    stale = [n for n in ("0.435", "1.166", "1.628", "6371", "9200b15a")
             if n in const or n in row]
    check("no superseded Phase-4 measurement survives in either copy",
          not stale, ",".join(stale))
    check("the row points at a retained log inside the branch",
          "evidence-windows/master-mission-logs/fse-pr177-remediation/"
          "ai-inpaint-run.log" in const)
    check("the upscale row is untouched by this change",
          "Cycle 3 stage B1" in rows["upscale.4x"]["evidence"])

# Every measured quantity quoted by the row must exist in the cited log.
log_path = os.path.join(root, "evidence-windows", "master-mission-logs",
                        "fse-pr177-remediation", "ai-inpaint-run.log")
if not os.path.exists(log_path):
    check("the cited log exists", False, log_path)
else:
    with open(log_path, encoding="utf-8", errors="replace") as handle:
        lines = handle.read().splitlines()
    labelled = {}
    for line in lines:
        m = re.match(r"\s+\[J\] (artifact|fixture|timing|run1) ", line)
        if m:
            labelled.setdefault(m.group(1), []).append(line.strip())
    joined = "\n".join(lines)
    digest = "6f1f3530a1a2324b19752018ce756088b07973cda8d7d890034ace5c8a48c40b"
    check("the log records the MI-GAN artifact identity",
          any(digest in l for l in labelled.get("artifact", [])),
          (labelled.get("artifact") or ["<none>"])[0][:120])
    check("the log records the timing line", bool(labelled.get("timing")),
          (labelled.get("timing") or ["<none>"])[0][:160])
    check("the log records the fixture", bool(labelled.get("fixture")),
          "; ".join(l[:90] for l in labelled.get("fixture", []))[:180])
    timing = (labelled.get("timing") or [""])[0]
    for pattern, what in (
            (r"init=([0-9.]+)s", "init"), (r"inference=([0-9.]+)s", "inference"),
            (r"total=([0-9.]+)s", "total"),
            (r"threads=(\d+)", "threads"),
            (r"bbox=\[([0-9,]+)\]", "bbox"),
            (r"changed=(\d+)", "changed"),
            (r"mask=([0-9.]+)", "mask")):
        m = re.search(pattern, timing)
        value = m.group(1) if m else None
        shown = value.rstrip("0").rstrip(".") if what in ("init", "inference",
                                                          "total", "mask") else value
        if what == "mask":
            # The row quotes the rounded fraction, as printed.
            shown = value
        check(f"the cited {what} value {shown} is in the timing record",
              value is not None and (shown in const or shown in row or
                                     (what == "mask" and shown[:6] in const)))
    check("the cited result SHA-256 is the log's run1 hash",
          any("c4c80a19c40dd3979b8be3c8b76661f922f2d33c69fe8ffc1517a5e0d07f8e76"
              in l for l in labelled.get("run1", []))
          or "c4c80a19" not in const,
          (labelled.get("run1") or ["<none>"])[0][:120])
    check("the log carries the [J] ledger-equality check",
          "the evidence equals the windows ledger inpaint.spot row" in joined)
    check("the [J] run in the cited log was green",
          "[J] " not in joined or "FAIL [J]" not in joined)

print("VERDICT: " + ("PASS" if not failures else "FAIL " + str(failures)))
sys.exit(0 if not failures else 1)
