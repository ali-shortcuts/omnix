#!/usr/bin/env python3
"""Local preflight for installer/installer.iss (+ runtime-policy.iss).

Why this exists: PR209 CI failed on installer.iss one line at a time
(ISPP define quoting, "comma expected" lines 175/187, FileSize vs
FileSize64 type mismatch line 223), each failure costing a full
Windows CI cycle because nothing locally simulated what ISCC does.
This gate simulates the two ISCC stages that produced those failures:

1. ISPP preprocessing: command-line /D defines are RAW strings (a
   quoted value keeps its quote characters), #define/#ifndef/#ifdef,
   StringChange normalization into the *Text forms, {#...} emission,
   #include of runtime-policy.iss. Expanded for Lite/Offline x
   release 0.4 / smoke 0.4-smoke, plus the quoted-caller regression
   and the no-defines default, and the expanded [Setup]/[Code] lines
   are checked for stray quotes and exact expected values.

2. Pascal Script compile shape: every support-function and user
   function call is checked against its Inno Setup 6.7.1 signature
   (argument count; var parameters must be plain variables of the
   EXACT declared type -- Integer/Int64/Cardinal/String/
   TArrayOfString/AnsiString/Boolean/TWindowsVersion), string
   concatenation operands must not be numeric/Boolean variables
   (IntToStr/B2S required), IntToStr/StrToIntDef argument types,
   begin/end/try balance, brace-comment nesting (a {constant} inside
   a { } comment ends it early), line-initial '#' (ISPP directive),
   non-ASCII [Code] string literals (SaveStringToFile is AnsiString),
   unknown (typo'd) support functions, use-before-declaration
   (Pascal Script has no forward declarations here), and Delphi
   constructs ROPS never had (raise/Exception.Create aborted ISCC
   at installer.iss:4909; Assigned/FreeAndNil/inherited/overload/
   goto/classes/units/with/Abort/Exit(value)/for..in/on..do/...),
   with negative + positive controls run on every invocation.

3. Prefixed Inno constants and CustomMessages: {code:Fn} must name a
   declared function Fn(Param: String): String, {%ENV} must be on
   the environment allowlist (a typo'd name expands to empty, the
   round-12 {userprofile} failure one syntax over), {reg:...} must
   have a sane hive\\subkey,value shape, {cm:Name,args} and every
   CustomMessage('Name') / FmtMessage(CustomMessage('Name'), [...])
   use must exist and pass exactly as many arguments as the message
   has %1..%n placeholders (a bare CustomMessage of a placeholder
   message would print %1 literally), unknown {prefix:...} forms
   fail closed, and a defined-but-unused CustomMessage fails unless
   it is on the reasoned allowlist below.

4. English only (Ali, v0.3): no Persian/Arabic script anywhere in
   installer.iss or runtime-policy.iss (messages, comments, code),
   the only [Languages] entry is english/compiler:Default.isl, and
   every [CustomMessages] entry carries the english. prefix. The
   in-app pane UI stays fa/en; only the installer lost Persian.

What this can NOT prove (only ISCC on Windows can): the real ISPP/
Pascal Script compiler accepting every construct, [Setup]/[Files]
directive validity, payload/icon/language file presence, compression,
signing, and any runtime behaviour. It exists so the next ISCC run
is a confirmation, not a discovery mechanism.

Usage: python3 build/check-installer-iss.py [repo-root]
"""
import pathlib
import re
import sys

ROOT = pathlib.Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else \
    pathlib.Path(__file__).resolve().parent.parent
INSTALLER = ROOT / "installer" / "installer.iss"
RUNTIME = ROOT / "installer" / "runtime-policy.iss"

FAILURES = []


def fail(msg):
    FAILURES.append(msg)


# ---------------------------------------------------------------- ISPP sim

class IsppError(Exception):
    pass


def eval_ispp_expr(expr, defines):
    """Evaluate the small ISPP expression subset installer.iss uses:
    string literals ('..' with '' escape, ".."), identifiers,
    StringChange(a, b, c), and '+' concatenation."""
    pos = 0
    n = len(expr)

    def skip():
        nonlocal pos
        while pos < n and expr[pos] in " \t":
            pos += 1

    def parse():
        nonlocal pos
        skip()
        if pos >= n:
            raise IsppError("empty ISPP expression in %r" % expr)
        ch = expr[pos]
        if ch in "'\"":
            quote = ch
            pos += 1
            out = []
            while pos < n:
                if expr[pos] == quote:
                    if quote == "'" and pos + 1 < n and expr[pos + 1] == "'":
                        out.append("'")
                        pos += 2
                        continue
                    pos += 1
                    return "".join(out)
                out.append(expr[pos])
                pos += 1
            raise IsppError("unterminated ISPP string in %r" % expr)
        m = re.match(r"[A-Za-z_][A-Za-z0-9_]*", expr[pos:])
        if not m:
            raise IsppError("unexpected ISPP token at %r" % expr[pos:])
        name = m.group(0)
        pos += len(name)
        skip()
        if pos < n and expr[pos] == "(":
            if name != "StringChange":
                raise IsppError("unsupported ISPP function %s" % name)
            pos += 1
            args = []
            for i in range(3):
                args.append(parse())
                skip()
                want = "," if i < 2 else ")"
                if pos >= n or expr[pos] != want:
                    raise IsppError("StringChange: expected %r in %r" % (want, expr))
                pos += 1
            return args[0].replace(args[1], args[2]) if args[1] else args[0]
        if name not in defines or defines[name] is None:
            raise IsppError("ISPP identifier %s is not a string define" % name)
        return defines[name]

    value = parse()
    while True:
        skip()
        if pos < n and expr[pos] == "+":
            pos += 1
            value += parse()
        else:
            break
    skip()
    if pos != n:
        raise IsppError("trailing ISPP text %r in %r" % (expr[pos:], expr))
    return value


KNOWN_DIRECTIVES = {"define", "ifndef", "ifdef", "else", "endif",
                    "include", "if", "error", "undef"}


def expand(cli_defines, label):
    """Expand installer.iss under cli_defines {name: raw-string-or-None}.
    Returns list of (source_label, lineno, text) for emitted lines."""
    defines = dict(cli_defines)
    out = []
    # stack frames: [parent_active, branch_taken, active]
    stack = []

    def active():
        return all(frame[2] for frame in stack)

    def process(path, depth=0):
        if depth > 4:
            raise IsppError("include depth exceeded at %s" % path)
        lines = path.read_text(encoding="utf-8-sig").splitlines()
        for lineno, raw in enumerate(lines, 1):
            stripped = raw.strip()
            where = "%s:%d" % (path.name, lineno)
            if stripped.startswith("#"):
                m = re.match(r"#\s*([A-Za-z]+)\s*(.*)$", stripped)
                if not m or m.group(1).lower() not in KNOWN_DIRECTIVES:
                    fail("%s [%s]: line-initial '#' is not a known ISPP "
                         "directive (a #13#10 continuation here aborts ISCC): %s"
                         % (where, label, stripped))
                    continue
                directive, rest = m.group(1).lower(), m.group(2).strip()
                if directive in ("ifdef", "ifndef"):
                    cond = rest.split()[0] in defines
                    if directive == "ifndef":
                        cond = not cond
                    parent = active()
                    stack.append([parent, cond, parent and cond])
                elif directive == "if":
                    # Only #if in this script guards the staged Offline
                    # payload; model the CI-staged tree (payload present).
                    # A missing payload is an ISCC-time #error by design.
                    if "FileExists" not in rest:
                        fail("%s [%s]: unsupported #if expression %r; extend "
                             "the simulator instead of guessing" % (where, label, rest))
                    cond = not rest.startswith("!")
                    parent = active()
                    stack.append([parent, cond, parent and cond])
                elif directive == "else":
                    if not stack:
                        fail("%s [%s]: #else without #if" % (where, label))
                    else:
                        frame = stack[-1]
                        frame[2] = frame[0] and not frame[1]
                        frame[1] = True
                elif directive == "endif":
                    if not stack:
                        fail("%s [%s]: #endif without #if" % (where, label))
                    else:
                        stack.pop()
                elif not active():
                    continue
                elif directive == "define":
                    m2 = re.match(r"([A-Za-z_][A-Za-z0-9_]*)\s*(.*)$", rest)
                    name, rhs = m2.group(1), m2.group(2).strip()
                    defines[name] = eval_ispp_expr(rhs, defines) if rhs else None
                elif directive == "undef":
                    defines.pop(rest.split()[0], None)
                elif directive == "include":
                    inc = rest.strip("\"'")
                    process(path.parent / inc, depth + 1)
                elif directive == "error":
                    fail("%s [%s]: #error reached during expansion: %s"
                         % (where, label, rest))
                continue
            if not active():
                continue
            if stripped.startswith(";"):
                continue  # Inno comment: ISPP does not emit inside it
            # {#Name} emission: raw define value, quotes and all.
            def emit(m):
                name = m.group(1)
                if name in ("MyAppVersion", "VstoSha256"):
                    fail("%s [%s]: raw command-line define {#%s} emitted; "
                         "only the quote-stripped *Text form may be used"
                         % (where, label, name))
                if name not in defines or defines[name] is None:
                    fail("%s [%s]: emission of undefined/void define {#%s}"
                         % (where, label, name))
                    return m.group(0)
                return defines[name]
            out.append((where, re.sub(r"\{#([A-Za-z_][A-Za-z0-9_]*)\}", emit, raw)))

    try:
        process(INSTALLER)
    except IsppError as exc:
        fail("[%s] ISPP simulation error: %s" % (label, exc))
    if stack:
        fail("[%s] unbalanced #if/#ifdef (%d unclosed)" % (label, len(stack)))
    return out, defines


