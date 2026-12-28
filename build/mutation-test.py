#!/usr/bin/env python3
"""Mutation testing for OMNIX's highest-risk pure logic (lane B).

Each mutant is a single, deliberate, realistic bug injected into shipped
source (SUM->AVERAGE, Ask gate inverted, redaction bypass, off-by-one
range...). The targeted OMNIX_TEST_FILTER=mutation suite must FAIL for
every mutant; a mutant that passes is a surviving mutant = a weak test.

Usage:
  python3 build/mutation-test.py [--list] [--only NAME] [--keep-going]

Requires dotnet on PATH (or DOTNET env). Restores every file exactly,
even on failure. Exit 0 only if baseline passes and every mutant dies.
"""
import os, subprocess, sys, pathlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
DOTNET = os.environ.get("DOTNET", "dotnet")
CSPROJ = "tests/OMNIX.DatabaseTests/OMNIX.DatabaseTests.csproj"
DLL = "tests/OMNIX.DatabaseTests/bin/Release/net8.0/OMNIX.DatabaseTests.dll"

FC = "src/OMNIX.Core/Agent/Database/FormulaCatalog.cs"
TOOLS = "src/OMNIX.Core/Tools/Tools.cs"
REDACT = "src/OMNIX.Core/Logging/LogRedactor.cs"

# (name, file, exact old, exact new)
MUTANTS = [
    ("totals-sum-to-average", FC,
     'return "=SUM(" + Range(sheet, column, dataStartRow, dataEndRow) + ")";',
     'return "=AVERAGE(" + Range(sheet, column, dataStartRow, dataEndRow) + ")";'),
    ("totals-average-guard-offbyone", FC,
     'return "=IF(COUNT(" + range + ")=0,\\"\\",AVERAGE(" + range + "))";',
     'return "=IF(COUNT(" + range + ")=1,\\"\\",AVERAGE(" + range + "))";'),
    ("totals-count-counta-to-count", FC,
     'return "=COUNTA(" + Range(sheet, column, dataStartRow, dataEndRow) + ")";',
     'return "=COUNT(" + Range(sheet, column, dataStartRow, dataEndRow) + ")";'),
    ("totals-countif-to-countifs", FC,
     'return "=COUNTIF(" + range + "," + Quote(criteria) + ")";',
     'return "=COUNTIFS(" + range + "," + Quote(criteria) + ")";'),
    ("mode-ask-gate-inverted", TOOLS,
     "return mode == AgentMode.Ask &&\n                   ToolNames.IsWhitelisted(ToolNames.Normalize(toolName));",
     "return mode != AgentMode.Ask &&\n                   ToolNames.IsWhitelisted(ToolNames.Normalize(toolName));"),
    ("mode-write-gate-removed", TOOLS,
     "return mode == AgentMode.Ask && ToolNames.IsWriteTool(toolName);",
     "return false && ToolNames.IsWriteTool(toolName);"),
    ("mode-parse-ask-to-plan", TOOLS,
     'if (string.Equals(name, "Ask", StringComparison.OrdinalIgnoreCase))\n                return AgentMode.Ask;',
     'if (string.Equals(name, "Ask", StringComparison.OrdinalIgnoreCase))\n                return AgentMode.Plan;'),
    ("mode-parse-garbage-to-edit", TOOLS,
     "            return AgentMode.Plan;\n        }\n\n        /// <summary>User/model-visible mode name.",
     "            return AgentMode.Edit;\n        }\n\n        /// <summary>User/model-visible mode name."),
    ("redact-known-secrets-skipped", REDACT,
     "string result = RedactKnownSecrets(text);",
     "string result = text;"),
    ("redact-patterns-skipped", REDACT,
     "for (int i = 0; i < Patterns.Length && i < Replacements.Length; i++)",
     "for (int i = 0; i < 0; i++)"),
    ("redact-export-final-pass-skipped", REDACT,
     "            result = ReplaceMatches(result, BareIpv6Pattern, \"<redacted-ip>\");\n            return Redact(result);",
     "            result = ReplaceMatches(result, BareIpv6Pattern, \"<redacted-ip>\");\n            return result;"),
]

def run_suite():
    env = dict(os.environ, OMNIX_TEST_FILTER="mutation",
               DOTNET_CLI_TELEMETRY_OPTOUT="1")
    b = subprocess.run([DOTNET, "build", CSPROJ, "-c", "Release",
                        "--nologo", "-v", "q", "-p:RunAnalyzers=false"],
                       cwd=ROOT, env=env, capture_output=True, text=True)
    if b.returncode != 0:
        return None, "BUILD FAILED\n" + (b.stdout + b.stderr)[-2000:]
    r = subprocess.run([DOTNET, DLL], cwd=ROOT, env=env,
                       capture_output=True, text=True)
    tail = [l for l in (r.stdout + r.stderr).splitlines() if "passed" in l]
    return r.returncode == 0, (tail[-1] if tail else (r.stdout + r.stderr)[-500:])

def main():
    if "--list" in sys.argv:
        for m in MUTANTS: print(m[0])
        return 0
    only = None
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutants = [m for m in MUTANTS if not only or m[0] == only]
    print("baseline (unmutated) ...", flush=True)
    ok, info = run_suite()
    print("baseline:", "PASS" if ok else "FAIL", info, flush=True)
    if not ok:
        print("baseline must pass before mutation testing"); return 2
    killed = survived = errored = 0
    for name, rel, old, new in mutants:
        path = ROOT / rel
        original = path.read_text(encoding="utf-8")
        if original.count(old) != 1:
            print(f"{name}: ERROR anchor count={original.count(old)}")
            errored += 1; continue
        try:
            path.write_text(original.replace(old, new), encoding="utf-8")
            ok, info = run_suite()
        finally:
            path.write_text(original, encoding="utf-8")
        if ok is None:
            print(f"{name}: ERROR {info[:200]}"); errored += 1
        elif ok:
            print(f"{name}: SURVIVED (weak test!) {info}"); survived += 1
        else:
            print(f"{name}: killed {info}"); killed += 1
        sys.stdout.flush()
    total = killed + survived
    score = (100.0 * killed / total) if total else 0.0
    print(f"mutation score: {killed}/{total} killed = {score:.1f}%"
          f" (survived={survived} errored={errored})")
    return 0 if survived == 0 and errored == 0 else 1

if __name__ == "__main__":
    sys.exit(main())
