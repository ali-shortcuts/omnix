#!/usr/bin/env python3
"""Fail if a workflow can auto-file per-run GitHub issues.

History: 143 of the 144 open issues on 2026-12-20 were auto-filed by
github-actions (98 TEMP VSTO diagnostics, 35 CI build failures,
10 silent-install cascades). CI failures must surface as annotations,
step summaries and artifacts -- never as one issue per run.
"""
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
WORKFLOWS = ROOT / ".github" / "workflows"
FORBIDDEN = [
    (re.compile(r"issues\s*:\s*write"), "issues: write permission"),
    (re.compile(r"gh\s+issue\s+create"), "gh issue create"),
    (re.compile(r"createIssue"), "createIssue API call"),
    (re.compile(r"TEMP VSTO diagnostic"), "TEMP VSTO diagnostic auto-issue"),
    (re.compile(r"CI build failure"), "CI build failure auto-issue"),
    (re.compile(r"SILENT-INSTALL failure"), "silent-install auto-issue"),
]

def main() -> int:
    failures = []
    for path in sorted(WORKFLOWS.glob("*.yml")):
        text = path.read_text(encoding="utf-8", errors="replace")
        for pattern, label in FORBIDDEN:
            if pattern.search(text):
                failures.append(f"{path.name}: forbidden {label}")
    if failures:
        print("FAIL: workflow auto-issue mechanism detected")
        for f in failures:
            print(" -", f)
        return 1
    print("OK: no workflow can auto-file GitHub issues")
    return 0

if __name__ == "__main__":
    sys.exit(main())