HASH = "0123456789abcdef" * 4
SCENARIOS = [
    # label, cli defines, version, suffix, hash-in-code (None = not in Lite code path check)
    ("lite-release", {"MyAppVersion": "0.4", "VstoSha256": HASH}, "0.4", "-Lite", HASH),
    ("lite-smoke", {"MyAppVersion": "0.4-smoke", "VstoSha256": HASH}, "0.4-smoke", "-Lite", HASH),
    ("offline-release", {"MyAppVersion": "0.4", "OfflineBundle": None}, "0.4", "-Offline", None),
    ("offline-smoke", {"MyAppVersion": "0.4-smoke", "OfflineBundle": None}, "0.4-smoke", "-Offline", None),
    ("default-no-defines", {}, "0.4", "-Lite", ""),
    # Regression: a caller that quotes the /D values anyway. The quote
    # characters become part of the raw value; *Text must strip them.
    ("lite-quoted-caller", {"MyAppVersion": "'0.4-smoke'", "VstoSha256": "'" + HASH + "'"},
     "0.4-smoke", "-Lite", HASH),
]


def check_scenario(label, cli, version, suffix, hash_in_code):
    lines, _ = expand(cli, label)
    text = "\n".join(t for _, t in lines)
    if "{#" in text:
        fail("[%s] unexpanded {#...} emission remains" % label)
    for needle, what in [
        ("AppVersion=%s" % version, "[Setup] AppVersion"),
        ("AppVerName=OMNIX %s" % version, "[Setup] AppVerName"),
        ("OutputBaseFilename=OMNIX-Setup-%s%s" % (version, suffix),
         "[Setup] OutputBaseFilename"),
        ('"appVersion": "v%s",' % version, "[Code] appVersion JSON"),
        ("setup initialized (%s%s)" % (version, suffix), "[Code] init log"),
    ]:
        if needle not in text:
            fail("[%s] %s: expected %r in expanded script" % (label, what, needle))
    # The line 175/187 class: a quote leaking into a Pascal string.
    for where, line in lines:
        if re.search(r"\"v'|'\"|\"v\"|v''", line) and "appVersion" in line:
            fail("[%s] %s stray quote in appVersion line: %s" % (label, where, line.strip()))
    if suffix == "-Lite":
        if "DownloadTemporaryFile(" not in text:
            fail("[%s] Lite expansion lost the VSTO download path" % label)
        if "ExtractTemporaryFile(" in text:
            fail("[%s] Lite expansion references the bundled redistributable" % label)
        if hash_in_code is not None and ("'%s'" % hash_in_code) not in text:
            fail("[%s] pinned VSTO hash not emitted bare inside its Pascal "
                 "string (expected '%s')" % (label, hash_in_code))
        if "OMNIX-Setup-%s-Offline.exe" % version in text and version not in ("0.4",):
            pass  # error messages name the Offline file; expected
    else:
        if "ExtractTemporaryFile('vstor_redist.exe')" not in text:
            fail("[%s] Offline expansion lost the bundled redistributable" % label)
        if "DownloadTemporaryFile(" in text:
            fail("[%s] Offline expansion still contains the download path" % label)
        if 'Source: "payload\\vstor_redist.exe"' not in text:
            fail("[%s] Offline expansion lost the [Files] redistributable" % label)
    return lines


# ------------------------------------------------------- Pascal Script shape

# Inno Setup 6.7.1 support functions used by this script:
# name -> (arg_count, {var_arg_index: exact_type})
SUPPORT = {
    "addbackslash": (1, {}), "comparetext": (2, {}), "copy": (3, {}),
    "custommessage": (1, {}), "deltree": (4, {}), "deletefile": (1, {}), "direxists": (1, {}), "sleep": (1, {}),
    "downloadtemporaryfile": (4, {}),
    "exec": (6, {5: "Integer"}), "execandlogoutput": (7, {5: "Integer"}),
    "expandconstant": (1, {}), "extracttemporaryfile": (1, {}),
    "fileexists": (1, {}), "filesize64": (2, {1: "Int64"}),
    "forcedirectories": (1, {}), "format": (2, {}),
    # FmtMessage(S, Args): documented Inno support function expanding
    # %1..%n in CustomMessage text (ui2107 PrepareToInstall).
    "fmtmessage": (2, {}),
    "getarraylength": (1, {0: "TArrayOfString"}), "getdatetimestring": (3, {}),
    "getexceptionmessage": (0, {}), "getenv": (1, {}),
    "getwindowsversionex": (1, {0: "TWindowsVersion"}),
    # GetSHA256OfString: Inno support function since 6.1
    # (jrsoftware.org is6.1 whatsnew: GetSHA256OfFile/String/
    # UnicodeString added), AnsiString in, hex String out.
    "getsha256ofstring": (1, {}),
    "inttostr": (1, {}),
    "isdotnetinstalled": (2, {}), "length": (1, {}), "log": (1, {}),
    "loadstringfromfile": (2, {1: "AnsiString"}),
    "lowercase": (1, {}), "msgbox": (3, {}), "ord": (1, {}), "chr": (1, {}),
    "getcmdtail": (0, {}),
    "pos": (2, {}),
    "findfirst": (2, {1: "TFindRec"}), "findnext": (1, {0: "TFindRec"}),
    "findclose": (1, {0: "TFindRec"}),
    "regdeletekeyincludingsubkeys": (2, {}), "regdeletevalue": (3, {}),
    "reggetsubkeynames": (3, {2: "TArrayOfString"}),
    "reggetvaluenames": (3, {2: "TArrayOfString"}),
    "regkeyexists": (2, {}),
    # RegValueExists/StringChangeEx: Inno support functions
    # (official Pascal Scripting support-functions reference).
    "regvalueexists": (3, {}),
    "regquerydwordvalue": (4, {3: "Cardinal"}),
    "regquerystringvalue": (4, {3: "String"}),
    "regwritedwordvalue": (4, {}), "regwritestringvalue": (4, {}),
    "removequotes": (1, {}), "removedir": (1, {}), "paramstr": (1, {}), "renamefile": (2, {}), "raiseexception": (1, {}),
    "savestringtofile": (3, {}), "shellexec": (7, {6: "Integer"}),
    "strtointdef": (2, {}), "stringchange": (3, {0: "String"}),
    "stringchangeex": (4, {0: "String"}),
    "suppressiblemsgbox": (4, {}), "trim": (1, {}), "uppercase": (1, {}),
}
# Forbidden outright: 32-bit FileSize (var Integer) -- line 223 class;
# Delphi SysUtils identifiers Inno Pascal Script never registers
# (IntToHex aborted ISCC 6.7.1 at installer.iss:840 -- the SUPPORT
# table above must only contain names verified against the pinned
# Inno 6.7.1 surface, never Delphi-from-memory names).
FORBIDDEN_CALLS = {
    "filesize": "use FileSize64 with an Int64 variable",
    "inttohex": "not registered in Inno Pascal Script; use Format('%.2x', [B])",
    "showmessage": "Delphi VCL, not registered in Inno Pascal Script; use MsgBox",
    "formatdatetime": "Delphi SysUtils, not registered in Inno Pascal Script; use GetDateTimeString",
    "inttohex64": "not registered in Inno Pascal Script; use Format",
    "strtoint": "not registered in Inno Pascal Script; use StrToIntDef",
}
# Delphi/Object Pascal constructs Inno Pascal Script (ROPS) does not
# have at all. `raise Exception.Create(...)` aborted ISCC at
# installer.iss:4909 ("Unknown identifier 'raise'") in the v0.2 CI
# round where every earlier step was green: the call-site scan above
# never sees a statement keyword, and `.Create(` is a method call it
# skips. Scan stripped [Code] (strings/comments blanked, so the
# PowerShell '$_.Exception.Message' literal and prose comments do
# not match) for the whole class, not just the one token that bit.
FORBIDDEN_PASCAL_TOKENS = {
    "raise": "no raise statement in Inno Pascal Script; "
             "use RaiseException('message')",
    "exception": "no Exception class in Inno Pascal Script; "
                 "use RaiseException('message') / GetExceptionMessage",
    "assigned": "Delphi Assigned() is not registered; compare to nil",
    "freeandnil": "Delphi FreeAndNil is not registered; "
                  "Free then assign nil",
    "inherited": "no class inheritance in Inno Pascal Script",
    "overload": "no routine overloading in Inno Pascal Script",
    "goto": "no goto/label in Inno Pascal Script",
    "label": "no goto/label in Inno Pascal Script",
    "constructor": "no user classes/constructors in Inno Pascal Script",
    "destructor": "no user classes/destructors in Inno Pascal Script",
    "property": "no user class properties in Inno Pascal Script",
    "tobject": "no TObject in Inno Pascal Script",
    "uses": "no units/uses clause in Inno Pascal Script",
    "unit": "no units in Inno Pascal Script",
    "class": "no user classes in Inno Pascal Script",
    "interface": "no interface section/types in Inno Pascal Script",
    "implementation": "no implementation section in Inno Pascal Script",
    "initialization": "no initialization section in Inno Pascal Script",
    "finalization": "no finalization section in Inno Pascal Script",
    "virtual": "no virtual methods in Inno Pascal Script",
    "override": "no method overriding in Inno Pascal Script",
    "abstract": "no abstract methods in Inno Pascal Script",
    "published": "no visibility sections in Inno Pascal Script",
    "private": "no visibility sections in Inno Pascal Script",
    "protected": "no visibility sections in Inno Pascal Script",
    "public": "no visibility sections in Inno Pascal Script",
    "with": "no with statement in Inno Pascal Script; qualify members",
    "abort": "Delphi Abort/EAbort not registered; use RaiseException",
    "self": "no Self in Inno Pascal Script (no user classes)",
    "threadvar": "no threadvar in Inno Pascal Script",
    "resourcestring": "no resourcestring in Inno Pascal Script; "
                      "use [CustomMessages]",
    "forward": "no forward declarations relied on here; "
               "declare routines before use",
}
# Multi-token Delphi-isms a single-token scan cannot express.
FORBIDDEN_PASCAL_PATTERNS = [
    (re.compile(r"\bexit[ \t]*\(", re.I),
     "Exit(value) is Delphi; Inno Pascal Script Exit takes no argument "
     "(assign Result, then Exit;)"),
    (re.compile(r"\bfor[ \t]+[A-Za-z_][A-Za-z0-9_]*[ \t]+in\b", re.I),
     "for..in is Delphi; use an indexed for loop"),
    (re.compile(r"\bon[ \t]+[A-Za-z_][A-Za-z0-9_]*[ \t]+do\b", re.I),
     "on E: Exception do handlers do not exist in Inno Pascal Script; "
     "bare except + GetExceptionMessage only"),
    (re.compile(r"\barray[ \t]+of\b", re.I),
     "dynamic array-of types are not declared here; use TArrayOfString"),
    (re.compile(r"\bset[ \t]+of\b", re.I),
     "set-of types do not exist in Inno Pascal Script"),
    (re.compile(r":[ \t]*string[ \t]*\[", re.I),
     "shortstring String[N] does not exist in Inno Pascal Script"),
    (re.compile(r"\.Create[ \t]*\(", re.I),
     "only TStringList.Create (no parentheses/arguments) exists here; "
     "Exception.Create and friends are Delphi"),
    # Unproven-in-ROPS forms (sole occurrences removed predictively
    # in the same round as the raise fix; do not reintroduce):
    (re.compile(r"\][ \t]*\["),
     "chained indexing Lines[I][J] is unproven in Inno Pascal "
     "Script; extract Line := Lines[I] first, then Line[J]"),
    (re.compile(r"[A-Za-z_][A-Za-z0-9_]*\[[^0-9\]][^\]]*\][ \t]*:=[ \t]*__STR__"),
     "string index assignment S[I] := 'x' is unproven in Inno "
     "Pascal Script; rebuild with Copy-concat (literal-index "
     "static-array assignments like CodeNames[0] := 'x' stay legal)"),
]


