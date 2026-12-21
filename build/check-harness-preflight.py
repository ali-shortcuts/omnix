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

Cert-store / contract-gate class (PR209 a564b93, e676f89): logical
CurrentUser TrustedPublisher/Root inherit LocalMachine copies, so
dev-cert removal and smoke assertions must use the physical
CurrentUser .Default store; CurrentUser My is file-based (no registry
oracle, no LocalMachine inheritance), so My survival is the logical
Cert: view + HasPrivateKey, baselined before install. Contract needles
are literal code text: never matched with PowerShell -like wildcards
([$i] is a character class there) and never interpolated -- a
double-quoted needle containing an unset $variable throws under
Set-StrictMode before any gate runs ($StoreName, e676f89).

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

# --- embedded C# is Framework C# 5 + compile invocation contract ---------
# PR209 c5d45a2: ps1 threw 'failed to compile' anonymously. The embedded
# C# was clean C# 5 (Roslyn /langversion:5 vs net48 + OMNIX.Core); the
# Start-Process wrapper discarded csc output and read a possibly-$null
# ExitCode under PS5.1. Pin both halves so neither recurs unnamed.
src_m = re.search(r"\$source = @'\n(.*?)\n'@\n", harness, re.S)
check(src_m is not None, "harness: embedded C# here-string extractable")
embedded = src_m.group(1) if src_m else ""
# Strip string/char literals + comments for the token scan.
stripped = re.sub(r'@"(?:[^"]|"")*"', '""', embedded)
stripped = re.sub(r'"(?:\\.|[^"\\])*"', '""', stripped)
stripped = re.sub(r"'(?:\\.|[^'\\])'", "''", stripped)
stripped = re.sub(r"//[^\n]*", "", stripped)
stripped = re.sub(r"/\*.*?\*/", "", stripped, flags=re.S)
for label, pat in (
        ("string interpolation", r'\$"'),
        ("nameof", r"\bnameof\s*\("),
        ("null-conditional", r"\?\.|\?\["),
        ("out var / out declaration", r"\bout\s+(var|[A-Z][\w.]*)\s+\w"),
        ("pattern matching is", r"\bis\s+[A-Z][\w.]*\s+[a-z_]\w*\b"),
        ("using static", r"\busing\s+static\b"),
        ("digit separator / binary literal", r"\d_\d|\b0b[01]"),
        ("post-net48 API", r"Task\.CompletedTask|Array\.Empty|ToHashSet|ValueTuple"),
):
    check(not re.search(pat, stripped),
          "embedded C#: no %s (Framework csc is C# 5)" % label)
# await inside catch/finally is CS1985 on Framework csc.
cs1985 = False
for m in re.finditer(r"\b(catch|finally)\b[^{]*\{", stripped):
    depth, i = 1, m.end()
    while i < len(stripped) and depth:
        depth += {"{": 1, "}": -1}.get(stripped[i], 0)
        i += 1
    if re.search(r"\bawait\b", stripped[m.end():i]):
        cs1985 = True
check(not cs1985, "embedded C#: no await in catch/finally (CS1985 class)")
for name, text in (("workspace-startup-acceptance.ps1", harness),) + tuple(
        (n, (ROOT / "build" / n).read_text(encoding="utf-8-sig"))
        for n in ("runtime-policy-acceptance.ps1",
                  "setup-powershell-acceptance.ps1")):
    code = "\n".join(ln for ln in text.splitlines()
                     if not ln.lstrip().startswith("#"))
    check("Start-Process" not in code,
          "%s: no Start-Process child (ExitCode $null class)" % name)
    check("RedirectStandardOutput" in code and "RedirectStandardError" in code
          and "ReadToEndAsync" in code,
          "%s: child stdout/stderr captured (no anonymous failure)" % name)
    check(".WaitForExit()" in code,
          "%s: no-arg WaitForExit flushes exit code before reading it" % name)
    check("$null -eq" in code and "ExitCode" in code,
          "%s: $null exit code is a named failure, not a false compile error" % name)
check("'/langversion:5'" in harness,
      "harness: csc language level pinned to C# 5")
check("compile input missing" in harness,
      "harness: every csc reference Test-Path checked before compile")
check("::error title=WPF harness csc compile" in harness,
      "harness: csc failure annotated with captured compiler output")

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

