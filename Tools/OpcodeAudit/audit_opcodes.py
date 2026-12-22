#!/usr/bin/env python3
"""Compare dispatch opcodes between poemtry-of-elves (source of truth) and S9A4 DNFServer.

Usage:
    python Tools/OpcodeAudit/audit_opcodes.py [--out Docs/ReleaseComparison/opcode-audit]
"""
import argparse
import collections
import json
import os
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_SOURCE = ROOT.parent / "poemtry-of-elves" / "src" / "FreshRoot"
DEFAULT_TARGET = ROOT / "Server" / "DNFServer"
CASE_RE = re.compile(r"\bcase\s+(\d{1,5})\s*(?::|when)")
OP_IS_RE = re.compile(r"\bop\s+is\s+([0-9\s\bor]+)")


def dispatch_cases(path: Path, start: str, end: str):
    lines = path.read_text(encoding="utf-8-sig", errors="replace").splitlines()
    i = next(k for k, l in enumerate(lines) if start in l)
    j = next(k for k, l in enumerate(lines) if k > i and end in l)
    res = collections.defaultdict(list)
    for idx in range(i, j):
        for m in CASE_RE.finditer(lines[idx]):
            res[int(m.group(1))].append((idx + 1, lines[idx].strip()))
    return res


def intercept_ops(path: Path):
    """Extract guild op numbers routed by TryGuildAsync before the main switch."""
    if not path.exists():
        return set()
    txt = path.read_text(encoding="utf-8-sig", errors="replace")
    m = re.search(r"private async Task<bool> TryGuildAsync\(.*?\n    \}", txt, re.S)
    body = m.group(0) if m else txt
    out = set()
    for guard in re.finditer(r"op\s+is\s+not\s*\(([^)]+)\)", body):
        out |= {int(n) for n in re.findall(r"\b(\d{1,5})\b", guard.group(1))}
    for guard in re.finditer(r"op\s+is\s+((?:\d{1,5}\s*(?:or|,)\s*)*\d{1,5})", body):
        out |= {int(n) for n in re.findall(r"\b(\d{1,5})\b", guard.group(1))}
    return out


def cs_files(root: Path):
    out = {}
    for dp, dn, fns in os.walk(root):
        dn[:] = [d for d in dn if d not in ("obj", "bin")]
        for fn in fns:
            if fn.endswith(".cs"):
                out[fn] = Path(dp) / fn
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--source", type=Path, default=DEFAULT_SOURCE)
    ap.add_argument("--target", type=Path, default=DEFAULT_TARGET)
    ap.add_argument("--out", type=Path, default=ROOT / "Docs" / "ReleaseComparison" / "opcode-audit")
    args = ap.parse_args()

    A, B = args.source, args.target
    ca = dispatch_cases(A / "GameServer.cs", "private async Task DispatchCoreAsync",
                        "private async Task SyncTownPresenceAsync")
    cb = dispatch_cases(B / "Game" / "Systems" / "GameServer.cs", "private async Task DispatchCoreAsync",
                        "private async Task SyncTownPresenceAsync")
    guild_guard = intercept_ops(B / "Game" / "Systems" / "GameServer.GuildCompat.cs")

    only_a = sorted(set(ca) - set(cb))
    covered_by_guard = sorted(set(only_a) & guild_guard)
    missing = sorted(set(only_a) - guild_guard)
    only_b = sorted(set(cb) - set(ca))

    fa, fb = cs_files(A), cs_files(B)
    only_a_files = sorted(set(fa) - set(fb))
    only_b_files = sorted(set(fb) - set(fa))

    res_a = {p.name: p for p in A.glob("*.json")} | {p.name: p for p in A.glob("*.json.gz")}
    res_b = {p.name: p for p in (B / "Resources").glob("*.json")} | \
            {p.name: p for p in (B / "Resources").glob("*.json.gz")}
    only_a_res = sorted(set(res_a) - set(res_b))

    report = {
        "A_dispatch_cases": len(ca),
        "B_dispatch_cases": len(cb),
        "common_cases": len(set(ca) & set(cb)),
        "A_only_cases": only_a,
        "B_guard_covered": covered_by_guard,
        "A_missing_cases": missing,
        "B_only_cases": only_b,
        "A_only_cs_files": only_a_files,
        "B_only_cs_files_count": len(only_b_files),
        "A_only_resources": only_a_res,
    }
    args.out.parent.mkdir(parents=True, exist_ok=True)
    (Path(str(args.out) + ".json")).write_text(
        json.dumps(report, ensure_ascii=False, indent=1), encoding="utf-8")
    lines = [
        f"A dispatch cases: {len(ca)}  B dispatch cases: {len(cb)}  common: {len(set(ca) & set(cb))}",
        f"A only: {len(only_a)}  (B guard covered: {len(covered_by_guard)}  -> MISSING: {len(missing)})",
        f"B only: {len(only_b)}",
        f"A only .cs: {len(only_a_files)}  B only .cs: {len(only_b_files)}  A only resources: {len(only_a_res)}",
        "",
        "MISSING opcodes (%d): %s" % (len(missing), missing),
        "GUARD-COVERED opcodes (%d): %s" % (len(covered_by_guard), covered_by_guard),
        "B-ONLY opcodes (%d): %s" % (len(only_b), only_b),
        "",
        "A-only .cs files (%d):" % len(only_a_files),
    ]
    lines += ["  " + f for f in only_a_files]
    lines += ["", "A-only resources (%d):" % len(only_a_res)]
    lines += ["  " + f for f in only_a_res]
    (Path(str(args.out) + ".txt")).write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("\n".join(lines[:8]))


if __name__ == "__main__":
    main()