def forbidden_pascal_problems(stripped):
    """Delphi-ism scan over stripped [Code] [(where, text)] lines.
    Returns problem strings; factored out for negative controls."""
    problems = []
    token_re = re.compile(
        r"\b(" + "|".join(sorted(FORBIDDEN_PASCAL_TOKENS)) + r")\b", re.I)
    for where, text in stripped:
        for m in token_re.finditer(text):
            token = m.group(1).lower()
            problems.append(
                "%s: forbidden Delphi construct %r -- %s"
                % (where, m.group(1), FORBIDDEN_PASCAL_TOKENS[token]))
        for pattern, why in FORBIDDEN_PASCAL_PATTERNS:
            if pattern.search(text):
                problems.append("%s: forbidden Delphi construct -- %s: %s"
                                % (where, why, text.strip()))
    return problems


def check_forbidden_pascal_negative_controls():
    """Each synthetic Delphi-ism must be caught, and the Inno-valid
    forms must stay clean; a ban that misses its own class is how
    `raise` reached ISCC green locally."""
    bad = [
        "raise Exception.Create(__STR__);",
        "Raise := 1;",  # token ban is case-insensitive, names included
        "if Assigned(List) then FreeAndNil(List);",
        "inherited Create;",
        "procedure Foo; overload;",
        "goto Done;",
        "type TFoo = class(TObject) property X: Integer; end;",
        "uses SysUtils;",
        "with List do Add(__STR__);",
        "Abort;",
        "Exit(True);",
        "for Item in List do Log(Item);",
        "on E: Exception do Log(E.Message);",
        "Names: array of String;",
        "Flags: set of Integer;",
        "Short: String[10];",
        "raise EAbort.Create(__STR__);",
        "if Ord(Lines[I][J]) > 127 then exit;",
        "P[Length(Name) + 2] := __STR__;",
    ]
    for line in bad:
        if not forbidden_pascal_problems([("negative-control", line)]):
            fail("forbidden-Pascal negative control not detected: %r" % line)
    good = [
        "RaiseException(__STR__);",
        "List := TStringList.Create;",
        "if List <> nil then List.Free;",
        "for I := 0 to List.Count - 1 do Log(List[I]);",
        "try Foo; except Log(GetExceptionMessage); end;",
        "Result := True; exit;",
        "CodeNames[0] := __STR__;",
        "Line := Lines[I]; if Ord(Line[J]) > 127 then exit;",
        "P := Copy(P, 1, 3) + __STR__ + Copy(P, 5, Length(P));",
    ]
    for line in good:
        problems = forbidden_pascal_problems([("positive-control", line)])
        if problems:
            fail("forbidden-Pascal positive control falsely flagged: "
                 "%r -> %s" % (line, problems))
# ROPS special identifiers: user declarations must never shadow these
# (a local named High was unproven past the line-840 abort).
ROPS_SPECIALS = {"high", "low", "sizeof", "succ", "pred", "inc", "dec",
                 "include", "exclude", "chr", "ord", "exit", "result"}
# ExpandConstant names this script may use. {pf32}/{pf64} are the
# Program Files folders where Microsoft Office lives; {commonpf32}/
# {commonpf64} are Common Files -- using them for Office detection
# was dead code that never matched a real install, so they are
# forbidden here, not canonical (ui1107). {commonprograms} is the
# all-users Start Menu group swept for known OMNIX shortcuts.
# NOTE: {appdata} and {userprofile} are NOT Inno constants
# (ExpandConstant raises Unknown constant at runtime; round 12
# Phase B died on {userprofile} in PrepareToInstall). The roaming
# profile constant is {userappdata}; the profile folder itself is
# UserProfilePath() ({%USERPROFILE} env, AppData-parent fallback).
ALLOWED_CONSTANTS = {"app", "tmp", "sys", "cmd", "localappdata",
                     "pf32", "pf64", "userappdata", "commonprograms",
                     "userprograms", "group", "uninstallexe", "userdesktop"}
# {%ENV} names this script may expand (compared lower-cased; Windows
# environment names are case-insensitive). Inno expands an unknown
# or misspelled name to empty WITHOUT an error, so a typo such as
# {%USERPROFLE} would silently produce a root-relative path -- the
# same failure shape as the round-12 {userprofile} abort, one syntax
# over. Keep this list to names actually used; adding a name is a
# deliberate one-line checker change. {%CommonProgramFiles} and
# {%CommonProgramFiles(x86)} locate the shared Office components;
# the (x86) suffix is why the scan below matches [^}]+, not \w+.
ALLOWED_ENV_CONSTANTS = {"userprofile", "username", "sessionname",
                         "commonprogramfiles", "commonprogramfiles(x86)",
                         "temp", "tmp",
                         # Runtime OmnixDataPaths env fallback trees:
                         # uninstall sweeps/probes them explicitly.
                         "localappdata", "appdata"}
