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
Set-StrictMode before any gate runs ($StoreName, e676f89). Every
contract-gate needle in build/*contract*.ps1 is also simulated
literally against its target file (stale 'CurrentUser' needle,
3c7d1d4), so a needle orphaned by a rewrite fails here, not in CI.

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
        _m = re.match(r"\s*([\w-]+)\s+(.+)$", _ln)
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
check(not _sim_fail,
      "contract needles: every needle matches its target literally %s"
      % _sim_fail[:8])
check(not _sim_unres,
      "contract needles: none unresolved by the simulator %s"
      % _sim_unres[:8])

print()
if failures:
    print("HARNESS PREFLIGHT FAILED: %d check(s)" % len(failures))
    sys.exit(1)
print("HARNESS PREFLIGHT PASS: %d phases, worst-case sum %d ms, "
      "global watchdog cap 235000 ms < outer kill 240000 ms"
      % (len(named), worst))
