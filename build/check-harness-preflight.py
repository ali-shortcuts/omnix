#!/usr/bin/env python3
"""Preflight class audit for the WPF workspace-startup harness (v0.1).

PR209 CI repeatedly burned the full 240s outer kill on hangs that were
anonymous or misattributed (template steps, segment duplicate breaker,
dispatcher starvation, regex backtracking in CompactChatRegression).
This gate parses the harness + sibling acceptance scripts + the regex
sites fixed in the same class and asserts the invariants that keep any
future hang named, bounded and fast -- before push, without Windows:

  * every phase is PhaseBounded with an explicit budget (no unbounded
    Phase()), including the prelude and every WPF tail step;
  * the watchdog global cap (235s) sits inside the outer kill (240s),
    so a phase budget larger than the remaining global time still
    fails named at the cap instead of hanging to the kill;
  * no naked blocking wait on the STA thread: GetResult() only inside
    WaitPumped/WaitPumpedTask, no .Wait(), PushFrame only inside
    PushFrameBounded (timer-enforced Send-priority exit);
  * pumped-wait / dispatcher-pump budgets are themselves bounded;
  * Thread.Sleep only at the three audited sites;
  * fixture providers keep distinct args per round (duplicate-call
    breaker must not mask the 24/26 segment gates) and the template /
    message-cards assertions match current product behaviour;
  * sibling acceptance scripts bound ISCC/installer child runs
    (no Start-Process -Wait to the 60-minute job timeout);
  * the quadratic-regex sites stay length-bounded.

Worst-case phase budgets intentionally sum past the global cap (each
budget is sized for a slow-but-healthy runner); the watchdog cap is
the binding constraint, so the gate asserts cap < outer kill rather
than sum <= cap. Run: python3 build/check-harness-preflight.py
"""
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
failures = []


def check(ok, label):
    print(("PASS " if ok else "FAIL ") + label)
    if not ok:
        failures.append(label)


harness = (ROOT / "build/workspace-startup-acceptance.ps1").read_text(
    encoding="utf-8-sig")

# --- phases -------------------------------------------------------------
phases = re.findall(r'PhaseBounded\("([^"]+)"(?:\+cycle\+"([^"]+)")?,(\d+),', harness)
named = [(a + ("<cycle>" + b if b else ""), int(c)) for a, b, c in phases]
# WpfCycle phases run 3x; Settings/CompactChat once (cycle 0).
worst = 0
for name, budget in named:
    worst += budget * (3 if "<cycle>" in name else 1)
print("phases (name budget_ms):")
for name, budget in named:
    print("  %-42s %6d" % (name, budget))
print("  worst-case budget sum (3 WPF cycles): %d ms" % worst)
check(len(named) >= 24, "harness: >=24 bounded phases enumerated (%d)" % len(named))
check(all(0 < b <= 235000 for _, b in named),
      "harness: every phase budget explicit and <= 235s global cap")
check(not re.search(r'(?<!Bounded)\bPhase\("', harness),
      "harness: no unbounded Phase() remains")
check(any(n == "Prelude" for n, _ in named),
      "harness: prelude (cold localization/parsers) is phased")
check("Math.Min(Clock.ElapsedMilliseconds+budgetMs,235000)" in harness,
      "harness: watchdog deadline capped at 235s global bound")
check("WaitForExit(240000)" in harness,
      "harness: outer kill 240s, outside the 235s watchdog cap")

# --- waits --------------------------------------------------------------
getresult = [ln.strip() for ln in harness.splitlines()
             if "GetAwaiter().GetResult()" in ln]
check(len(getresult) == 2 and all("task" in ln for ln in getresult),
      "harness: GetResult() only inside WaitPumped/WaitPumpedTask (%d sites)"
      % len(getresult))
check(".Wait()" not in harness, "harness: no naked .Wait() blocking wait")
check(harness.count("Dispatcher.PushFrame") == 1,
      "harness: PushFrame only inside PushFrameBounded")