# Registry hives Inno accepts in {reg:HIVE\Subkey,Value|Default}.
REG_HIVES = {"hkcr", "hkcu", "hklm", "hku", "hkcc", "hka"}
# Defined-but-unused [CustomMessages], grandfathered with reasons.
# A NEW unused message fails the gate (dead copy drifts
# out of sync with the flow that replaced it); an entry here that
# becomes used, or whose message is deleted, also fails, so this
# list can only shrink. PrepareDowngradeBlocked was the seventh
# unused message and was deleted outright instead (nothing pinned
# it; DowngradeBlocked is the live downgrade refusal).
UNUSED_CUSTOM_MESSAGES = {
    "officeopenretry":
        "legacy Retry prompt; superseded by CloseOfficeToUpdate "
        "(update flow) and PrepareOfficeOpenCancelled "
        "(PrepareToInstall), neither of which offers Retry",
    "verificationfailed":
        "superseded by InstallVerifyFailed, which adds the "
        "send-this-bug-file line",
    "installedok":
        "superseded by the InstalledFor + InstallReady composition "
        "shown after a verified install",
    "trustpending":
        "superseded by InstallTrustPending, which states it is not "
        "a failed install",
    "uninstallresidue":
        "superseded by UninstallResidueSaved / "
        "UninstallResidueUnsaved, which name the report location",
    "uninstallresiduefolders":
        "superseded by UninstallLockedFolders; still pinned by "
        "SecurityBughuntTests.cs (installer.Contains), so removal "
        "needs that test updated first",
}
# Union of CustomMessage names used across the Lite and Offline
# expansions checked in main() (branch-specific messages are used
# in only one of them, so unused detection must not run per
# scenario).
USED_CUSTOM_MESSAGES = set()
KEYWORDS = {"if", "then", "else", "while", "for", "to", "downto", "do",
            "and", "or", "not", "div", "mod", "shr", "shl", "begin",
            "end", "var", "const", "function", "procedure", "exit",
            "try", "except", "finally", "case", "of", "in", "is"}
EVENT_SIGNATURES = [
    "function InitializeSetup(): Boolean;",
    "procedure DeinitializeSetup();",
    "function PrepareToInstall(var NeedsRestart: Boolean): String;",
    "function GetCustomSetupExitCode(): Integer;",
    "procedure CurStepChanged(CurStep: TSetupStep);",
    "function InitializeUninstall(): Boolean;",
    "procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);",
    # UpdateReadyMemo spans two lines in the source; checked by regex below.
]
TYPES = ("String|AnsiString|Integer|Int64|Cardinal|Boolean|Char|"
         "TStringList|TArrayOfString|TWindowsVersion|TSetupStep|TUninstallStep|TFindRec")


def strip_code(lines):
    """Blank out Pascal string literals (-> __STR__), char literals and
    comments, preserving line structure. Flags brace-comment nesting and
    non-ASCII string literals. Input: [(where, text)] of [Code] only."""
    out = []
    in_brace = False
    brace_where = None
    for where, line in lines:
        buf = []
        i = 0
        while i < len(line):
            ch = line[i]
            if in_brace:
                if ch == "{":
                    fail("%s: '{' inside a { } comment (a {constant} here ends "
                         "the comment early and aborts ISCC): %s"
                         % (where, line.strip()))
                    buf.append(" ")
                elif ch == "}":
                    in_brace = False
                    buf.append(" ")
                else:
                    buf.append(" ")
                i += 1
                continue
            if ch == "{":
                in_brace = True
                brace_where = where
                buf.append(" ")
                i += 1
            elif line.startswith("(*", i):
                end = line.find("*)", i + 2)
                if end < 0:
                    fail("%s: unterminated (* *) comment" % where)
                    i = len(line)
                else:
                    buf.append(" " * (end + 2 - i))
                    i = end + 2
            elif line.startswith("//", i):
                buf.append(" " * (len(line) - i))
                i = len(line)
            elif ch == "'":
                j = i + 1
                literal = []
                closed = False
                while j < len(line):
                    if line[j] == "'":
                        if j + 1 < len(line) and line[j + 1] == "'":
                            literal.append("'")
                            j += 2
                            continue
                        closed = True
                        j += 1
                        break
                    literal.append(line[j])
                    j += 1
                if not closed:
                    fail("%s: unterminated Pascal string literal: %s"
                         % (where, line.strip()))
                if any(ord(c) > 127 for c in literal):
                    fail("%s: non-ASCII [Code] string literal %r -- "
                         "SaveStringToFile takes AnsiString and mangles it "
                         "on non-matching codepages; use JSON \\u escapes "
                         "or [CustomMessages]" % (where, "".join(literal)[:40]))
                buf.append("__STR__")
                i = j
            elif ch == "#" and i + 1 < len(line) and (line[i + 1].isdigit() or line[i + 1] == "$"):
                m = re.match(r"#\$?[0-9A-Fa-f]+", line[i:])
                buf.append("__STR__")
                i += len(m.group(0))
            else:
                buf.append(ch)
                i += 1
        out.append((where, "".join(buf)))
    if in_brace:
        fail("%s: unterminated { } comment" % brace_where)
    return out


def split_args(text, open_paren):
    """Split a call argument list starting at text[open_paren] == '('.
    Returns (args, index_after_close) or (None, None)."""
    depth = 0
    args = []
    start = open_paren + 1
    i = open_paren
    while i < len(text):
        ch = text[i]
        if ch in "([{":
            depth += 1
        elif ch in ")]}":
            depth -= 1
            if depth == 0:
                tail = text[start:i].strip()
                if tail or args:
                    args.append(tail)
                return args, i + 1
        elif ch == "," and depth == 1:
            args.append(text[start:i].strip())
            start = i + 1
        i += 1
    return None, None


def parse_custom_messages(lines, label):
    """[CustomMessages] of an expanded (or raw) script:
    lower-name -> (display name, placeholder arity, where).
    Arity is the highest %<digit> placeholder; %n is a newline and
    %% a literal percent, neither is an argument. Arity is the
    max placeholder index, not a count of occurrences (a message
    may repeat %1, which FmtMessage fills from the same argument)."""
    messages = {}
    in_msgs = False
    for where, text in lines:
        if re.match(r"\s*\[.+\]\s*$", text):
            in_msgs = text.strip().lower() == "[custommessages]"
            continue
        if not in_msgs:
            continue
        mm = re.match(r"\s*(?:[A-Za-z_]+\.)?([A-Za-z_][A-Za-z0-9_]*)\s*=(.*)$", text)
        if not mm:
            if text.strip() and not text.lstrip().startswith(";"):
                fail("[%s] %s: unparsable [CustomMessages] line: %s"
                     % (label, where, text.strip()[:80]))
            continue
        name, body = mm.group(1), mm.group(2)
        placeholders = sorted({int(p) for p in
                               re.findall(r"%(\d+)", body.replace("%%", ""))})
        stray = re.sub(r"%%|%n|%\d+", "", body)
        if "%" in stray:
            fail("[%s] %s: CustomMessage %s contains a stray '%%' "
                 "(only %%n, %%%% and %%<digit> placeholders are "
                 "defined; a literal percent must be %%%%)"
                 % (label, where, name))
        arity = placeholders[-1] if placeholders else 0
        if placeholders != list(range(1, arity + 1)):
            fail("[%s] %s: CustomMessage %s placeholders %s are not "
                 "contiguous from %%1" % (label, where, name, placeholders))
        if name.lower() in messages:
            fail("[%s] %s: duplicate CustomMessage %s" % (label, where, name))
        messages[name.lower()] = (name, arity, where)
    return messages


def count_array_elements(text, open_bracket):
    """Element count of a Pascal array literal text[open_bracket]=='[',
    respecting string literals and nested ()/[]. Returns
    (count, index_after_close) or (None, None)."""
    depth = 0
    commas = 0
    has_content = False
    i = open_bracket
    while i < len(text):
        ch = text[i]
        if ch == "'":
            has_content = True
            i += 1
            while i < len(text):
                if text[i] == "'":
                    if i + 1 < len(text) and text[i + 1] == "'":
                        i += 2
                        continue
                    i += 1
                    break
                i += 1
            continue
        if ch in "([{":
            depth += 1
            if depth > 1:
                has_content = True
        elif ch in ")]}":
            depth -= 1
            if depth == 0:
                return (commas + 1 if has_content else 0), i + 1
        elif ch == "," and depth == 1:
            commas += 1
        elif not ch.isspace():
            has_content = True
        i += 1
    return None, None


