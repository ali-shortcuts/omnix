#!/usr/bin/env python3
"""Preflight class audit for the WPF workspace-startup harness (v0.2).

PR209 CI repeatedly burned the full 240s outer kill on hangs that were
anonymous or misattributed (template steps, segment duplicate breaker,
dispatcher starvation, regex backtracking in CompactChatRegression).
This gate parses the harness + sibling acceptance scripts + the regex
sites fixed in the same class and asserts the invariants that keep any
future hang named, bounded and fast -- before push, without Windows:

  * every phase is PhaseBounded with an explicit budget (no unbounded
    Phase()), including the prelude and every WPF tail step;
  * the watchdog global cap (900s) sits inside the outer kill (910s),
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
Set-StrictMode before any gate runs ($StoreName, e676f89). Every
contract-gate needle in build/*contract*.ps1 is also simulated
literally against its target file (stale 'CurrentUser' needle,
3c7d1d4), so a needle orphaned by a rewrite fails here, not in CI.

Shipped-UI cross-check (lane B): harness FindName/cast/reflection/UI
literals vs XAML+localization, no switch/failover identifiers in src,
no dead public Core methods, no orphan localization keys, and no
stale shipped-UI phrases in current docs -- the copies that kept
resurrecting removed UI on Windows CI / real Excel.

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
check(all(0 < b <= 900000 for _, b in named),
      "harness: every phase budget explicit and <= 900s global cap")
check(not re.search(r'(?<!Bounded)\bPhase\("', harness),
      "harness: no unbounded Phase() remains")
check(any(n == "Prelude" for n, _ in named),
      "harness: prelude (cold localization/parsers) is phased")
check("Math.Min(Clock.ElapsedMilliseconds+budgetMs,900000)" in harness,
      "harness: watchdog deadline capped at 900s global bound")
check("WaitForExit(910000)" in harness,
      "harness: outer kill 910s, outside the 900s watchdog cap, inside the 60m job")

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
check(pumped and all(1000 <= b <= 100000 for b in pumped),
      "harness: %d pumped waits, budgets 1s..100s (segment arms 24-26 rounds)" % len(pumped))
pumps = [int(x) for x in re.findall(r'PumpDispatcher\((\d+),', harness)]
check(pumps and all(b <= 30000 for b in pumps),
      "harness: %d strict dispatcher drains, budgets <=30s" % len(pumps))
check("WaitPumpedProgress(armTask,()=>provider.Calls,90000,240000" in harness
      and 'PhaseBounded("SegmentGatewayRegression",510000' in harness,
      "harness: segment arms progress-aware (90s stall / 240s cap), phase 510s")
sleeps = re.findall(r'Thread\.Sleep\((\d+)\)', harness)
check(sorted(sleeps) == ["250", "5", "5"],
      "harness: Thread.Sleep only at audited sites (pump yield x2, slow fixture)")

# --- fixtures / assertions vs product ------------------------------------
check('ToolNames.VerifyExecutionPlan' in harness
      and '"segment-"+Calls' in harness,
      "fixture: segment filler is verify_execution_plan with distinct id per round (read filler stops at alignment guard call 9)")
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
check("workspace-startup-diagnostics.log" in harness
      and "OverallPass=$false" in harness,
      "harness: diagnostics log+json written on failure too (not only success)")

# --- quadratic regex sites stay bounded -----------------------------------
redactor = (ROOT / "src/OMNIX.Core/Logging/LogRedactor.cs").read_text()
check(redactor.count("[A-Za-z0-9]{1,32}[_-]){0,8}") == 6,
      "regex: secret-name prefix bounded in all 6 patterns")
check(redactor.count(r"{1,64}@[\p{L}\p{N}.\-]{1,255}") == 2,
      "regex: email parts RFC-bounded in both patterns")
check("{1,2048}))\\?" in redactor and "{1,2048}))#" in redactor
      and "{0,8192}?" in redactor,
      "regex: URL query/fragment path + PEM body bounded")
check("[A-Za-z0-9]+[_-])*" not in redactor,
      "regex: no unbounded secret-name prefix remains")
formula = (ROOT / "src/OMNIX.Core/Agent/Database/FormulaCatalog.cs").read_text()
check("Linear scanner, fail-closed" in formula and "[A-Z0-9" not in formula,
      "regex: Excel function-name scan linear/fail-closed, no unbounded pattern")
markdown = (ROOT / "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs").read_text()
check(r"!?\[([^\[\]]{0,500})\]\(([^()\s]{1,2048}" in markdown
      and "{0,512}" in markdown and "{1,2048})" in markdown,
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


# --- contract-needle simulation: every gate needle vs its target -------
# PR209 3c7d1d4: office-maintenance still demanded the quoted literal
# 'CurrentUser' in remove-dev-cert.ps1 after the physical-store rewrite
# removed the logical X509Store open -- a stale needle no local check
# simulated, so CI burned a round at 9/10. This section simulates ALL
# build/*contract*.ps1 needles locally with PowerShell string semantics
# (single-quote '' doubling, double-quote backtick escapes and $var
# interpolation, [char] concatenation) and each helper's own matching
# mode (Contains/IndexOf Ordinal = case-sensitive literal,
# OrdinalIgnoreCase, -match regex, -like wildcard), including
# foreach needle arrays and inline IndexOf/-match checks. Any needle
# that would fail in Windows CI, and any needle this simulator cannot
# resolve, fails preflight here first -- never push to discover it.
_ESC = "\x00"  # sentinel for a backtick-escaped $ (literal, no interp)


def _ps_args(s):
    """Tokenize a PowerShell argument list into (kind, value) pairs."""
    args, i = [], 0
    while i < len(s):
        c = s[i]
        if c in " \t\r\n,":
            i += 1
            continue
        if c == "#":
            break
        if c == "'":
            j, buf = i + 1, ""
            while j < len(s):
                if s[j] == "'":
                    if j + 1 < len(s) and s[j + 1] == "'":
                        buf += "'"
                        j += 2
                        continue
                    break
                buf += s[j]
                j += 1
            args.append(("str", buf))
            i = j + 1
            continue
        if c == '"':
            j, buf = i + 1, ""
            while j < len(s):
                if s[j] == "`" and j + 1 < len(s):
                    nxt = s[j + 1]
                    buf += {"n": "\n", "t": "\t", "r": "\r",
                            "$": _ESC}.get(nxt, nxt)
                    j += 2
                    continue
                if s[j] == '"':
                    if j + 1 < len(s) and s[j + 1] == '"':
                        buf += '"'
                        j += 2
                        continue
                    break
                buf += s[j]
                j += 1
            args.append(("dstr", buf))
            i = j + 1
            continue
        if c == "(":
            depth, j = 0, i
            while j < len(s):
                if s[j] == "(":
                    depth += 1
                elif s[j] == ")":
                    depth -= 1
                    if depth == 0:
                        break
                elif s[j] in "'\"":
                    q = s[j]
                    j += 1
                    while j < len(s):
                        if q == '"' and s[j] == "`":
                            j += 2
                            continue
                        if s[j] == q:
                            if j + 1 < len(s) and s[j + 1] == q:
                                j += 2
                                continue
                            break
                        j += 1
                j += 1
            args.append(("expr", s[i:j + 1]))
            i = j + 1
            continue
        m = re.match(r"\$([A-Za-z_][A-Za-z0-9_]*)", s[i:])
        if m:
            args.append(("var", m.group(1)))
            i += len(m.group(0))
            continue
        m = re.match(r"[^\s]+", s[i:])
        args.append(("bare", m.group(0)))
        i += len(m.group(0))
    return args


def _ps_value(arg, env):
    """Resolve one token to a string, or None if not statically known."""
    kind, val = arg
    if kind == "str":
        return val
    if kind == "var":
        v = env.get(val)
        return v if isinstance(v, str) else None
    if kind == "expr":
        inner, toks, buf, q, depth, i = val[1:-1].strip(), [], "", None, 0, 0
        while i < len(inner):
            c = inner[i]
            if q:
                buf += c
                if q == '"' and c == "`" and i + 1 < len(inner):
                    buf += inner[i + 1]
                    i += 2
                    continue
                if c == q:
                    if i + 1 < len(inner) and inner[i + 1] == q:
                        buf += inner[i + 1]
                        i += 2
                        continue
                    q = None
                i += 1
                continue
            if c in "'\"":
                q = c
            elif c == "+" and depth == 0:
                toks.append(buf)
                buf = ""
                i += 1
                continue
            elif c == "(":
                depth += 1
            elif c == ")":
                depth -= 1
            buf += c
            i += 1
        toks.append(buf)
        out = ""
        for t in toks:
            t = t.strip()
            m = re.fullmatch(r"\[char\](0x[0-9A-Fa-f]+|\d+)", t)
            if m:
                out += chr(int(m.group(1), 0))
                continue
            a = _ps_args(t)
            v = _ps_value(a[0], env) if len(a) == 1 else None
            if v is None:
                return None
            out += v
        return out
    if kind == "dstr":
        out, i = "", 0
        while i < len(val):
            if val[i] == "$":
                m = re.match(r"\$\(\$([A-Za-z_][A-Za-z0-9_]*)\)", val[i:]) \
                    or re.match(r"\$\{([A-Za-z_][A-Za-z0-9_]*)\}"
                                r"|\$([A-Za-z_][A-Za-z0-9_]*)", val[i:])
                if not m:
                    return None
                v = env.get(m.group(1) or m.group(2))
                if not isinstance(v, str):
                    return None
                out += v
                i += len(m.group(0))
                continue
            out += val[i]
            i += 1
        return out.replace(_ESC, "$")
    return None


def _helper_semantics(text):
    """Map helper name -> (polarity, mode) from its own definition."""
    sem = {}
    for m in re.finditer(r"function\s+([\w-]+)\s*\([^)]*\)\s*\{", text):
        name, depth, i = m.group(1), 1, m.end()
        while i < len(text) and depth:
            depth += {"{": 1, "}": -1}.get(text[i], 0)
            i += 1
        body = text[m.end():i]
        if "OrdinalIgnoreCase" in body:
            mode = "icase"
        elif "IndexOf" in body and "Ordinal" in body:
            mode = "ordinal"
        elif ".Contains(" in body:
            mode = "ordinal"
        elif "-match" in body:
            mode = "regex"
        elif "-like" in body:
            mode = "like"
        else:
            continue
        low = name.lower()
        if "notcontains" in low or "forbid" in low:
            pol = "forbid"
        elif "need" in low or "require" in low:
            pol = "require"
        else:
            continue
        sem[name] = (pol, mode)
    return sem


def _needle_found(mode, needle, target_text):
    if mode == "ordinal":
        return needle in target_text
    if mode == "icase":
        return needle.lower() in target_text.lower()
    if mode == "regex":
        # PowerShell -match: case-insensitive, .NET regex; (?i)/(?m)
        # inline flags in the pattern are honoured by Python too.
        return re.search(needle, target_text, re.I) is not None
    pat = "^" + re.escape(needle).replace(r"\*", ".*") \
        .replace(r"\?", ".") + "$"
    return re.search(pat, target_text, re.I | re.S) is not None


_sim_total, _sim_fail, _sim_unres = 0, [], []
_target_cache = {}


def _target_text(rel):
    if rel not in _target_cache:
        p = ROOT / rel.replace("\\", "/")
        _target_cache[rel] = p.read_text(encoding="utf-8-sig",
                                         errors="replace") \
            if p.is_file() else None
    return _target_cache[rel]


def _simulate(gate_name, lineno, label, rel, needle, pol, mode):
    global _sim_total
    _sim_total += 1
    if rel is None or needle is None:
        _sim_unres.append("%s:%d %s" % (gate_name, lineno, label))
        return
    text = _target_text(rel)
    if text is None:
        _sim_fail.append("%s:%d %s target missing: %s"
                         % (gate_name, lineno, label, rel))
        return
    try:
        found = _needle_found(mode, needle, text)
    except re.error as ex:
        _sim_unres.append("%s:%d %s regex %s: %r"
                          % (gate_name, lineno, label, ex, needle[:60]))
        return
    if found != (pol == "require"):
        _sim_fail.append("%s:%d %s %s/%s %s needle %r"
                         % (gate_name, lineno, label, pol, mode, rel,
                            needle[:80]))


for _gate in sorted((ROOT / "build").glob("*contract*.ps1")):
    _text = _gate.read_text(encoding="utf-8-sig", errors="replace")
    _lines = _text.splitlines()
    _sem = _helper_semantics(_text)
    # Static environment: string vars, Join-Path vars, arrays,
    # hashtable-of-paths, and text vars (Get-Content / Read-Repo).
    _env, _arrays, _textvars = {}, {}, {}
    for _m in re.finditer(r"(?m)^\s*\$(\w+)\s*=\s*@\((.*?)\)\s*$",
                          _text, re.S):
        _vals = [_ps_value(a, _env) for a in _ps_args(_m.group(2))]
        if _vals and all(v is not None for v in _vals):
            _arrays[_m.group(1)] = _vals
    for _ln in _lines:
        _m = re.match(r"\s*\$(\w+)\s*=\s*(.+)$", _ln)
        if not _m:
            continue
        _name, _rhs = _m.group(1), _m.group(2).strip()
        _jm = re.match(r"Join-Path\s+\$root\s+(.+)$", _rhs)
        if _jm:
            _a = _ps_args(_jm.group(1))
            _v = _ps_value(_a[0], _env) if _a else None
            if _v is not None:
                _env[_name] = _v
            continue
        _cm = re.match(r"(?:Get-Content\b.*?(?:-LiteralPath\s+)?|"
                       r"Read-Repo(?:File)?\s+)(\$\w+(?:\.\w+)?|'.+?')",
                       _rhs)
        if _cm:
            _src = _cm.group(1)
            if _src.startswith("'"):
                _textvars[_name] = _ps_value(_ps_args(_src)[0], _env)
            elif "." in _src:
                _hm = re.search(r"(?m)^\s*%s\s*=\s*Join-Path\s+\$root\s+(.+)$"
                                % re.escape(_src.split(".")[1]), _text)
                if _hm:
                    _a = _ps_args(_hm.group(1).strip())
                    _textvars[_name] = _ps_value(_a[0], _env) if _a else None
            else:
                _textvars[_name] = _env.get(_src[1:])
            continue
        _a = _ps_args(_rhs)
        if len(_a) == 1:
            _v = _ps_value(_a[0], _env)
            if _v is not None:
                _env[_name] = _v
    # foreach loops (single or multi-line array, or array variable).
    _loops = []
    for _idx, _ln in enumerate(_lines):
        _m = re.search(r"foreach\s*\(\s*\$(\w+)\s+in\s+(.+)$", _ln)
        if not _m:
            continue
        _var, _rest = _m.group(1), _m.group(2).strip()
        _vals = None
        if _rest.startswith("@("):
            _blob, _end = _rest, _idx
            while _blob.count("(") > _blob.count(")") \
                    and _end + 1 < len(_lines):
                _end += 1
                _blob += "\n" + _lines[_end]
            _inner = _blob[2:_blob.rindex(")")]
            _vals = [_ps_value(a, _env) for a in _ps_args(_inner)]
            _vals = [v for v in _vals if v is not None] or None
        elif re.fullmatch(r"\$(\w+)\)\s*\{?", _rest):
            _vals = _arrays.get(re.fullmatch(r"\$(\w+)\)\s*\{?",
                                             _rest).group(1))
        if _vals is None:
            continue
        _depth, _end, _opened = 0, _idx, False
        while _end < len(_lines):
            _depth += _lines[_end].count("{") - _lines[_end].count("}")
            _opened = _opened or "{" in _lines[_end]
            if _opened and _depth <= 0:
                break
            _end += 1
        # One-line loop body on the foreach line itself.
        _loops.append((_idx, max(_end, _idx), _var, _vals))

    def _envs_at(idx):
        envs = [dict(_env)]
        for (s, e, var, vals) in _loops:
            if s <= idx <= e:
                envs = [dict(en, **{var: v}) for en in envs for v in vals]
        return envs

    for _idx, _ln in enumerate(_lines):
        if _ln.lstrip().startswith("#"):
            continue
        # Helper calls: Need/Require/Forbid/Require-Contains/...
        # Also after a one-line loop opener: foreach (...) { Require ... }
        # (adaptive-provider gate, v0.2 CI: the stale
        # 'category=rate_limit_or_quota' needle hid behind `)) {` and
        # was never simulated, so it failed only on Windows).
        _m = re.match(r"\s*([\w-]+)\s+(.+)$", _ln)
        if not (_m and _m.group(1) in _sem):
            _m = re.search(r"\{\s*([\w-]+)\s+(.+)$", _ln)
        if _m and _m.group(1) in _sem \
                and not _ln.lstrip().startswith("function"):
            _pol, _mode = _sem[_m.group(1)]
            _args = _ps_args(_m.group(2))
            if len(_args) < 2:
                _sim_unres.append("%s:%d %s args<2"
                                  % (_gate.name, _idx + 1, _m.group(1)))
                continue
            for _en in _envs_at(_idx):
                _rel = _ps_value(_args[0], _en)
                if _rel is None and _args[0][0] == "var":
                    _rel = _textvars.get(_args[0][1])  # Require-Text
                _simulate(_gate.name, _idx + 1, _m.group(1), _rel,
                          _ps_value(_args[1], _en), _pol, _mode)
            continue
        # Inline checks: $textvar.IndexOf('lit', Ordinal[IgnoreCase])
        # -lt 0 (require) / -ge 0 (forbid); (Read-Repo $x).IndexOf(..)
        # ordering probes require presence; $textvar -match 'pat'
        # forbids, -notmatch requires; [Regex]::Escape($loopvar) is a
        # literal forbid of each loop value.
        for _im in re.finditer(
                r"\$(\w+)\.IndexOf\((\$?\w+|'[^']*(?:''[^']*)*'|"
                r"\"[^\"]*\")\s*(?:,\s*\[StringComparison\]::(\w+))?\)"
                r"\s*(-lt 0|-ge 0)?", _ln):
            _rel = _textvars.get(_im.group(1))
            if _rel is None:
                continue
            _mode = "icase" if _im.group(3) == "OrdinalIgnoreCase" \
                else "ordinal"
            _pol = "forbid" if _im.group(4) == "-ge 0" else "require"
            for _en in _envs_at(_idx):
                _a = _ps_args(_im.group(2))
                _simulate(_gate.name, _idx + 1, "inline-IndexOf", _rel,
                          _ps_value(_a[0], _en) if _a else None,
                          _pol, _mode)
        for _im in re.finditer(
                r"\(Read-Repo(?:File)?\s+\$(\w+)\)\.IndexOf\("
                r"('[^']*(?:''[^']*)*')", _ln):
            _a = _ps_args(_im.group(2))
            _simulate(_gate.name, _idx + 1, "inline-ReadRepo-IndexOf",
                      _env.get(_im.group(1)),
                      _ps_value(_a[0], _env) if _a else None,
                      "require", "ordinal")
        for _im in re.finditer(
                r"\$(\w+)\s+-(not)?match\s+"
                r"(\[Regex\]::Escape\(\$(\w+)\)|'[^']*(?:''[^']*)*')",
                _ln):
            if _im.group(1) == "wfText":
                continue  # workflow-wide check simulated separately below
            _rel = _textvars.get(_im.group(1))
            _pol = "require" if _im.group(2) else "forbid"
            if _im.group(4):
                for _en in _envs_at(_idx):
                    _simulate(_gate.name, _idx + 1, "inline-match-escape",
                              _rel, _en.get(_im.group(4)), _pol, "ordinal")
            else:
                _a = _ps_args(_im.group(3))
                _simulate(_gate.name, _idx + 1, "inline-match", _rel,
                          _ps_value(_a[0], _env) if _a else None,
                          _pol, "regex")
        # Workflow-wide auto-issue forbid: $wfText over every workflow.
        if "$wfText -match" in _ln:
            for _pm in re.finditer(r"-match\s+('[^']*')", _ln):
                _a = _ps_args(_pm.group(1))
                _pat = _ps_value(_a[0], _env) if _a else None
                for _wf in sorted((ROOT / ".github/workflows").glob("*.yml")):
                    _simulate(_gate.name, _idx + 1, "workflow-match",
                              ".github/workflows/" + _wf.name, _pat,
                              "forbid", "regex")

check(_sim_total >= 600,
      "contract needles: %d simulated across build/*contract*.ps1"
      % _sim_total)
# The playbook states the simulated-needle count; it drifted once
# (1,036 claimed vs 1,068 simulated) with no gate watching it.
_playbook = (ROOT / "docs/ENGINEERING-PLAYBOOK.md").read_text(
    encoding="utf-8")
_needle_claims = [int(m.replace(",", "")) for m in re.findall(
    r"([0-9],[0-9]{3}) (?:contract )?needles", _playbook)]
check(_needle_claims == [_sim_total, _sim_total],
      "contract needles: playbook claims %s, simulated %d"
      % (_needle_claims, _sim_total))
check(not _sim_fail,
      "contract needles: every needle matches its target literally %s"
      % _sim_fail[:8])
check(not _sim_unres,
      "contract needles: none unresolved by the simulator %s"
      % _sim_unres[:8])


# --- shipped-UI cross-check: harness vs XAML/localization, dead code ---
# Repeated-error class (switch dialog, still-waiting, Settings buttons,
# PR220 harness): the shipped UI/behaviour changed, but a copy of the
# old assertion survived in the Windows-only harness, in docs, or as a
# dead code path -- invisible on Linux until Windows CI or Ali's Excel.
# Contract needles above only cover build/*contract*.ps1. This section
# cross-checks the embedded harness against the shipped XAML and
# localization, forbids the removed switch/failover identifiers
# repo-wide in src, fails on dead public Core methods (the old paths
# that kept being re-wired), orphan localization keys, and stale
# shipped-UI phrases in current docs. Historical dated audits
# (OLD-VS-NEW*, ISSUES-TRIAGE*) and OMNIX-MASTER-SPEC are records, not
# current docs, and are exempt from the phrase check.
import collections as _collections
import os as _os


def _walk(base, suffixes):
    for _dp, _dn, _fn in _os.walk(ROOT / base):
        _dn[:] = [d for d in _dn if d not in ("obj", "bin", ".git")]
        for _f in sorted(_fn):
            _p = pathlib.Path(_dp) / _f
            if _p.suffix in suffixes:
                yield _p


def _read(_p):
    return _p.read_text(encoding="utf-8-sig", errors="replace")


_src_cs = {str(_p.relative_to(ROOT)): _read(_p)
           for _p in _walk("src", {".cs"})}
_src_all = "\n".join(_src_cs.values())
_xaml_names = {}
import xml.etree.ElementTree as _ET
for _p in _walk("src", {".xaml"}):
    try:
        _root = _ET.parse(_p).getroot()
    except Exception:
        continue
    for _el in _root.iter():
        _tag = _el.tag.split("}")[-1].split(":")[-1]
        for _k, _v in _el.attrib.items():
            if _k.split("}")[-1].split(":")[-1] == "Name" and _v:
                _xaml_names.setdefault(_v, set()).add(_tag)
_code_names = set(re.findall(r'\bName\s*=\s*"([^"]+)"', _src_all))
_en_values = set(re.findall(
    r'x:Key="[^"]+">([^<]*)<',
    _read(ROOT / "src/OMNIX.Core/Localization/Strings-en.xml")))
_en_keys = set(re.findall(
    r'x:Key="([^"]+)"',
    _read(ROOT / "src/OMNIX.Core/Localization/Strings-en.xml")))

# FindName: dereferenced names must exist in shipped XAML (or be
# code-created); ==null absence guards must stay absent. A cast in
# front of FindName must match the XAML element type (PR220:
# ApiKeyEyeButton is a ToggleButton, cast to Button threw on Windows).
_BASES = {
    "ToggleButton": {"ButtonBase", "ContentControl", "Control"},
    "CheckBox": {"ToggleButton", "ButtonBase", "ContentControl", "Control"},
    "RadioButton": {"ToggleButton", "ButtonBase", "ContentControl",
                    "Control"},
    "Button": {"ButtonBase", "ContentControl", "Control"},
    "TextBox": {"TextBoxBase", "Control"},
    "PasswordBox": {"Control"},
    "ComboBox": {"Selector", "ItemsControl", "Control"},
    "ListBox": {"Selector", "ItemsControl", "Control"},
    "Slider": {"RangeBase", "Control"},
    "Grid": {"Panel"}, "StackPanel": {"Panel"}, "DockPanel": {"Panel"},
    "WrapPanel": {"Panel"}, "Border": {"Decorator"},
    "ScrollViewer": {"ContentControl", "Control"},
    "ContentControl": {"Control"}, "UserControl": {"ContentControl",
                                                  "Control"},
}
_GENERIC_BASES = {"FrameworkElement", "UIElement", "DependencyObject"}
_findname_bad, _findname_total = [], 0
for _m in re.finditer(r'FindName\("([^"]+)"\)(\s*==\s*null)?', harness):
    _findname_total += 1
    _name, _absence = _m.group(1), bool(_m.group(2))
    _exists = _name in _xaml_names or _name in _code_names
    if _absence and _exists:
        _findname_bad.append("%s: absence guard but shipped" % _name)
    if not _absence and not _exists:
        _findname_bad.append("%s: dereferenced but not in XAML" % _name)
for _m in re.finditer(r'\(([\w.]+)\)\s*\w+\.FindName\("([^"]+)"\)',
                      harness):
    _cast = _m.group(1).split(".")[-1]
    _types = _xaml_names.get(_m.group(2), set())
    if _types and _cast not in _types and _cast not in _GENERIC_BASES \
            and not any(_cast in _BASES.get(_t, set()) for _t in _types):
        _findname_bad.append("(%s)FindName(%s) but XAML is %s"
                             % (_cast, _m.group(2), sorted(_types)))
check(_findname_total >= 40 and not _findname_bad,
      "harness FindName vs shipped XAML: %d sites, existence/absence/"
      "cast-type exact %s" % (_findname_total, _findname_bad[:8]))

# Reflection: names the harness resolves must exist in src; ==null
# absence guards (ConfirmFailover/SuggestFailover) must stay absent.
_refl_bad = []
for _m in re.finditer(
        r'Get(?:Method|Field|Property|Event)\("([^"]+)"[^)]*\)'
        r'(\s*==\s*null)?', harness):
    _defined = re.search(r'\b%s\b' % re.escape(_m.group(1)),
                         _src_all) is not None
    if bool(_m.group(2)) == _defined:
        _refl_bad.append(_m.group(1))
check(not _refl_bad,
      "harness reflection vs src: resolved names exist, absence "
      "guards stay absent %s" % _refl_bad[:8])

# UI text literals: a TextBlock/Button/... obtained via FindName and
# asserted == "literal" must match shipped English localization (or a
# literal XAML content), so a renamed Settings/activity label fails
# here, not on Windows. Fixture controls (model combo, row buttons)
# are not label types obtained this way and stay exempt.
_ui_vars = {}
for _m in re.finditer(
        r'\bvar\s+(\w+)\s*=\s*\((\w+)\)\w+\.FindName\("([^"]+)"\)',
        harness):
    if _m.group(2) in ("TextBlock", "Button", "ToggleButton",
                       "RadioButton", "CheckBox", "Label"):
        _ui_vars[_m.group(1)] = _m.group(3)
_ui_bad = []
for _var in _ui_vars:
    for _m in re.finditer(
            r'\b%s\.(?:Text|Content|Header)\s*==\s*"([^"]+)"' % _var,
            harness):
        if _m.group(1) not in _en_values:
            _ui_bad.append("%s==%r" % (_var, _m.group(1)))
check(not _ui_bad,
      "harness UI label literals match shipped localization %s"
      % _ui_bad[:8])

# Removed switch/failover paths must not return anywhere in src
# (contract gates only forbid them in three named files).
_switch_bad = [n for n in ("SuggestAlternative", "SuggestFailover",
                           "ConfirmFailover", "QueueFailoverOffer",
                           "GetFirstAvailableLocal",
                           "EnsureAllowedForLocal")
               if re.search(r'\b%s\b' % n, _src_all)]
check(not _switch_bad,
      "no switch/failover dialog path in src %s" % _switch_bad)

# Dead public Core methods: a public method referenced nowhere in
# src/tests/harness is an old path waiting to be re-wired (the
# failover/local-ranking and legacy-shorthand remnants). Interface
# implementations and XAML/ribbon handlers count via their other
# mention; overrides of framework members are allowlisted.
_corpus = {}
for _base, _suf in (("src", {".cs", ".xaml", ".xml"}),
                    ("tests", {".cs"}), ("build", {".ps1"}),
                    ("tools", {".ps1"})):
    for _p in _walk(_base, _suf):
        _corpus[str(_p.relative_to(ROOT))] = _read(_p)
_counts = _collections.Counter(
    re.findall(r'\b[A-Za-z_]\w*\b', "\n".join(_corpus.values())))
_dead = []
for _path, _text in _corpus.items():
    if not _path.startswith("src/OMNIX.Core") \
            or not _path.endswith(".cs"):
        continue
    for _m in re.finditer(
            r'^\s*public\s+(?:static\s+|sealed\s+|abstract\s+|'
            r'virtual\s+|override\s+|async\s+)*[\w\x3c\x3e\[\],.? ]+?'
            r'\s(\w+)\s*\(', _text, re.M):
        # ConvertBack: IValueConverter member WPF invokes
        # through the interface; no textual call site exists.
        if _m.group(1) in ("ToString", "Equals", "GetHashCode",
                           "Dispose", "CompareTo", "ConvertBack"):
            continue
        if _counts[_m.group(1)] <= 1:
            _dead.append("%s:%s" % (_path, _m.group(1)))
check(not _dead,
      "no dead public Core methods (old paths removed, not left "
      "re-wirable) %s" % _dead[:8])

# Localization: no orphan keys (dead UI text for removed controls),
# and every key src references exists in the English table.
# ActivityLabels BuiltIn fa/en switch keys are defined in
# code by design (no XML entry); counting them undefined
# kept this gate red at base.
_builtin_keys = set(re.findall(
    r'case "((?:S|Err)\.[\w.]+)":',
    next((v for k, v in _src_cs.items()
          if k.replace("\\", "/").endswith(
              "Localization/ActivityLabels.cs")), "")))
_ref_corpus = "\n".join(_corpus.values())
_orphans = sorted(k for k in _en_keys if k not in _ref_corpus)
_undefined = sorted(
    k for k in set(re.findall(r'"((?:S|Err)\.[\w.]+)"',
                              _src_all + "\n".join(
                                  _read(_p) for _p in
                                  _walk("src", {".xaml"}))))
    if k not in _en_keys and k not in _builtin_keys
    and not k.endswith("."))
check(not _orphans and not _undefined,
      "localization keys exact: no orphans %s, none undefined %s"
      % (_orphans[:8], _undefined[:8]))

# Current docs must describe the shipped UI, not the removed one.
_STALE_DOC_PHRASES = ("Test Connection", "Load Models", "docs button",
                      "About tab", "composer speed button",
                      "Still waiting for the provider", "S.Speed.",
                      "Chunker", "SuggestFailover", "working models only")
_stale_docs = []
for _p in [ROOT / "README.md"] + sorted((ROOT / "docs").glob("*.md")):
    if _p.name.startswith(("OLD-VS-NEW", "ISSUES-TRIAGE")):
        continue
    _text = _read(_p)
    for _phrase in _STALE_DOC_PHRASES:
        if _phrase.lower() in _text.lower():
            _stale_docs.append("%s: %s" % (_p.name, _phrase))
check(not _stale_docs,
      "current docs match shipped UI (no stale labels/controls) %s"
      % _stale_docs[:8])


# --- C# semantic preflight: duplicate locals + null-to-value-type ---
# v0.2 exact-head CI: CS0128 duplicate 'catalogError'
# (HuggingFaceAdapter), CS0136 switch-case 'effectiveRetryAfter'
# (ProviderContracts), CS1503 null->long (ChatView RecordStructured
# arg 7). All three files are outside the Linux test compile (59 of
# 150 Core files: adapters/gateway/UI/Office COM), and Roslyn
# stub-compile skips body binding when WPF/Office types are missing,
# so only Windows CI saw them. This static pass covers the class:
# scope-tracked duplicate local declarations (incl. switch-case
# locals, which share the switch scope) and null literals passed to
# non-nullable value-type parameters of repo-declared methods.
import bisect as _bisect
_CS_STRIP = re.compile(
    r'//[^\n]*|/\*.*?\*/|@?"(?:[^"\\]|\\.|"")*"'
    r'|\$?"(?:[^"\\]|\\.)*"|\'(?:[^\'\\]|\\.)*\'', re.S)
_CS_DECL = re.compile(
    r'(?:^|[;{}():])\s*(?:const\s+)?(var|int\?|long\?|bool\?|double\?|float\?'
    r'|decimal\?|string|int|long|bool|double|float|decimal|byte|short'
    r'|uint|ulong|char|object|dynamic'
    r'|[A-Z][\w]*(?:\.[A-Z][\w]*)*(?:\x3c[\w\x3c\x3e\[\],.? ]{0,80}\x3e)?'
    r'(?:\[\])?\??)\s+([a-z_][\w]*)\s*(?==|;|,|\)|\bin\b)')
_CS_KEYWORDS = {
    'return', 'if', 'else', 'while', 'for', 'foreach', 'switch',
    'case', 'catch', 'using', 'lock', 'new', 'throw', 'await', 'in',
    'out', 'ref', 'is', 'as', 'typeof', 'sizeof', 'nameof', 'checked',
    'unchecked', 'fixed', 'get', 'set', 'add', 'remove', 'where',
    'select', 'from', 'join', 'group', 'orderby', 'let', 'into', 'on',
    'equals', 'by', 'yield', 'base', 'this', 'null', 'true', 'false',
    'void', 'class', 'struct', 'interface', 'enum', 'namespace',
    'public', 'private', 'protected', 'internal', 'static', 'sealed',
    'abstract', 'virtual', 'override', 'readonly', 'const', 'event',
    'delegate', 'operator', 'implicit', 'explicit', 'extern', 'unsafe',
    'volatile', 'params', 'global', 'partial', 'async', 'when', 'do',
    'break', 'continue', 'goto', 'default', 'try', 'finally',
    'stackalloc', 'record', 'init'}
_CS_VALUE = {'long', 'int', 'bool', 'double', 'float', 'decimal',
             'byte', 'sbyte', 'short', 'ushort', 'uint', 'ulong',
             'char', 'DateTime', 'TimeSpan', 'Guid', 'DateTimeOffset',
             'CancellationToken', 'IntPtr', 'UIntPtr'}
_cs_files = []
for _base in ("src", "tests"):
    for _p in sorted((ROOT / _base).rglob("*.cs")):
        _raw = _p.read_text(encoding="utf-8-sig", errors="replace")
        # Comments blank out; literals become a placeholder token so
        # a trailing string/char argument still counts as an argument
        # (blanking it dropped the last arg, shifting null checks
        # onto the wrong parameter: ProviderPinPolicy.Decide).
        # Blank via one C-level regex pass per match, not a
        # per-character Python join: the corpus is ~750 files /
        # tens of MB (BugMonitor alone 15k lines) and the join
        # cost seconds of pure Python per run. Newlines survive
        # so line numbers stay exact.
        _cs_files.append((str(_p.relative_to(ROOT)),
                          _CS_STRIP.sub(
                              lambda m: re.sub(
                                  r"[^\n]",
                                  " " if m.group().startswith("/")
                                  else "0", m.group()), _raw)))


def _cs_dup_locals(_path, _s):
    _nl = [m.start() for m in re.finditer("\n", _s)]
    _line = lambda pos: _bisect.bisect_left(_nl, pos) + 1
    _findings, _stack, _pending, _paren, _awaiting = \
        [], [({}, "root")], [], 0, False
    _events = [(m.start(), 0, m.group())
               for m in re.finditer(r"[{}();]", _s)]
    _events += [(m.start(1), 1, m) for m in _CS_DECL.finditer(_s)]
    _events.sort(key=lambda e: (e[0], e[1]))
    for _pos, _kind, _obj in _events:
        if _kind == 0:
            if _obj == "(":
                _paren += 1
            elif _obj == ")":
                _paren -= 1
                if _paren == 0 and _pending:
                    _awaiting = True
            elif _obj == "{":
                _seg = re.split(r"[;{}]", _s[max(0, _pos - 250):_pos])[-1]
                if re.search(r"\b(namespace|class|struct|interface|enum)\b",
                             _seg) and "(" not in _seg:
                    _stack.append(({}, "type"))
                else:
                    _scope = {}
                    for _n, _l in _pending:
                        _scope[_n] = _l
                    _pending, _awaiting = [], False
                    _stack.append((_scope, "block"))
            elif _obj == ";":
                # Header decls (foreach/for/using) whose body is a
                # single statement expire at its semicolon instead of
                # polluting the next unrelated block.
                if _awaiting and _paren == 0:
                    _pending, _awaiting = [], False
            else:
                if len(_stack) > 1:
                    _stack.pop()
                _pending, _awaiting = [], False
            continue
        _typ, _name = _obj.group(1), _obj.group(2)
        if _name in _CS_KEYWORDS or _typ in _CS_KEYWORDS:
            continue
        if _paren > 0:
            # Only the last token before the declaration matters
            # (out/ref/is/as, or '(' / ','). Slicing _s[:pos]
            # copied the whole file prefix per declaration --
            # quadratic on the 7k-15k-line files and the single
            # hottest line of this gate. A 64-char window holds
            # the token plus any realistic spacing; if the window
            # is all whitespace (pathological spacing), fall back
            # to the full prefix so semantics never change.
            _w0 = max(0, _obj.start(1) - 64)
            _win = _s[_w0:_obj.start(1)]
            # Cut mid-token must not invent a \b before
            # out/ref/is/as: sentinel word char restores it.
            if _w0 > 0 and _win and \
                    (_s[_w0 - 1].isalnum() or _s[_w0 - 1] == "_") \
                    and (_win[0].isalnum() or _win[0] == "_"):
                _win = "x" + _win
            _pre = _win.rstrip()
            if not _pre and _obj.start(1) > 64:
                _pre = _s[:_obj.start(1)].rstrip()
            if re.search(r"\b(out|ref|is|as)\s*$", _pre):
                continue
            if _pre.endswith("(") or _pre.endswith(","):
                _pending.append((_name, _line(_obj.start(2))))
            continue
        if _stack[-1][1] != "block":
            continue
        for _scope, _k in reversed(_stack):
            if _k == "type":
                break
            if _name in _scope:
                _findings.append(
                    "%s:%d duplicate local %r (first line %d)"
                    % (_path, _line(_obj.start(2)), _name, _scope[_name]))
                break
        _stack[-1][0][_name] = _line(_obj.start(2))
    return _findings


_cs_dups = []
for _path, _s in _cs_files:
    _cs_dups += _cs_dup_locals(_path, _s)
check(not _cs_dups,
      "cs semantic: no duplicate locals (CS0128/CS0136 class) %s"
      % _cs_dups[:8])

for _path, _s in _cs_files:
    for _m in re.finditer(r"\b(?:enum|struct)\s+([A-Z]\w*)", _s):
        _CS_VALUE.add(_m.group(1))


def _cs_split_top(_s):
    # List-append + join, not per-char string concat (quadratic
    # on long parameter lists in the big files).
    _parts, _depth, _cur = [], 0, []
    for _c in _s:
        if _c in "([<{":
            _depth += 1
        elif _c in ")]>}":
            _depth -= 1
        if _c == "," and _depth == 0:
            _parts.append("".join(_cur))
            _cur = []
        else:
            _cur.append(_c)
    _tail = "".join(_cur)
    if _tail.strip():
        _parts.append(_tail)
    return [a.strip() for a in _parts]


_cs_sigs = {}
# Possessive whitespace run: (?:kw|\s)+ backtracked through every
# whitespace run in 19 MB of stripped C# and cost ~80 s of this
# gate (the gates job's 20-minute budget). \s++ cannot give
# whitespace back, which is safe here -- the following type/name
# never needs to re-consume it -- and yields the identical
# signature set (verified: 5,291 names / 23,960 sigs, dict-equal).
# Possessive quantifiers need Python 3.11+; fall back to the
# original pattern on older interpreters rather than crash.
try:
    _CS_SIG = re.compile(
        r"(?:public|private|protected|internal|static|sealed|virtual"
        r"|override|abstract|async|extern|partial|new|\s++)++"
        r"(?:[\w\x3c\x3e\[\],.?]+\s+)?([A-Z]\w*)\s*\(([^()]*)\)"
        r"\s*(?::\s*(?:base|this)\s*\([^()]*\))?"
        r"\s*(?:where[^{;]*)?[{;]")
except re.error:
    _CS_SIG = re.compile(
        r"(?:public|private|protected|internal|static|sealed|virtual"
        r"|override|abstract|async|extern|partial|new|\s)+"
        r"(?:[\w\x3c\x3e\[\],.?]+\s+)?([A-Z]\w*)\s*\(([^()]*)\)"
        r"\s*(?::\s*(?:base|this)\s*\([^()]*\))?"
        r"\s*(?:where[^{;]*)?[{;]")
for _path, _s in _cs_files:
    for _m in _CS_SIG.finditer(_s):
        _plist = []
        if _m.group(2).strip():
            for _p in _cs_split_top(_m.group(2)):
                _mm = re.match(
                    r"\s*(params\s+)?(?:ref\s+|out\s+|in\s+|this\s+)*"
                    r"([\w\x3c\x3e\[\].?, ]+?)\s+(\w+)(\s*=.*)?$", _p)
                _plist.append((_mm.group(2).strip(), _mm.group(3),
                               bool(_mm.group(1)), bool(_mm.group(4)))
                              if _mm else ("?", "?", False, False))
        if all(_t != "?" for _t, _n, _pa, _op in _plist):
            _cs_sigs.setdefault(_m.group(1), []).append(_plist)


def _cs_split_args(_s):
    _args, _depth, _cur = [], 0, []
    for _c in _s:
        if _c in "([{<":
            _depth += 1
        elif _c in ")]}>":
            _depth -= 1
        if _c == "," and _depth == 0:
            _args.append("".join(_cur))
            _cur = []
        else:
            _cur.append(_c)
    _tail = "".join(_cur)
    if _tail.strip():
        _args.append(_tail)
    return [a.strip() for a in _args]


_cs_nullval = []
for _path, _s in _cs_files:
    _nl = [m.start() for m in re.finditer("\n", _s)]
    # One stack pass maps every '(' to its matching ')'. The
    # per-call forward scan re-walked nested calls char by char
    # in Python -- quadratic on the 7k-15k-line files, where
    # most calls contain no null at all. find() then rejects
    # null-free argument lists without slicing them out.
    _close_of, _stack = {}, []
    for _pm in re.finditer(r"[()]", _s):
        if _pm.group() == "(":
            _stack.append(_pm.start())
        elif _stack:
            _close_of[_stack.pop()] = _pm.start()
    for _m in re.finditer(r"\b([A-Z]\w*)\s*\(", _s):
        _name = _m.group(1)
        if _name not in _cs_sigs:
            continue
        _close = _close_of.get(_m.end() - 1)
        if _close is None:
            continue
        _null_at = _s.find("null", _m.end(), _close)
        if _null_at < 0:
            continue
        _argstr = _s[_m.end():_close]
        _args = _cs_split_args(_argstr)
        for _idx, _a in enumerate(_args):
            _named = re.fullmatch(r"(\w+)\s*:\s*null", _a)
            if _a != "null" and not _named:
                continue
            _cands = [pl for pl in _cs_sigs[_name]
                      if len(pl) == len(_args)
                      or (len(pl) > len(_args)
                          and all(_op for _t, _n, _pa, _op
                                  in pl[len(_args):]))
                      or (pl and pl[-1][2] and len(pl) - 1 <= len(_args))]
            if _named:
                _hits = [pl for pl in _cands
                         if any(_n == _named.group(1) and _t in _CS_VALUE
                                for _t, _n, _pa, _op in pl)]
                _miss = [pl for pl in _cands
                         if any(_n == _named.group(1) and _t not in _CS_VALUE
                                for _t, _n, _pa, _op in pl)]
                if _hits and not _miss:
                    _cs_nullval.append(
                        "%s:%d null -> value-type named arg %s of %s"
                        % (_path, _bisect.bisect_left(_nl, _m.start()) + 1,
                           _named.group(1), _name))
                continue
            if _cands and all(_idx < len(pl) and not pl[_idx][2]
                              and pl[_idx][0] in _CS_VALUE
                              for pl in _cands):
                _cs_nullval.append(
                    "%s:%d null -> %s arg %d of %s(%d args)"
                    % (_path, _bisect.bisect_left(_nl, _m.start()) + 1,
                       _cands[0][_idx][0], _idx + 1, _name, len(_args)))
check(not _cs_nullval,
      "cs semantic: no null to value-type parameter (CS1503 class) %s"
      % _cs_nullval[:8])

print()
if failures:
    print("HARNESS PREFLIGHT FAILED: %d check(s)" % len(failures))
    sys.exit(1)
print("HARNESS PREFLIGHT PASS: %d phases, worst-case sum %d ms, "
      "global watchdog cap 900000 ms < outer kill 910000 ms"
      % (len(named), worst))
