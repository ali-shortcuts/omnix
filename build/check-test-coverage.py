#!/usr/bin/env python3
"""Coverage ratchet gate (honest static proxy, not line coverage).

Professionals measure coverage and ratchet it: the number may only go up.
OMNIX has no coverlet/line-coverage wired yet, so this gate measures the
strongest signal available today: which OMNIX.Core source files are compiled
into the pure-logic test harness (tests/OMNIX.DatabaseTests) at all. A file
not compiled into the harness cannot be exercised by it, whatever the test
count says. Windows/WPF-only files are declared separately so the pure-logic
ratio is not diluted by code that needs a real Office host.

Usage: python3 build/check-test-coverage.py [--json] [--floor 74.0]
Exit 1 when inclusion falls below the floor (ratchet: raise the floor when
coverage rises, never lower it to make a red gate green).
"""
import argparse
import json
import pathlib
import re
import sys
from collections import defaultdict

ROOT = pathlib.Path(__file__).resolve().parent.parent
# Declared Windows/WPF-host-only: proven on a real Office machine, not here.
HOST_ONLY_PREFIXES = ("src/OMNIX.Core/Ui/",)
HOST_ONLY_FILES = {"src/OMNIX.Core/Properties/AssemblyInfo.cs"}


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--json", action="store_true")
    ap.add_argument("--floor", type=float, default=74.0,
                    help="minimum %% of Core files compiled into the harness")
    args = ap.parse_args()

    csproj = next((ROOT / "tests/OMNIX.DatabaseTests").glob("*.csproj"))
    text = csproj.read_text(encoding="utf-8", errors="replace")
    included = {
        p.replace("\\", "/")
        for p in re.findall(r'Compile Include="\.\.\\\.\.\\(src\\[^"]+\.cs)"', text)
    }
    all_files = {
        str(p.relative_to(ROOT))
        for p in (ROOT / "src/OMNIX.Core").rglob("*.cs")
    }
    covered = sorted(all_files & included)
    uncovered = sorted(all_files - included)
    host_only = [f for f in uncovered
                 if f.startswith(HOST_ONLY_PREFIXES) or f in HOST_ONLY_FILES]
    pure_uncovered = [f for f in uncovered if f not in host_only]
    pure_total = len(all_files) - len(host_only)
    pct_all = 100.0 * len(covered) / max(1, len(all_files))
    pct_pure = 100.0 * len(covered) / max(1, pure_total)

    by_area = defaultdict(lambda: [0, 0])
    for f in all_files:
        area = f.split("/")[2] if len(f.split("/")) > 3 else "(root)"
        by_area[area][1] += 1
        if f in included:
            by_area[area][0] += 1

    test_files = list((ROOT / "tests/OMNIX.DatabaseTests").glob("*.cs"))
    checks = sum(
        len(re.findall(r"\bCheck\(|\bEq\(", p.read_text(encoding="utf-8", errors="replace")))
        for p in test_files
    )

    report = {
        "core_files": len(all_files),
        "compiled_into_harness": len(covered),
        "pct_all": round(pct_all, 1),
        "pct_pure_logic": round(pct_pure, 1),
        "host_only_uncovered": len(host_only),
        "pure_logic_uncovered": pure_uncovered,
        "by_area": {k: {"covered": v[0], "total": v[1]}
                    for k, v in sorted(by_area.items())},
        "test_files": len(test_files),
        "static_check_calls": checks,
        "floor_pct_all": args.floor,
        "note": "static inclusion proxy, not line coverage; wire coverlet for true line %",
    }
    if args.json:
        print(json.dumps(report, indent=1, ensure_ascii=False))
    else:
        print(f"Core files: {len(all_files)}  compiled into test harness: "
              f"{len(covered)}  ({pct_all:.1f}% all, {pct_pure:.1f}% pure-logic)")
        print(f"Test files: {len(test_files)}  static Check/Eq calls: {checks}")
        for area, v in sorted(by_area.items()):
            print(f"  {area:16s} {v[0]:3d}/{v[1]:3d}")
        print(f"Pure-logic files NOT in harness ({len(pure_uncovered)}):")
        for f in pure_uncovered:
            print(f"  {f}")
        print(f"Host-only (WPF/Office, declared): {len(host_only)} files")
    if pct_all < args.floor:
        print(f"FAIL: inclusion {pct_all:.1f}% below ratchet floor {args.floor:.1f}%")
        return 1
    print(f"PASS: inclusion {pct_all:.1f}% >= floor {args.floor:.1f}% (ratchet up only)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