def check_code(lines, label):
    # [Code] section of the expanded script.
    code = []
    in_code = False
    for where, text in lines:
        if re.match(r"\s*\[.+\]\s*$", text):
            in_code = text.strip().lower() == "[code]"
            continue
        if in_code:
            code.append((where, text))
    if not code:
        fail("[%s] no [Code] section after expansion" % label)
        return
    # ISCC parses any line whose first non-space char is '[' as a
    # section tag, even inside [Code] (array literal at line start
    # aborted CI: "Invalid section tag" installer.iss:1190).
    for where, text in code:
        if text.lstrip().startswith("["):
            fail("[%s] %s: line starts with '[' inside [Code] "
                 "(ISCC section-tag trap): %s" % (label, where, text.strip()))
    # Duplicate routine headers: a spliced-in function header left
    # without its begin (RunSetupPowerShell declared, then
    # OmnixMsgBox spliced in, then RunSetupPowerShell again) made
    # ISCC fail "'BEGIN' expected" at the second routine. Pascal
    # Script here has no overloads/forwards, so a repeated routine
    # name is always a splice.
    seen_routines = {}
    for where, text in code:
        m = re.match(r"\s*(?:function|procedure)\s+(\w+)", text, re.I)
        if m:
            name = m.group(1).lower()
            if name in seen_routines:
                fail("[%s] %s: duplicate routine %s (first at %s); "
                     "spliced header without begin?"
                     % (label, where, m.group(1), seen_routines[name]))
            seen_routines[name] = where
    # cmd-wrapper quote trap: cmd strips the first and last quote
    # of a multi-quote command line, so a quoted exe path plus a
    # quoted argument reached tasklist mangled; the fail-closed
    # Office probe then read every host as running and silent
    # installs aborted in PrepareToInstall (exit 7). Execute
    # system tools directly ({sys}-qualified), never via cmd.
    for where, text in code:
        if "'/C \"" in text:
            fail("[%s] %s: cmd-wrapper quoted command (quote-strip "
                 "trap); exec the {sys} tool directly: %s"
                 % (label, where, text.strip()))
    # Office-probe INFO trap + refusal visibility: tasklist's clean
    # no-match INFO line can arrive on stderr; if the probe counts
    # it as an error, every absent host reads as running and silent
    # installs abort exit 7. And every PrepareToInstall refusal
    # must name itself in install-debug.log (InstallLog + stage
    # marker), or a CI refusal is anonymous.
    whole = "\n".join(t for _, t in code)
    if "NO TASKS ARE RUNNING" not in whole or \
            "((ResultCode <> 0) and not ProbeNoMatch)" not in whole or \
            "ProbeFound or ProbeSawError or" not in whole:
        fail("[%s] Office probe INFO exemption must cover only the "
             "exit code; a real error line fails closed even beside "
             "INFO, and absent must not read as running" % label)
    # Command policy: taskkill.exe is blocked on locked-down
    # machines, so a timeout cleanup depending on it leaves the
    # helper tree alive. Descendants are killed via CIM instead.
    if "taskkill" in whole.lower():
        fail("[%s] taskkill.exe in [Code]; kill descendants via "
             "CIM (command policy blocks taskkill)" % label)
    if "OFFICE_PROBE:" not in whole:
        fail("[%s] Office probe outcome is not logged" % label)
    refused = whole.count("InstallStage('PrepareRefused")
    # Round 11: Phase B exit 7 with NO refused marker -- the
    # different-folder, VSTO-start and exception exits were
    # anonymous. Every PrepareToInstall exit names itself now.
    for marker in ("PrepareRefusedDifferentFolder",
                   "PrepareRefusedVstoStart",
                   "PrepareRefusedException",
                   "PrepareHostsDetected",
                   "PrepareOfficeClosed",
                   "PreparePrerequisitesOk"):
        if marker not in whole:
            fail("[%s] PrepareToInstall marker %s missing; an "
                 "anonymous exit 7 cannot be diagnosed" % (label, marker))
    if refused < 14:
        fail("[%s] only %d PrepareRefused stage markers; every "
             "PrepareToInstall refusal must name itself" %
             (label, refused))
    if "NO_OFFICE_BLOCK:" not in whole:
        fail("[%s] no-Office refusal lost its InstallLog line" % label)
    stripped = strip_code(code)
    # Delphi-ism class ban (raise/Exception.Create aborted ISCC at
    # installer.iss:4909 after every earlier CI step passed).
    for problem in forbidden_pascal_problems(stripped):
        fail("[%s] %s" % (label, problem))
    flat = "\n".join(t for _, t in stripped)
    wheres = [w for w, _ in stripped]
    line_starts = []
    offset = 0
    for _, t in stripped:
        line_starts.append(offset)
        offset += len(t) + 1

    def where_at(idx):
        lo = 0
        for k, start in enumerate(line_starts):
            if start <= idx:
                lo = k
            else:
                break
        return wheres[lo]

    # begin/end/try balance (end closes begin, try, case, record).
    tokens = re.findall(r"[A-Za-z_][A-Za-z0-9_]*", flat.lower())
    opens = sum(tokens.count(w) for w in ("begin", "try", "case", "record"))
    ends = tokens.count("end")
    if opens != ends:
        fail("[%s] begin/try/case/record (%d) != end (%d)" % (label, opens, ends))
    if tokens.count("except") + tokens.count("finally") > tokens.count("try"):
        fail("[%s] except/finally without try" % label)

    # Declarations: user functions/procedures with parameter shapes.
    decl_re = re.compile(
        r"^[ \t]*(function|procedure)[ \t]+([A-Za-z_][A-Za-z0-9_]*)"
        r"[ \t]*(\((.*?)\))?[ \t]*(:[ \t]*([A-Za-z_][A-Za-z0-9_]*))?[ \t]*;",
        re.M | re.S)
    functions = {}   # lower name -> dict(name, params=[(name,type,is_var)], start, decl_end)
    decl_spans = []
    for m in decl_re.finditer(flat):
        name = m.group(2)
        params = []
        if m.group(4):
            for group in m.group(4).split(";"):
                group = group.strip()
                if not group:
                    continue
                gm = re.match(r"(const\s+|var\s+)?(.+?)\s*:\s*(\w+)$", group, re.S)
                if not gm:
                    fail("[%s] %s: unparsable parameter group %r in %s"
                         % (label, where_at(m.start()), group, name))
                    continue
                is_var = bool(gm.group(1) and gm.group(1).strip() == "var")
                for pname in gm.group(2).split(","):
                    params.append((pname.strip(), gm.group(3), is_var))
        functions[name.lower()] = {
            "name": name, "params": params, "start": m.start(),
            "ret": m.group(6),
        }
        decl_spans.append((m.start(), m.end(), name.lower()))

    # Variable types per scope: globals (before first function) + each
    # function's params and local var declarations.
    var_decl_re = re.compile(
        r"\b([A-Za-z_][A-Za-z0-9_]*(?:[ \t]*,[ \t]*[A-Za-z_][A-Za-z0-9_]*)*)"
        r"[ \t]*:[ \t]*(" + TYPES + r")\b")
    ordered = sorted(functions.values(), key=lambda f: f["start"])
    scopes = []  # (start, end, {lower_name: type})
    global_types = {}
    first_start = ordered[0]["start"] if ordered else len(flat)
    for m in var_decl_re.finditer(flat[:first_start]):
        for vname in m.group(1).split(","):
            global_types[vname.strip().lower()] = m.group(2)
    for idx, fn in enumerate(ordered):
        end = ordered[idx + 1]["start"] if idx + 1 < len(ordered) else len(flat)
        types = dict(global_types)
        for pname, ptype, _ in fn["params"]:
            types[pname.lower()] = ptype
        for m in var_decl_re.finditer(flat[fn["start"]:end]):
            for vname in m.group(1).split(","):
                types[vname.strip().lower()] = m.group(2)
        scopes.append((fn["start"], end, types, fn["name"].lower()))

    def scope_at(idx):
        for start, end, types, fname in scopes:
            if start <= idx < end:
                return types, fname
        return global_types, None

    def in_decl(idx):
        return any(s <= idx < e for s, e, _ in decl_spans)

    # No user declaration (function, parameter, variable) may shadow a
    # ROPS special or a support function: Pascal Script resolves the
    # special first, so e.g. a local named High is unproven behaviour.
    declared = set(functions)
    for _, _, types, _ in scopes:
        declared.update(types)
    for name in sorted(declared & (ROPS_SPECIALS | set(SUPPORT))):
        fail("[%s] declaration shadows Inno/ROPS identifier %s -- rename it"
             % (label, name))
    # Every {...} constant anywhere in the script (sections such as
    # [UninstallDelete] included, not only ExpandConstant in [Code])
    # must be a canonical Inno constant. This is the class that let
    # {appdata} reach ISCC on CI while local preflight stayed green.
    # Prefixed forms ({code:}, {%ENV}, {reg:}, {cm:}) are validated
    # too: they used to match no pattern here at all, so a typo'd
    # {%USERPROFLE} or {code:NoSuchFunction} stayed green locally
    # and failed (or silently expanded empty) only on Windows.
    # [^}]+ (not \w+) so {%CommonProgramFiles(x86)} parses whole.
    defined_msgs = parse_custom_messages(lines, label)
    for where, text in lines:
        if text.lstrip().startswith(";"):
            continue
        for cm in re.finditer(r"\{([A-Za-z][A-Za-z0-9_]*)\}", text):
            if cm.group(1).lower() not in ALLOWED_CONSTANTS:
                fail("[%s] %s: {%s} is not an allowed "
                     "canonical Inno constant" % (label, where, cm.group(1)))
        for cm in re.finditer(r"\{([A-Za-z][A-Za-z0-9_]*):([^}]+)\}", text):
            prefix, inner = cm.group(1).lower(), cm.group(2)
            if prefix == "code":
                fm = re.fullmatch(r"([A-Za-z_][A-Za-z0-9_]*)(\|.*)?", inner)
                if not fm:
                    fail("[%s] %s: malformed {code:%s} (want "
                         "{code:FunctionName} or {code:FunctionName|param})"
                         % (label, where, inner))
                    continue
                fn = functions.get(fm.group(1).lower())
                if fn is None:
                    fail("[%s] %s: {code:%s} names no function declared "
                         "in [Code]" % (label, where, fm.group(1)))
                elif (len(fn["params"]) != 1
                        or fn["params"][0][1].lower() != "string"
                        or fn["params"][0][2]
                        or (fn["ret"] or "").lower() != "string"):
                    fail("[%s] %s: {code:%s} target must be declared "
                         "function %s(Param: String): String"
                         % (label, where, fm.group(1), fm.group(1)))
            elif prefix == "cm":
                parts = inner.split(",")
                name = parts[0].strip()
                if name.lower() not in defined_msgs:
                    fail("[%s] %s: {cm:%s} has no [CustomMessages] entry"
                         % (label, where, name))
                else:
                    USED_CUSTOM_MESSAGES.add(name.lower())
                    arity = defined_msgs[name.lower()][1]
                    if len(parts) - 1 != arity:
                        fail("[%s] %s: {cm:%s,...} passes %d argument(s) "
                             "but the message has %d placeholder(s)"
                             % (label, where, name, len(parts) - 1, arity))
            elif prefix == "reg":
                head = inner.split("|", 1)[0]
                rm = re.fullmatch(r"([A-Za-z]+)\\([^,]+),([^,]*)", head)
                if not rm or rm.group(1).lower() not in REG_HIVES:
                    fail("[%s] %s: malformed {reg:%s} (want "
                         "{reg:HIVE\\Subkey,ValueName|Default} with HIVE "
                         "one of HKCR/HKCU/HKLM/HKU/HKCC/HKA)"
                         % (label, where, inner))
                elif rm.group(2).strip().strip("\\") != rm.group(2).strip() \
                        or not rm.group(2).strip():
                    fail("[%s] %s: {reg:%s} subkey must be non-empty "
                         "without leading/trailing backslash"
                         % (label, where, inner))
            else:
                fail("[%s] %s: {%s:...} is not a validated Inno "
                     "constant prefix (code/cm/reg/{%%ENV} only); "
                     "extend this checker deliberately before using it"
                     % (label, where, cm.group(1)))
        for cm in re.finditer(r"\{%([^}]+)\}", text):
            env_name = cm.group(1).split("|", 1)[0].strip()
            if env_name.lower() not in ALLOWED_ENV_CONSTANTS:
                fail("[%s] %s: {%%%s} is not on the environment "
                     "allowlist (Inno expands an unknown name to "
                     "empty silently; add it to ALLOWED_ENV_CONSTANTS "
                     "deliberately if it is real)"
                     % (label, where, env_name))
    # CustomMessage('Name') must exist in [CustomMessages], and its
    # placeholder arity must match the use: FmtMessage(CustomMessage
    # ('Name'), [args]) passes len(args); a bare CustomMessage passes
    # none, so a placeholder message used bare would show %1 raw.
    code_text = "\n".join(t for _, t in code)
    code_offsets = []
    offset = 0
    for where, text in code:
        code_offsets.append((offset, where))
        offset += len(text) + 1

    def code_where(idx):
        result = code_offsets[0][1] if code_offsets else "?"
        for start, where in code_offsets:
            if start <= idx:
                result = where
            else:
                break
        return result

    fmt_spans = []
    for fm in re.finditer(r"(?<![\w.])FmtMessage[ \t]*\(", code_text):
        where = code_where(fm.start())
        head = re.match(r"[ \t\r\n]*CustomMessage[ \t]*\([ \t]*"
                        r"'([A-Za-z_][A-Za-z0-9_]*)'[ \t]*\)[ \t]*,[ \t]*\[",
                        code_text[fm.end():])
        if not head:
            fail("[%s] %s: FmtMessage first argument is not a literal "
                 "CustomMessage('Name'); placeholder arity cannot be "
                 "verified" % (label, where))
            continue
        name = head.group(1)
        bracket = fm.end() + head.end() - 1
        argc, close = count_array_elements(code_text, bracket)
        fmt_spans.append((fm.start(), close if close else bracket))
        if name.lower() not in defined_msgs:
            fail("[%s] %s: CustomMessage('%s') has no [CustomMessages] entry"
                 % (label, where, name))
            continue
        USED_CUSTOM_MESSAGES.add(name.lower())
        arity = defined_msgs[name.lower()][1]
        if argc is None:
            fail("[%s] %s: unbalanced FmtMessage argument array for %s"
                 % (label, where, name))
        elif argc != arity:
            fail("[%s] %s: FmtMessage(CustomMessage('%s'), [...]) passes "
                 "%d argument(s) but the message has %d placeholder(s)"
                 % (label, where, name, argc, arity))
    for cm in re.finditer(r"(?<![\w.])CustomMessage[ \t]*\(", code_text):
        if any(start <= cm.start() < end for start, end in fmt_spans):
            continue
        where = code_where(cm.start())
        nm = re.match(r"[ \t]*'([A-Za-z_][A-Za-z0-9_]*)'[ \t]*\)",
                      code_text[cm.end():])
        if not nm:
            fail("[%s] %s: CustomMessage argument is not a literal "
                 "message name; existence/arity cannot be verified"
                 % (label, where))
            continue
        name = nm.group(1)
        if name.lower() not in defined_msgs:
            fail("[%s] %s: CustomMessage('%s') has no [CustomMessages] entry"
                 % (label, where, name))
            continue
        USED_CUSTOM_MESSAGES.add(name.lower())
        arity = defined_msgs[name.lower()][1]
        if arity:
            fail("[%s] %s: CustomMessage('%s') used bare but the "
                 "message has %d placeholder(s); wrap it in "
                 "FmtMessage(..., [...]) or %%1 prints literally"
                 % (label, where, name, arity))

    # Every call site.
    call_re = re.compile(r"(?<![\w.])([A-Za-z_][A-Za-z0-9_]*)[ \t]*\(")
    for m in call_re.finditer(flat):
        name = m.group(1)
        lower = name.lower()
        if lower in KEYWORDS or in_decl(m.start()):
            continue
        where = where_at(m.start())
        args, _ = split_args(flat, m.end() - 1)
        if args is None:
            fail("[%s] %s: unbalanced parentheses in call to %s" % (label, where, name))
            continue
        if lower in FORBIDDEN_CALLS:
            fail("[%s] %s: forbidden call %s( -- %s" % (label, where, name, FORBIDDEN_CALLS[lower]))
            continue
        if lower in SUPPORT:
            want_count, var_args = SUPPORT[lower]
            if len(args) != want_count:
                fail("[%s] %s: %s takes %d argument(s), got %d: %s"
                     % (label, where, name, want_count, len(args), args))
                continue
            types, _ = scope_at(m.start())
            for arg_idx, want_type in var_args.items():
                arg = args[arg_idx].strip()
                if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", arg):
                    fail("[%s] %s: %s var argument %d must be a plain variable, "
                         "got %r" % (label, where, name, arg_idx + 1, arg))
                elif types.get(arg.lower()) != want_type:
                    fail("[%s] %s: %s var argument %d must be exactly %s, "
                         "but %s is declared %s (var parameters do not convert)"
                         % (label, where, name, arg_idx + 1, want_type, arg,
                            types.get(arg.lower(), "undeclared")))
            # IntToStr(Int64) / StrToIntDef(String, Integer) argument types.
            types, _ = scope_at(m.start())
            if lower == "inttostr" and args:
                arg = args[0].strip()
                if arg == "__STR__" or types.get(arg.lower()) in ("String", "AnsiString", "Boolean"):
                    fail("[%s] %s: IntToStr argument %r is not numeric" % (label, where, arg))
            if lower == "strtointdef" and args:
                arg = args[0].strip()
                if types.get(arg.lower()) in ("Integer", "Int64", "Cardinal", "Boolean"):
                    fail("[%s] %s: StrToIntDef argument %r is not a string" % (label, where, arg))
        elif lower in functions:
            fn = functions[lower]
            if len(args) != len(fn["params"]):
                fail("[%s] %s: %s takes %d argument(s), got %d"
                     % (label, where, name, len(fn["params"]), len(args)))
                continue
            types, caller = scope_at(m.start())
            if m.start() < fn["start"] and caller != lower:
                fail("[%s] %s: %s called before its declaration "
                     "(Pascal Script needs declaration before use)" % (label, where, name))
            for (pname, ptype, is_var), arg in zip(fn["params"], args):
                if not is_var:
                    continue
                arg = arg.strip()
                if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", arg):
                    fail("[%s] %s: %s var parameter %s must get a plain variable, got %r"
                         % (label, where, name, pname, arg))
                elif types.get(arg.lower()) != ptype:
                    fail("[%s] %s: %s var parameter %s must be exactly %s, but %s is %s"
                         % (label, where, name, pname, ptype, arg,
                            types.get(arg.lower(), "undeclared")))
        else:
            fail("[%s] %s: unknown function %s( -- not an Inno Setup 6.7.1 "
                 "support function and not declared in the script (typo?)"
                 % (label, where, name))

    # String concatenation with a numeric/Boolean variable (must convert).
    concat_re = re.compile(
        r"__STR__[ \t]*\+[ \t]*([A-Za-z_][A-Za-z0-9_]*)(?![\w(\[])")
    concat_re2 = re.compile(
        r"(?<![\w.])([A-Za-z_][A-Za-z0-9_]*)(?![\w(\[])[ \t]*\+[ \t]*__STR__")
    for regex in (concat_re, concat_re2):
        for m in regex.finditer(flat):
            types, _ = scope_at(m.start())
            vtype = types.get(m.group(1).lower())
            if vtype in ("Integer", "Int64", "Cardinal", "Boolean"):
                fail("[%s] %s: string concatenation with %s variable %s -- "
                     "wrap in IntToStr/B2S" % (label, where_at(m.start()), vtype, m.group(1)))

    # Event-function signatures (exact, Inno Setup event reference).
    original = "\n".join(t for _, t in code)
    for sig in EVENT_SIGNATURES:
        if sig not in original:
            fail("[%s] event signature missing/changed: %s" % (label, sig))
    if not re.search(r"function UpdateReadyMemo\(const Space, NewLine, "
                     r"MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,\s*"
                     r"MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String\): String;",
                     original):
        fail("[%s] UpdateReadyMemo signature changed" % label)
    # Download-progress callback shape (TOnDownloadProgress).
    if ("function OnVstoDownloadProgress(const Url, FileName: String; "
            "const Progress, ProgressMax: Int64): Boolean;") not in original:
        fail("[%s] OnVstoDownloadProgress callback signature changed" % label)
    # ExecAndLogOutput callback shape.
    if ("procedure LogHelperOutput(const S: String; "
            "const Error, FirstLine: Boolean);") not in original:
        fail("[%s] LogHelperOutput callback signature changed" % label)


