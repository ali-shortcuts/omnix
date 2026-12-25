#!/usr/bin/env python3
"""C# syntax gate: parse EVERY .cs file under src/ and tests/ with the
real Roslyn compiler (csc from the .NET SDK) and fail on any syntax
error (CS1xxx, plus CS0106 which is how a truncated method body shows
up: following members become 'modifier not valid for this item', and
CS0111/CS0101 duplicate-member/type from union-spliced lane merges).

Why: the Linux net8 test build compiles only the pure-logic slice, so
WPF/COM files (WorkspaceView.*, ExcelHostAdapter, PowerPoint
capabilities, ToolExecutor) were never parsed locally. Truncated
lines from lane merges passed 49,390 tests and only failed on the
Windows CI build. This gate parses all files in one csc invocation
(semantic errors from missing WPF/COM references are ignored; syntax
diagnostics are per-file and exact), twice: once plain and once with
OMNIX_PURE_TEST defined, so neither side of an #if can hide a
truncation. LangVersion 7.3 matches the shipped net48 projects.
"""
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
SYNTAX = re.compile(r"error (CS1\d{3}|CS0106|CS0111|CS0101)\b")


def find_csc():
    """Return (dotnet_exe, csc_dll) or (None, None)."""
    candidates = []
    exe = shutil.which("dotnet")
    if exe:
        candidates.append(exe)
    for home in (pathlib.Path.home() / ".dotnet-sdk8" / "dotnet",
                 pathlib.Path.home() / ".dotnet" / "dotnet"):
        if home.exists():
            candidates.append(str(home))
    for dotnet in candidates:
        try:
            out = subprocess.run([dotnet, "--list-sdks"], capture_output=True,
                                 text=True, timeout=60)
        except Exception:
            continue
        for line in out.stdout.splitlines():
            m = re.match(r"([\d.]+) \[(.+)\]", line.strip())
            if not m:
                continue
            csc = (pathlib.Path(m.group(2)) / m.group(1) / "Roslyn"
                   / "bincore" / "csc.dll")
            if csc.exists():
                return dotnet, csc
    return None, None


def main():
    files = sorted(
        str(p.relative_to(ROOT))
        for base in ("src", "tests")
        for p in (ROOT / base).rglob("*.cs")
        if "obj" not in p.parts and "bin" not in p.parts)
    if not files:
        print("check-csharp-syntax: no .cs files found", file=sys.stderr)
        return 1
    dotnet, csc = find_csc()
    if csc is None:
        print("check-csharp-syntax: no .NET SDK csc.dll found; "
              "install .NET 8 SDK to run this gate", file=sys.stderr)
        return 1
    errors = []
    with tempfile.TemporaryDirectory() as tmp:
        rsp = pathlib.Path(tmp) / "files.rsp"
        rsp.write_text("\n".join(files) + "\n", encoding="utf-8")
        for define in (None, "OMNIX_PURE_TEST"):
            cmd = [dotnet, str(csc), "/nologo", "/t:library",
                   "/langversion:7.3",
                   "/out:" + str(pathlib.Path(tmp) / "syntax.dll"),
                   "@" + str(rsp)]
            if define:
                cmd.insert(5, "/define:" + define)
            out = subprocess.run(cmd, cwd=ROOT, capture_output=True,
                                 text=True, timeout=600)
            for line in (out.stdout + out.stderr).splitlines():
                if SYNTAX.search(line):
                    tag = define or "plain"
                    errors.append("[%s] %s" % (tag, line.strip()))
    if errors:
        print("check-csharp-syntax: %d syntax error(s) in %d files:"
              % (len(errors), len(files)))
        for e in sorted(set(errors)):
            print("  " + e)
        return 1
    print("check-csharp-syntax: OK (%d .cs files parsed, plain + "
          "OMNIX_PURE_TEST, LangVersion 7.3)" % len(files))
    return 0


if __name__ == "__main__":
    sys.exit(main())