# --- cert physical store + literal contract gates (a564b93) -------------
remove_cert = (ROOT / "build/remove-dev-cert.ps1").read_text(encoding="utf-8-sig")
for label, needle in (
        ("physical provider named", "CERT_STORE_PROV_PHYSICAL_W"),
        ("physical provider (LPCSTR)14", "[IntPtr]14"),
        ("removal flags CU|open-existing", "0x00014000"),
        ("read-back flags CU|open-existing|readonly", "0x0001C000"),
        ("physical .Default name", r"($StoreName + '\.Default')"),
        ("physical registry oracle", "HKCU:\\Software\\Microsoft\\SystemCertificates\\"),
        ("allowlisted stores", "@('TrustedPublisher', 'Root')"),
        ("indexed removal literal", "$store.Remove($found[$i])"),
        ("physical scope evidence", "scope=physical-current-user-default"),
        ("SHA1 marker only", "'^[0-9A-F]{40}$'"),
):
    check(needle in remove_cert, "remove-dev-cert: %s" % label)
check("X509Store($StoreName, 'CurrentUser')" not in remove_cert,
      "remove-dev-cert: no logical CurrentUser store (inherits LocalMachine)")
check("$store.Open(" not in remove_cert and "Open('ReadWrite')" not in remove_cert,
      "remove-dev-cert: physical handle flags only, no OpenFlags reopen")
check("'LocalMachine'" not in remove_cert and "-addstore" not in remove_cert,
      "remove-dev-cert: never LocalMachine, never adds")
installer = (ROOT / "installer/installer.iss").read_text(encoding="utf-8-sig")
package = (ROOT / "build/package.ps1").read_text(encoding="utf-8-sig")
check("PrivilegesRequired=lowest" in installer
      and "PrivilegesRequiredOverridesAllowed" not in installer.split("[Code]")[0],
      "installer: per-user unelevated context pinned (no elevation override)")
check("Result := (Length(S) = 40);" in installer
      and "Length(S) = 64" not in installer
      and "{64}" not in package,
      "cert marker: 40-char SHA1 only in installer + package + helper")
smoke = (ROOT / ".github/workflows/windows-smoke.yml").read_text(encoding="utf-8-sig")
clean = smoke[smoke.index("Phase B: assert clean removal"):]
clean = clean[:clean.index("Collect smoke logs")]
check("physical CurrentUser\\$storeName .Default after uninstall" in clean
      and "was removed from LocalMachine\\$storeName by per-user uninstall" in clean,
      "smoke: physical CU absence + LocalMachine survival hard-asserted")
check("Cert:\\CurrentUser\\TrustedPublisher" not in clean
      and "Cert:\\CurrentUser\\Root" not in clean,
      "smoke clean-removal: no logical CurrentUser assertion (contradiction class)")
check(smoke.count("SystemCertificates") >= 6,
      "smoke: physical registry oracle used in prep, assert and report (%d sites)"
      % smoke.count("SystemCertificates"))
wildcard_gates = []
for ps1 in sorted((ROOT / "build").glob("*.ps1")):
    text = ps1.read_text(encoding="utf-8-sig", errors="replace")
    if re.search(r'-(?:not)?like\s+"\*\$', text):
        wildcard_gates.append(ps1.name)
check(not wildcard_gates,
      "contract gates: no -like wildcard needle matching in build/*.ps1 %s"
      % wildcard_gates)
for name in ("contract-gates.ps1", "real-evidence-contract-gates.ps1"):
    text = (ROOT / "build" / name).read_text(encoding="utf-8-sig")
    check(text.count("IndexOf($needle, [StringComparison]::OrdinalIgnoreCase)") == 2,
          "%s: Require-Contains/NotContains literal OrdinalIgnoreCase" % name)
check("$store.Remove($found[$i])" in remove_cert
      and "[$i]" in "$store.Remove($found[$i])",
      "contract literal: [$i] needle present verbatim (wildcard would miss it)")



# --- My file-based store + strict interpolation (e676f89) ---------------
check(r"SystemCertificates\My\Certificates" not in smoke,
      "smoke: no registry oracle for file-based CurrentUser My")
check("signing certificate present in CurrentUser\\My with private key "
      "before install" in smoke,
      "smoke: My survival baselined before install")
check("signing certificate was removed from CurrentUser\\My by uninstall"
      in clean and "HasPrivateKey" in clean,
      "smoke clean-removal: My signing key survival hard-asserted")
check("foreign certificate was removed from CurrentUser\\My" in clean,
      "smoke clean-removal: foreign My survival hard-asserted")
contract_gates = (ROOT / "build/contract-gates.ps1").read_text(
    encoding="utf-8-sig")
check(r'"X509Store(`$StoreName,' in contract_gates,
      "contract-gates: $StoreName needle escaped (strict interpolation)")