def log_suppression_problems(text):
    """Post-sweep logging must not recreate LocalAppData\\OMNIX.

    VerifyUninstallComplete runs AFTER the final LocalAppData sweep in
    usPostUninstall, and its schtasks probe logs helper output via
    RunBoundedTool -> LogHelperOutput -> InstallLog (whose
    ForceDirectories + install-debug.log write, and InstallBugEvent's
    omnix-bugs.json, recreate the swept tree as residue). The fix is a
    one-way InstallLogSuppressed flag: declared global, guarded at the
    entry of every log writer that can recreate the tree, set exactly
    once immediately before the LocalAppData sweep, never cleared.
    Returns a list of problems (empty = pin holds); factored out so
    the caller can run negative controls on mutated text.
    """
    problems = []
    if "InstallLogSuppressed: Boolean;" not in text:
        problems.append("InstallLogSuppressed global not declared")
    if "InstallLogSuppressed := False" in text:
        problems.append("InstallLogSuppressed is cleared somewhere; "
                        "suppression after the final sweep is one-way")
    assign = "InstallLogSuppressed := True;"
    sweep = ("if not RemoveTreeWithRetry("
             "ExpandConstant('{localappdata}') + '\\OMNIX') then")
    if text.count(assign) != 1:
        problems.append("%r appears %d time(s), need exactly 1 (set "
                        "immediately before the LocalAppData sweep)"
                        % (assign, text.count(assign)))
    elif sweep not in text:
        problems.append("LocalAppData sweep %r not found" % sweep)
    else:
        assign_at = text.index(assign)
        sweep_at = text.index(sweep)
        if assign_at > sweep_at:
            problems.append("InstallLogSuppressed is set AFTER the "
                            "LocalAppData sweep; post-sweep logging "
                            "(VerifyUninstallComplete schtasks probe) "
                            "would recreate LocalAppData OMNIX logs")
        elif text[assign_at + len(assign):sweep_at].strip():
            problems.append("InstallLogSuppressed is not set "
                            "immediately before the LocalAppData "
                            "sweep (code between assignment and sweep "
                            "could log into the swept tree)")
        verify_at = text.rfind("VerifyUninstallComplete();")
        if verify_at < sweep_at:
            problems.append("VerifyUninstallComplete() call not found "
                            "after the LocalAppData sweep")
    guard = "if InstallLogSuppressed then exit;"
    for proc in ("InstallBugEvent", "InstallLog", "InstallStage",
                 "WritePreManagedEvidence"):
        start = text.find("procedure %s(" % proc)
        if start < 0:
            problems.append("procedure %s not found" % proc)
            continue
        ends = [at for at in (text.find("\nprocedure ", start + 1),
                              text.find("\nfunction ", start + 1))
                if at >= 0]
        body = text[start:min(ends) if ends else len(text)]
        if guard not in body:
            problems.append("%s lacks the %r entry guard; it can "
                            "recreate LocalAppData OMNIX logs after "
                            "the final sweep" % (proc, guard))
            continue
        for writer in ("ForceDirectories(", "InstallerLogDir()",
                       "SaveStringToFile("):
            if writer in body and body.index(guard) > body.index(writer):
                problems.append("%s guard comes after %s; suppression "
                                "must exit before any log write"
                                % (proc, writer))
    return problems


