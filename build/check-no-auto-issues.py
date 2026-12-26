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
ACTIONS = ROOT / ".github" / "actions"  # composite actions run with caller token
FORBIDDEN = [
    (re.compile(r"issues\s*:\s*write"), "issues: write permission"),
    (re.compile(r"permissions\s*:\s*write-all"), "write-all permission (includes issues)"),
    (re.compile(r"gh\s+api[^\n]*/issues\b"), "gh api issues endpoint"),
    (re.compile(r"/repos/[^\s'\"]+/issues\b"), "REST issues endpoint"),
    (re.compile(r"gh\s+issue\s+create"), "gh issue create"),
    (re.compile(r"createIssue"), "createIssue API call"),
    (re.compile(r"rest\.issues\.create"), "github-script rest.issues.create"),
    (re.compile(r"issues\.create\s*\("), "issues.create API call"),
    (re.compile(r"['\"]issues['\"]\s*:\s*['\"]write['\"]"),
     "quoted issues: write permission"),
    (re.compile(r"TEMP VSTO diagnostic"), "TEMP VSTO diagnostic auto-issue"),
    (re.compile(r"CI build failure"), "CI build failure auto-issue"),
    (re.compile(r"SILENT-INSTALL failure"), "silent-install auto-issue"),
]

def main() -> int:
    failures = []
    paths = sorted(WORKFLOWS.glob("*.yml")) + sorted(WORKFLOWS.glob("*.yaml"))
    if ACTIONS.is_dir():
        paths += sorted(ACTIONS.rglob("*.yml")) + sorted(ACTIONS.rglob("*.yaml"))
    # Scripts a workflow invokes are part of the workflow: a
    # `run: bash build/file-issue.sh` step escaped the YAML scan.
    invoked = []
    for path in paths:
        text = path.read_text(encoding="utf-8", errors="replace")
        for rel in re.findall(r"(?:build|tools)/[\w./-]+\.(?:ps1|sh|bat|py|js)", text):
            candidate = ROOT / rel
            # Gate scripts themselves carry the forbidden strings
            # as patterns; they are the checker, not a filer.
            if (candidate.is_file() and candidate not in invoked
                    and not candidate.name.startswith("check-")
                    and "contract-gates" not in candidate.name):
                invoked.append(candidate)
    for path in paths + invoked:
        text = path.read_text(encoding="utf-8", errors="replace")
        for pattern, label in FORBIDDEN:
            if pattern.search(text):
                failures.append(f"{path.relative_to(ROOT)}: forbidden {label}")
    if failures:
        print("FAIL: workflow auto-issue mechanism detected")
        for f in failures:
            print(" -", f)
        return 1
    print("OK: no workflow can auto-file GitHub issues")
    return 0

if __name__ == "__main__":
    sys.exit(main())