check("DispatcherPriority.Send,exitFrame" in harness
      and "DispatcherPriority.Background,exitFrame" in harness,
      "harness: frame exit timer-enforced at Send, drained at Background")
pumped = [int(x) for x in re.findall(r'WaitPumped(?:Task)?\(.*?,\s*(\d+),', harness, re.S)]
check(pumped and all(1000 <= b <= 60000 for b in pumped),
      "harness: %d pumped waits, budgets 1s..60s" % len(pumped))
pumps = [int(x) for x in re.findall(r'PumpDispatcher\((\d+),', harness)]
check(pumps and all(b <= 10000 for b in pumps),
      "harness: %d strict dispatcher drains, budgets <=10s" % len(pumps))
sleeps = re.findall(r'Thread\.Sleep\((\d+)\)', harness)
check(sorted(sleeps) == ["250", "5", "5"],
      "harness: Thread.Sleep only at audited sites (pump yield x2, slow fixture)")

# --- fixtures / assertions vs product ------------------------------------
check('"offset\\":"+Calls' in harness or '"offset\\":" + Calls' in harness
      or 'offset\\":"+Calls' in harness,
      "fixture: segment provider uses distinct offset per round")
check("progress?26:24" in harness,
      "fixture: segment gates asserted at 24 (no progress) / 26 (progress)")
check("steps.Count==(host==HostType.Word?5:3)" in harness,
      "fixture: template deck asserted 5 Word / 3 PowerPoint steps")
check("Message cards are not the default view" in harness,
      "fixture: message cards asserted as default chat view")

# --- sibling acceptance scripts ------------------------------------------
for name in ("runtime-policy-acceptance.ps1", "setup-powershell-acceptance.ps1"):
    text = (ROOT / "build" / name).read_text(encoding="utf-8-sig")
    code = "\n".join(ln for ln in text.splitlines()
                     if not ln.lstrip().startswith("#"))
    check("Start-Process" not in code or "-Wait" not in code,
          "%s: no unbounded Start-Process -Wait" % name)
    check("WaitForExit(120000)" in code,
          "%s: ISCC/installer child runs bounded at 120s" % name)
check("WaitForExit(120000)" in harness,
      "harness: csc.exe compile bounded at 120s")

# --- quadratic regex sites stay bounded -----------------------------------
redactor = (ROOT / "src/OMNIX.Core/Logging/LogRedactor.cs").read_text()
check(redactor.count("[A-Za-z0-9]{1,32}[_-]){0,8}") == 3,
      "regex: secret-name prefix bounded in all 3 patterns")
check(redactor.count(r"{1,64}@[A-Za-z0-9.\-]{1,255}") == 2,
      "regex: email parts RFC-bounded in both patterns")
check("{1,2048})\\?" in redactor and "{1,2048})#" in redactor
      and "{0,8192}?" in redactor,
      "regex: URL query/fragment path + PEM body bounded")
check("[A-Za-z0-9]+[_-])*" not in redactor,
      "regex: no unbounded secret-name prefix remains")
formula = (ROOT / "src/OMNIX.Core/Agent/Database/FormulaCatalog.cs").read_text()
check("[A-Z0-9\\.]{0,63}" in formula,
      "regex: Excel function-name pattern bounded")
markdown = (ROOT / "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs").read_text()
check(r"\[([^\[\]]{1,500})\]\(([^)]{1,2048})\)" in markdown,
      "regex: markdown link pattern bounded, no nested '['")
direction = (ROOT / "src/OMNIX.Core/Localization/TextDirection.cs").read_text()
check("[^\\s@]{1,64}@" in direction,
      "regex: direction URL/email pattern stays bounded (CompactChat class)")

print()
if failures:
    print("HARNESS PREFLIGHT FAILED: %d check(s)" % len(failures))
    sys.exit(1)
print("HARNESS PREFLIGHT PASS: %d phases, worst-case sum %d ms, "
      "global watchdog cap 235000 ms < outer kill 240000 ms"
      % (len(named), worst))