def check_uninstall_completeness():
    text = INSTALLER.read_text(encoding="utf-8", errors="replace")
    for problem in log_suppression_problems(text):
        fail("uninstall log suppression: %s" % problem)
    # Negative controls: each mutation reintroduces the post-sweep
    # recreation bug, so the pin must report it; a pin that stays
    # green on these is decoration.
    assign = "InstallLogSuppressed := True;"
    sweep = ("if not RemoveTreeWithRetry("
             "ExpandConstant('{localappdata}') + '\\OMNIX') then")
    mutations = [
        ("assignment deleted", text.replace(assign, "", 1)),
        ("entry guard deleted",
         text.replace("if InstallLogSuppressed then exit;", "", 1)),
        ("assignment moved after the sweep",
         text.replace(assign, "", 1).replace(
             sweep, sweep + "\n    " + assign, 1)),
    ]
    for label, mutated in mutations:
        if mutated == text or not log_suppression_problems(mutated):
            fail("uninstall log suppression: negative control %r was "
                 "not detected" % label)
    required = [
        # [UninstallDelete] trees
        # usPostUninstall second-chance sweeps
        "RemoveTreeWithRetry(ExpandConstant('{app}'))",
        "RemoveTreeWithRetry(ExpandConstant('{userappdata}') + '\\OMNIX')",
        # Start Menu: known OMNIX shortcuts in every group (custom
        # /GROUP=, per-user, all-users); never a recursive tree
        # delete that would remove user files in the group (ui1107).
        "RemoveStartMenuShortcuts(ExpandConstant('{group}'))",
        "RemoveStartMenuShortcuts(ExpandConstant('{userprograms}') + '\\OMNIX')",
        "RemoveStartMenuShortcuts(ExpandConstant('{commonprograms}') + '\\OMNIX')",
        "ProfileDir := UserProfilePath();",
        "not RemoveTreeWithRetry(ProfileDir + '\\OMNIX')",
        "RemoveTreeWithRetry(ExpandConstant('{localappdata}') + '\\OMNIX')",
        "RemoveTreeWithRetry(TempDir + '\\OMNIX')",
        "RemoveTreeWithRetry(TmpDir + '\\OMNIX')",
        # Environment-fallback AppData trees (runtime resolves
        # LOCALAPPDATA/APPDATA when the special folder is empty):
        # swept and probed, or DPAPI settings survive uninstall.
        "EnvDir := ExpandConstant('{%LOCALAPPDATA}');",
        "EnvDir := ExpandConstant('{%APPDATA}');",
        "LOCALAPPDATA-environment OMNIX remains",
        "APPDATA-environment OMNIX remains",
        # Apostrophe-safe PowerShell interpolation + shortcut
        # sweep failure is residue, never silent.
        "function PsSingleQuoted",
        "PsSingleQuoted(ExpandConstant('{app}'))",
        "PsSingleQuoted(ExpandConstant('{userdesktop}'))",
        "Desktop/Start Menu shortcut sweep exit=",
        "$appPrefix",
        # registry / task / certificate / deployment removal
        "RemoveMaintenanceTask();",
        "RemoveDevCertificate();",
        "RemoveAddinRegistry();",
        "DeleteRegKeyVerified('Software\\OMNIX');",
        "-Uninstall -Silent",
        "WarnIfOfficeReopened();",
        "VerifyUninstallComplete();",
        # fail-closed probes: failed registry enumeration is not
        # "empty", and tree deletion refuses unrooted paths
        "if not RegGetValueNames(HKCU, Key, Names) then exit;",
        "if not RegGetSubkeyNames(HKCU, Key, Names) then exit;",
        "(Pos(':\\', Path) <> 2)",
    ]
    for needle in required:
        if needle not in text:
            fail("uninstall completeness: missing %r -- uninstall must "
                 "remove everything OMNIX created" % needle)
    # Declaration + call(s): a pin that only matches the procedure
    # declaration would stay green with the call deleted.
    for needle, minimum in [("RemoveMaintenanceTask();", 2),
                            ("RemoveDevCertificate();", 2),
                            ("RemoveAddinRegistry();", 2),
                            ("WarnIfOfficeReopened();", 3),
                            ("VerifyUninstallComplete();", 2)]:
        if text.count(needle) < minimum:
            fail("uninstall completeness: %r appears %d time(s), need "
                 "declaration + call(s) >= %d"
                 % (needle, text.count(needle), minimum))
    # Version is always exactly two numbers (v0.4, never v0.4.0), in the
    # installer default and the build.bat caller alike.
    version_re = re.compile(r"^\d+\.\d+(-smoke)?$")
    for where, pattern in [
            ("installer.iss", r'#define MyAppVersion "([^"]+)"'),
            ("build/build.bat", r"/DMyAppVersion=(\S+)")]:
        path = ROOT / where
        if not path.exists():
            continue
        for value in re.findall(pattern, path.read_text(
                encoding="utf-8", errors="replace")):
            if not version_re.match(value):
                fail("%s: version %r is not exactly two numbers "
                     "(v0.4 form, optional -smoke)" % (where, value))