# Strict-mode interpolation class: in every Set-StrictMode script under
# build/ + tools/, a double-quoted string may only reference variables
# the script assigns (assignment, foreach, param/function parameters)
# or PowerShell automatics. An unassigned reference is either a literal
# needle that must be backtick-escaped/single-quoted, or a real unset
# variable that throws at runtime -- both burned CI in e676f89.
_PS_AUTO = {
    "true", "false", "null", "_", "args", "env", "LASTEXITCODE",
    "PSScriptRoot", "PSCommandPath", "Matches", "Error", "Host", "PID",
    "PWD", "HOME", "PROFILE", "PSVersionTable", "ExecutionContext",
    "MyInvocation", "input", "foreach", "switch", "PSBoundParameters",
    "PSCmdlet", "PSItem", "IsCoreCLR", "IsLinux", "IsMacOS", "IsWindows",
    "NestedPromptLevel", "ConsoleFileName", "StackTrace", "Sender",
    "Event", "EventArgs", "EventSubscriber", "SourceArgs",
    "SourceEventArgs", "PSDebugContext",
}


def _balanced(text, start):
    depth = 0
    for i in range(start, len(text)):
        if text[i] == "(":
            depth += 1
        elif text[i] == ")":
            depth -= 1
            if depth == 0:
                return text[start:i + 1]
    return text[start:]


def _ps_assigned(text):
    names = set(re.findall(
        r"\$([A-Za-z_][A-Za-z0-9_]*)\s*(?:\+=|-=|\*=|/=|=)(?!=)", text))
    names |= set(re.findall(
        r"foreach\s*\(\s*\$([A-Za-z_][A-Za-z0-9_]*)", text))
    names |= set(re.findall(r"\[ref\]\$([A-Za-z_][A-Za-z0-9_]*)", text))
    for pat in (r"\bparam\s*\(", r"function\s+[\w-]+\s*\("):
        for m in re.finditer(pat, text):
            names |= set(re.findall(r"\$([A-Za-z_][A-Za-z0-9_]*)",
                                    _balanced(text, m.end() - 1)))
    return names


def _ps_double_quoted(line):
    out, i = [], 0
    while i < len(line):
        if line[i] == '"':
            j, buf = i + 1, ""
            while j < len(line):
                if line[j] == "`":
                    buf += line[j:j + 2]
                    j += 2
                    continue
                if line[j] == '"':
                    if j + 1 < len(line) and line[j + 1] == '"':
                        buf += '""'
                        j += 2
                        continue
                    break
                buf += line[j]
                j += 1
            out.append(buf)
            i = j + 1
        elif line[i] == "'":
            j = i + 1
            while j < len(line):
                if line[j] == "'":
                    if j + 1 < len(line) and line[j + 1] == "'":
                        j += 2
                        continue
                    break
                j += 1
            i = j + 1
        else:
            i += 1
    return out


strict_hits = []
strict_files = 0
for _base in ("build", "tools"):
    for _ps1 in sorted((ROOT / _base).glob("*.ps1")):
        _text = _ps1.read_text(encoding="utf-8-sig", errors="replace")
        if "Set-StrictMode" not in _text:
            continue
        strict_files += 1
        _assigned = _ps_assigned(_text)
        _in_here = False
        for _ln, _line in enumerate(_text.splitlines(), 1):
            if _in_here:
                if _line.strip() == '"@':
                    _in_here = False
                continue
            if _line.rstrip().endswith('@"'):
                _in_here = True
                continue
            if _line.lstrip().startswith("#"):
                continue
            for _s in _ps_double_quoted(_line):
                _s = re.sub(r"`\$", "", _s)
                for _m in re.finditer(r"\$\{?([A-Za-z_][A-Za-z0-9_]*)", _s):
                    if _m.group(1) not in _assigned \
                            and _m.group(1) not in _PS_AUTO:
                        strict_hits.append("%s/%s:%d $%s" % (
                            _base, _ps1.name, _ln, _m.group(1)))
check(not strict_hits,
      "strict interpolation: %d Set-StrictMode scripts, no unset "
      "$variable in double-quoted strings %s" % (strict_files, strict_hits))

print()
if failures:
    print("HARNESS PREFLIGHT FAILED: %d check(s)" % len(failures))
    sys.exit(1)
print("HARNESS PREFLIGHT PASS: %d phases, worst-case sum %d ms, "
      "global watchdog cap 235000 ms < outer kill 240000 ms"
      % (len(named), worst))