def check_unused_custom_messages():
    """Defined-but-unused [CustomMessages] (union over the Lite and
    Offline expansions in USED_CUSTOM_MESSAGES): dead copy drifts
    from the flow that replaced it, so a new unused message
    fails unless allowlisted with a reason in
    UNUSED_CUSTOM_MESSAGES; a stale allowlist entry (message deleted
    or now used) fails too, so the list only shrinks."""
    raw = [("installer.iss:%d" % n, line) for n, line in enumerate(
        INSTALLER.read_text(encoding="utf-8-sig").splitlines(), 1)]
    defined = parse_custom_messages(raw, "raw")
    for lower, (name, _arity, where) in sorted(defined.items()):
        if lower not in USED_CUSTOM_MESSAGES \
                and lower not in UNUSED_CUSTOM_MESSAGES:
            fail("%s: CustomMessage %s is defined but never used; "
                 "delete it or allowlist it with a reason in "
                 "UNUSED_CUSTOM_MESSAGES" % (where, name))
    for lower in sorted(UNUSED_CUSTOM_MESSAGES):
        if lower not in defined:
            fail("UNUSED_CUSTOM_MESSAGES entry %s is stale: no such "
                 "[CustomMessages] entry; remove the allowlist entry"
                 % lower)
        elif lower in USED_CUSTOM_MESSAGES:
            fail("UNUSED_CUSTOM_MESSAGES entry %s is stale: the "
                 "message is used now; remove the allowlist entry"
                 % defined[lower][0])


# Persian/Arabic script blocks: Arabic, Arabic Supplement, Arabic
# Extended-A, Arabic Presentation Forms-A/B. The UTF-8 BOM is read
# away by utf-8-sig; a FEFF anywhere else is presentation-form text.
ARABIC_SCRIPT = re.compile(
    "[\u0600-\u06FF\u0750-\u077F\u08A0-\u08FF"
    "\uFB50-\uFDFF\uFE70-\uFEFF]")


def check_english_only_installer():
    """Installer is English only (Ali, v0.3): ban Persian/Arabic
    script in both .iss files, keep [Languages] to the single
    english entry, and keep every CustomMessage english.-prefixed
    (a fa. entry would reintroduce a second installer language)."""
    # Controls: the ban must catch Persian and pass plain English,
    # or a broken regex would silently allow the old bilingual copy.
    if not ARABIC_SCRIPT.search("\u0646\u0635\u0628"):
        fail("english-only control: Arabic-script ban missed Persian")
    if ARABIC_SCRIPT.search("OMNIX Setup will exit."):
        fail("english-only control: Arabic-script ban flags English")
    # The installer surface is more than the .iss files: the
    # staged payload helpers run on the user's machine during
    # install/uninstall and install.ps1 is the one-line entry
    # point, so Persian/Arabic copy must not return there either.
    staged = [ROOT / "install.ps1"] + [
        ROOT / "build" / name for name in (
            "install-vsto-trust.ps1",
            "office-registration-maintenance.ps1",
            "install-maintenance-task.ps1",
            "remove-dev-cert.ps1",
            "post-install-verify.ps1")]
    for path in (INSTALLER, RUNTIME) + tuple(staged):
        if not path.exists():
            fail("english-only: installer surface file missing: %s"
                 % path)
            continue
        for lineno, line in enumerate(
                path.read_text(encoding="utf-8-sig").splitlines(), 1):
            if ARABIC_SCRIPT.search(line):
                fail("%s:%d: Persian/Arabic script in installer "
                     "(English only): %s"
                     % (path.name, lineno, line.strip()[:80]))
    section = ""
    languages = []
    for lineno, line in enumerate(
            INSTALLER.read_text(encoding="utf-8-sig").splitlines(), 1):
        stripped = line.strip()
        if re.match(r"\[.+\]$", stripped):
            section = stripped.lower()
            continue
        if not stripped or stripped.startswith(";"):
            continue
        if section == "[languages]":
            languages.append(stripped)
        elif section == "[custommessages]":
            m = re.match(r"([A-Za-z_]+)\.[A-Za-z_][A-Za-z0-9_]*\s*=",
                         stripped)
            if not m or m.group(1).lower() != "english":
                fail("installer.iss:%d: CustomMessage without the "
                     "english. prefix (English only): %s"
                     % (lineno, stripped[:80]))
    if languages != ['Name: "english"; '
                      'MessagesFile: "compiler:Default.isl"']:
        fail("installer.iss: [Languages] must be exactly the english "
             "Default.isl entry, got %r" % (languages,))


def main():
    if not INSTALLER.exists() or not RUNTIME.exists():
        print("FAIL: installer.iss / runtime-policy.iss not found under %s" % ROOT)
        return 1
    expanded = {}
    for label, cli, version, suffix, hash_in_code in SCENARIOS:
        expanded[label] = check_scenario(label, cli, version, suffix, hash_in_code)
    # Full Pascal-shape check on one Lite and one Offline expansion
    # (the #ifdef branches differ; both must compile-shape cleanly).
    check_code(expanded["lite-smoke"], "lite-smoke")
    check_code(expanded["offline-release"], "offline-release")
    check_unused_custom_messages()
    check_english_only_installer()
    check_uninstall_completeness()
    check_forbidden_pascal_negative_controls()
    if FAILURES:
        print("FAIL: installer.iss preflight (%d problem(s))" % len(FAILURES))
        for problem in FAILURES:
            print(" -", problem)
        return 1
    print("OK: installer.iss ISPP expansion (Lite/Offline x 0.4/0.4-smoke, "
          "quoted-caller, defaults) + Pascal Script signature/type shape "
          "+ Delphi-construct ban (raise/Exception/...; negative and "
          "positive controls) + prefixed constants ({code:}/{%ENV}/"
          "{reg:}/{cm:}), CustomMessage existence/arity/unused and "
          "English-only (no Persian/Arabic script) checks")
    return 0


if __name__ == "__main__":
    sys.exit(main())
