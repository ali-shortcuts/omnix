#!/usr/bin/env python3
"""Acceptance-script API gate: every OMNIX.Core reference made by the
PowerShell acceptance scripts in tools/ and build/ must still exist in
the shipped source with a compatible shape.

Why this exists: the acceptance scripts compile embedded C# against the
built OMNIX.Core.dll at CI time (Add-Type / csc.exe) or call it
directly from PowerShell ([OMNIX.Core.X]::Method(...), New-Object).
They are a separate assembly, so they see ONLY the public surface.
When integration changed RuntimeDiagnosticJournal.CompleteRequest to
require the BeginRequest trace token (the token-less form became
internal-only), the in-repo tests -- which see internals -- stayed
green while tools/runtime-diagnostic-journal-acceptance.ps1 stopped
compiling on Windows CI. Nothing local caught that drift.

This gate is a static, dependency-free approximation of that compile:
it indexes every type/member declared under src/ (name, visibility,
method/constructor arity ranges including optional and params
parameters, properties, fields, enum members, base types), then scans
every tools/*.ps1 and build/*.ps1 for

  * `using OMNIX...;` namespaces that no longer exist;
  * fully-qualified OMNIX.* type references (must exist and be public,
    because the scripts compile as an external assembly);
  * simple type names resolved through the embedded code's usings;
  * Type.Method(args) / instance.Method(args) call arity against the
    public overloads (instance types tracked from declarations,
    `new Type(...)`, parameters and fields in the embedded code, and
    New-Object assignments in PowerShell);
  * new Type(args) constructor arity and object-initializer members;
  * Type.Member property/field/enum-member existence;
  * embedded classes implementing an OMNIX interface or overriding an
    OMNIX base member (a new interface member breaks their compile);
  * reflection lookups by string name -- typeof(T).GetMethod("X"),
    var.GetType().GetProperty("X"), Assembly.GetType("OMNIX...") --
    including the negative form `... == null`, which asserts the
    member/type must NOT exist;
  * PowerShell-direct [OMNIX.Core.X]::Method(args) / ::Member and
    New-Object 'OMNIX.Core.X' -ArgumentList @(...) arity;
  * casts of a member declared IReadOnlyList/IReadOnlyCollection/
    IReadOnlyDictionary (or ReadOnly*) to a mutable collection type
    (IList/List/IDictionary/...): that compiles, then throws
    "Collection is read-only" at runtime when the product returns a
    genuine read-only view -- ProviderRegistry.All (AsReadOnly) broke
    tools/privacy-acceptance.ps1 exactly this way on CI while every
    compile-only check stayed green. Compose through the private
    backing field by reflection, or copy, instead.

It deliberately does not type-check argument types: arity + existence
+ visibility is the drift class that broke CI, and it can be checked
exactly without a Windows/.NET Framework build. Argument-type drift
still needs the real Windows compile.

Usage: python3 build/check-acceptance-scripts.py [--self-test] [--verbose]
Exit 0 = every reference resolves; 1 = drift found (each printed).
"""
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
IDENT = r"[A-Za-z_][A-Za-z0-9_]*"

errors = []
stats = {"scripts": 0, "embedded_blocks": 0, "checks": 0}


def err(where, message):
    errors.append("%s: %s" % (where, message))


# ---------------------------------------------------------------------------
# Lexical helpers: blank out comments and string/char literals while
# preserving length and line numbers, so offsets map back to the file.
# String contents are returned separately (reflection names live there).
# ---------------------------------------------------------------------------

_CS_TOKEN = re.compile(
    r"//[^\n]*|/\*.*?\*/"
    r"|(?:@\$|\$@|@)\"(?:[^\"]|\"\")*\""   # verbatim string
    r"|\$?\"(?:\\.|[^\"\\])*\""          # regular string
    r"|'(?:\\.|[^'\\])'", re.S)


def blank_cs(text):
    """Return (blanked_text, [(start, value), ...] for string literals).

    Comments and literals become spaces (newlines kept); string quotes
    stay so `GetMethod("X")` still parses as a one-argument call, and
    the literal values are returned for reflection-name checks.
    """
    strings = []
    pieces = []
    pos = 0
    for m in _CS_TOKEN.finditer(text):
        tok = m.group(0)
        pieces.append(text[pos:m.start()])
        blank = re.sub(r"[^\n]", " ", tok)
        if tok.startswith("//") or tok.startswith("/*"):
            pass  # comment: fully blank, quotes inside are not strings
        elif '"' in tok:
            q = tok.index('"')
            inner = tok[q + 1:-1] if tok.endswith('"') and len(tok) > q + 1 else ""
            if tok[:q].find("@") >= 0:
                inner = inner.replace('""', '"')
            strings.append((m.start(), inner))
            blank = blank[:q] + '"' + blank[q + 1:]
            if len(blank) > q + 1:
                blank = blank[:-1] + '"'
        elif tok.startswith("'"):
            blank = "'" + blank[1:-1] + "'" if len(blank) > 1 else blank
        pieces.append(blank)
        pos = m.end()
    pieces.append(text[pos:])
    blanked = "".join(pieces)
    # Preprocessor directives (#if/#endif/#region...) are not members;
    # leaving them in made the member parser read "#endif public
    # static string WordText" as a private member named WordText.
    blanked = re.sub(r"(?m)^[ \t]*#[^\n]*",
                     lambda m: " " * len(m.group(0)), blanked)
    return blanked, strings


def split_top(text, sep=",", count_angle=True):
    """Split on sep at bracket depth 0 ((), [], {}, <>)."""
    parts, depth, cur = [], 0, []
    angle = 0
    for c in text:
        if c in "([{":
            depth += 1
        elif c in ")]}":
            depth -= 1
        elif c == "<" and count_angle:
            angle += 1
        elif c == ">" and count_angle:
            angle = max(0, angle - 1)
        if c == sep and depth == 0 and angle == 0:
            parts.append("".join(cur))
            cur = []
        else:
            cur.append(c)
    parts.append("".join(cur))
    return parts


def match_bracket(text, i):
    """text[i] is an opener; return index just past its closer."""
    pairs = {"(": ")", "[": "]", "{": "}", "<": ">"}
    opener, closer = text[i], pairs[text[i]]
    depth = 0
    n = len(text)
    while i < n:
        if text[i] == opener:
            depth += 1
        elif text[i] == closer:
            depth -= 1
            if depth == 0:
                return i + 1
        i += 1
    return len(text)


def call_arity(text, open_paren):
    """Argument count of the call whose '(' is at open_paren, plus the
    index just past ')'. Named arguments still count once."""
    end = match_bracket(text, open_paren)
    inner = text[open_paren + 1:end - 1]
    if not inner.strip():
        return 0, end
    return len([p for p in split_top(inner, count_angle=False) if p.strip()]), end


def param_arity(params):
    """(min, max) arity of a parameter list; max None = params array."""
    params = params.strip()
    if not params:
        return (0, 0)
    parts = [p.strip() for p in split_top(params) if p.strip()]
    # Strip attributes.
    parts = [re.sub(r"^\[[^\]]*\]\s*", "", p) for p in parts]
    variadic = any(re.search(r"\bparams\b", p) for p in parts)
    # Optional iff a top-level '=' exists (not one inside <>/[]).
    required = 0
    for p in parts:
        if re.search(r"\bparams\b", p):
            continue
        depth = angle = 0
        optional = False
        for c in p:
            if c in "([{":
                depth += 1
            elif c in ")]}":
                depth -= 1
            elif c == "<":
                angle += 1
            elif c == ">":
                angle = max(0, angle - 1)
            elif c == "=" and depth == 0 and angle == 0:
                optional = True
        if not optional:
            required += 1
    if variadic:
        return (required, None)
    return (required, len(parts))


def arity_ok(arity, ranges):
    return any(lo <= arity and (hi is None or arity <= hi)
               for lo, hi in ranges)


def fmt_ranges(ranges):
    out = []
    for lo, hi in sorted(set(ranges)):
        out.append(str(lo) if lo == hi else
                   "%d+" % lo if hi is None else "%d-%d" % (lo, hi))
    return "/".join(out) or "none"


# ---------------------------------------------------------------------------
# Source index: every type under src/ with its members.
# ---------------------------------------------------------------------------

MODIFIERS = (r"(?:public|private|protected|internal|static|sealed|"
             r"abstract|virtual|override|readonly|const|volatile|"
             r"async|extern|unsafe|partial|new|ref)\s+")
TYPE_DECL = re.compile(
    r"(?P<mods>(?:%s)*)(?P<kind>class|struct|interface|enum|delegate)\s+"
    r"(?P<name>%s)\s*(?:<[^>{}]*>)?\s*(?::(?P<bases>[^{};]*))?" % (MODIFIERS, IDENT))
NAMESPACE_DECL = re.compile(r"\bnamespace\s+([\w.]+)\s*[{;]")
# A member declaration at type-body depth. Return type may be qualified,
# generic, array or nullable; the name is the last identifier before '('
# (method/ctor), '{' / '=>' (property) or '=' / ';' (field).
MEMBER_HEAD = re.compile(
    r"(?P<mods>(?:%s)*)(?P<rest>[^;{}()=]+?)\s*(?P<tail>\(|=>|\{|=|;)" % MODIFIERS)


class TypeInfo(object):
    def __init__(self, name, namespace, kind, visibility, outer=None):
        self.name = name
        self.namespace = namespace
        self.kind = kind
        self.visibility = visibility
        self.outer = outer
        self.bases = []          # simple base/interface names
        self.methods = {}        # name -> [(visibility, (lo, hi))]
        self.ctors = []          # [(visibility, (lo, hi))]
        self.members = {}        # property/field/enum -> visibility
        self.member_types = {}   # property/field -> declared type text
        self.method_return_types = {}  # method -> {return type text}
        self.nested = {}         # name -> TypeInfo

    @property
    def fq(self):
        parts = [self.namespace] if self.namespace else []
        chain = []
        t = self
        while t is not None:
            chain.append(t.name)
            t = t.outer
        return ".".join(parts + list(reversed(chain)))

    def add_method(self, name, visibility, arity):
        self.methods.setdefault(name, []).append((visibility, arity))


class SourceIndex(object):
    def __init__(self):
        self.by_fq = {}
        self.by_name = {}
        self.namespaces = set()

    def register(self, info):
        # Partial classes: merge into the first registration.
        existing = self.by_fq.get(info.fq)
        if existing is not None:
            return existing
        self.by_fq[info.fq] = info
        self.by_name.setdefault(info.name, []).append(info)
        if info.namespace:
            ns = info.namespace
            while ns:
                self.namespaces.add(ns)
                ns = ns.rpartition(".")[0]
        return info

    def resolve_fq(self, fq):
        """Longest type prefix of a dotted path; returns (type, rest)."""
        parts = fq.split(".")
        for cut in range(len(parts), 0, -1):
            info = self.by_fq.get(".".join(parts[:cut]))
            if info is not None:
                return info, parts[cut:]
        return None, parts

    def bases_of(self, info, seen=None):
        seen = seen or set()
        out = []
        for base in info.bases:
            for cand in self.by_name.get(base, []):
                if cand.fq not in seen:
                    seen.add(cand.fq)
                    out.append(cand)
                    out.extend(self.bases_of(cand, seen))
        return out

    def method_ranges(self, info, name, public_only=True):
        ranges = []
        for t in [info] + self.bases_of(info):
            for visibility, arity in t.methods.get(name, []):
                if public_only and visibility != "public":
                    continue
                ranges.append(arity)
        return ranges

    def member_visibility(self, info, name):
        for t in [info] + self.bases_of(info):
            if name in t.members:
                return t.members[name]
            if name in t.nested:
                return t.nested[name].visibility
        return None

    def member_type(self, info, name):
        for t in [info] + self.bases_of(info):
            if name in t.member_types:
                return t.member_types[name]
        return None

    def method_return_types(self, info, name):
        out = set()
        for t in [info] + self.bases_of(info):
            out |= t.method_return_types.get(name, set())
        return out

    def bcl_member(self, info, name):
        """True if name is inherited from a BCL base of info (or of an
        OMNIX base of info), e.g. Exception.Message, UserControl.FindName."""
        for t in [info] + self.bases_of(info):
            for base in t.bases:
                if name in BCL_BASE_MEMBERS.get(base, ()):
                    return True
        return False

    def has_member_any(self, info, name):
        if self.member_visibility(info, name) is not None:
            return True
        return bool(self.method_ranges(info, name, public_only=False))


def visibility_of(mods, kind):
    words = mods.split()
    for v in ("public", "protected", "internal", "private"):
        if v in words:
            return v
    # Interface members are implicitly public; class members private.
    return "public" if kind == "interface" else "private"


def index_source_file(index, path):
    raw = path.read_text(encoding="utf-8-sig", errors="replace")
    text, _ = blank_cs(raw)
    # Walk declarations in order, tracking namespace and type stack by
    # brace depth. A type/namespace body starts at the first '{' after
    # its declaration; members sit exactly one level inside a type body.
    events = []
    for m in NAMESPACE_DECL.finditer(text):
        events.append((m.start(), "ns", m))
    for m in TYPE_DECL.finditer(text):
        # Skip 'class' used as a constraint/keyword, e.g. where T : class
        if m.group("kind") == "class" and not m.group("name"):
            continue
        events.append((m.start(), "type", m))
    events.sort(key=lambda e: e[0])

    # Precompute brace depth before each position of interest by
    # scanning once.
    depth_at = {}
    wanted = sorted(set([e[0] for e in events]))
    depth = 0
    wi = 0
    for bm in re.finditer(r"[{}]", text):
        while wi < len(wanted) and wanted[wi] <= bm.start():
            depth_at[wanted[wi]] = depth
            wi += 1
        depth += 1 if bm.group(0) == "{" else -1
    while wi < len(wanted):
        depth_at[wanted[wi]] = depth
        wi += 1

    # Stack entries: (body_depth, kind, payload). body_depth is the
    # brace depth INSIDE the body.
    stack = []
    for pos, kind, m in events:
        d = depth_at[pos]
        while stack and stack[-1][0] > d:
            stack.pop()
        if kind == "ns":
            if text[m.end() - 1] == ";":
                # File-scoped namespace: applies to the whole file.
                stack = [(0, "ns", m.group(1))]
            else:
                stack.append((d + 1, "ns", m.group(1)))
            continue
        name = m.group("name")
        namespace = ""
        outer = None
        for _, skind, payload in stack:
            if skind == "ns":
                namespace = payload
            elif skind == "type":
                outer = payload
        info = TypeInfo(name, namespace, m.group("kind"),
                        visibility_of(m.group("mods"), "class"), outer)
        if m.group("bases"):
            for base in split_top(m.group("bases")):
                base = re.sub(r"\bwhere\b.*", "", base).strip()
                bm = re.search(r"(%s)\s*(?:<.*>)?$" % IDENT, base)
                if bm and bm.group(1) not in ("class", "struct", "new"):
                    info.bases.append(bm.group(1))
        info = index.register(info)
        if outer is not None:
            outer.nested[name] = info
        # Merge bases across partial declarations.
        decl_bases = []
        if m.group("bases"):
            for base in split_top(m.group("bases")):
                base = re.sub(r"\bwhere\b.*", "", base).strip()
                bm = re.search(r"(%s)\s*(?:<.*>)?$" % IDENT, base)
                if bm and bm.group(1) not in ("class", "struct", "new"):
                    decl_bases.append(bm.group(1))
        for base in decl_bases:
            if base not in info.bases:
                info.bases.append(base)
        # Find body start; delegate/enum-with-; may have none.
        brace = text.find("{", m.end())
        semi = text.find(";", m.end())
        if brace < 0 or (0 <= semi < brace and m.group("kind") == "delegate"):
            continue
        body_end = match_bracket(text, brace)
        index_members(index, info, text, brace + 1, body_end - 1)
        stack.append((d + 1, "type", info))


def index_members(index, info, text, start, end):
    """Record members declared directly in text[start:end] (type body)."""
    if info.kind == "enum":
        body = text[start:end]
        for part in split_top(body):
            m = re.search(IDENT, part)
            if m:
                info.members[m.group(0)] = "public"
        return
    i = start
    while i < end:
        # Skip attributes and whitespace/semicolons.
        while i < end and text[i] in " \t\r\n;":
            i += 1
        if i >= end:
            break
        if text[i] == "[":
            i = match_bracket(text, i)
            continue
        # Nested type: handled by the outer walk; skip its body here
        # but still record nothing (register() already linked it).
        m = MEMBER_HEAD.match(text, i, end)
        if not m:
            # Advance past this construct.
            nxt = min([p for p in (text.find(";", i, end),
                                   text.find("{", i, end)) if p >= 0]
                      or [end])
            i = match_bracket(text, nxt) if text[nxt:nxt + 1] == "{" \
                else nxt + 1
            continue
        rest = m.group("rest").strip()
        tail = m.group("tail")
        mods = m.group("mods")
        # 'rest' for a method is "<return type> <name>" or, for a ctor,
        # just "<TypeName>"; generics may trail the name: Name<T>.
        rest_clean = re.sub(r"<[^<>]*>\s*$", "", rest)
        name_match = re.search(r"(%s)\s*$" % IDENT, rest_clean)
        name = name_match.group(1) if name_match else None
        before_name = rest_clean[:name_match.start()].strip() \
            if name_match else ""
        is_type_decl = bool(re.search(
            r"\b(class|struct|interface|enum|delegate)\s*$", before_name)) \
            or rest_clean.split()[-1:] == [info.name] and tail == "{" \
            or bool(re.match(r"(?:%s\s+)?(?:class|struct|interface|enum)\b"
                             % IDENT, rest_clean))
        visibility = visibility_of(mods, info.kind)
        if tail == "(":
            close = match_bracket(text, m.end() - 1)
            params = text[m.end():close - 1]
            if name and not is_type_decl:
                if name == info.name and not before_name:
                    info.ctors.append((visibility, param_arity(params)))
                elif before_name or info.kind == "interface":
                    info.add_method(name, visibility, param_arity(params))
                    if before_name:
                        info.method_return_types.setdefault(
                            name, set()).add(before_name)
            # Skip body / ; / => ... ;
            i = skip_member_tail(text, close, end)
        elif tail in ("{", "=>"):
            if name and before_name and not is_type_decl:
                # Property (or indexer 'this[...]': name is the type).
                if name != "this":
                    info.members.setdefault(name, visibility)
                    info.member_types.setdefault(name, before_name)
            i = skip_member_tail(text, m.end() - len(tail), end)
        else:  # '=' or ';' -> field (possibly several declarators)
            semi = text.find(";", i, end)
            semi = end if semi < 0 else semi
            decl = text[i:semi]
            # Only the part before the first top-level '=' declares.
            head = split_top(decl, "=")[0]
            for part in split_top(head):
                fm = re.search(r"(%s)\s*(?:\[[^\]]*\])?\s*$" % IDENT,
                               part.strip())
                if fm and not is_type_decl:
                    # Require a type token before the first declarator.
                    if part is split_top(head)[0] and \
                            len(part.strip().split()) < 2 and \
                            not re.search(r"[.\[\]<>?]", part):
                        continue
                    info.members.setdefault(fm.group(1), visibility)
            i = semi + 1


def skip_member_tail(text, i, end):
    """Skip a member body: '{...}', '=> ...;' or ';' (with optional
    ctor initializer ': base(...)' / where clauses before the body)."""
    while i < end:
        c = text[i]
        if c == "{":
            return match_bracket(text, i)
        if c == ";":
            return i + 1
        if text[i:i + 2] == "=>":
            semi = i + 2
            depth = 0
            while semi < end:
                if text[semi] in "([{":
                    depth += 1
                elif text[semi] in ")]}":
                    if depth == 0:
                        break
                    depth -= 1
                elif text[semi] == ";" and depth == 0:
                    break
                semi += 1
            return semi + 1
        if c == "(":
            i = match_bracket(text, i)
            continue
        i += 1
    return end


def build_index():
    index = SourceIndex()
    for path in sorted((ROOT / "src").rglob("*.cs")):
        index_source_file(index, path)
    # WPF: x:Name elements become public fields on the generated
    # partial class, so scripts may use view.SettingsPage etc. even
    # though no .cs file declares them.
    for path in sorted((ROOT / "src").rglob("*.xaml")):
        xaml = path.read_text(encoding="utf-8-sig", errors="replace")
        cm = re.search(r'x:Class="([\w.]+)"', xaml)
        if not cm:
            continue
        info = index.by_fq.get(cm.group(1))
        if info is None:
            continue
        for nm in re.finditer(r'x:Name="(%s)"' % IDENT, xaml):
            info.members.setdefault(nm.group(1), "public")
    return index


# ---------------------------------------------------------------------------
# Embedded C# scan
# ---------------------------------------------------------------------------

# Members every type inherits from System.Object / common BCL bases;
# scripts may call these on an OMNIX instance without drift.
BCL_MEMBERS = {"ToString", "Equals", "GetHashCode", "GetType",
               "Dispose", "Clone", "CompareTo", "GetEnumerator"}
# Members inherited from BCL base classes (not in src/). Keyed by the
# base-class simple name as written in the OMNIX type declaration.
BCL_BASE_MEMBERS = {
    "Exception": {"Message", "StackTrace", "InnerException", "HResult",
                  "Source", "Data", "TargetSite", "HelpLink"},
    "UserControl": {"FindName", "UpdateLayout", "Measure", "Arrange",
                    "FindResource", "Resources", "Width", "Height",
                    "ActualWidth", "ActualHeight", "Visibility",
                    "IsEnabled", "Focus", "Dispatcher", "Margin",
                    "HorizontalAlignment", "VerticalAlignment", "Content",
                    "DataContext", "Name", "IsVisible", "IsLoaded",
                    "Parent", "TemplatedParent", "RenderSize",
                    "DesiredSize", "InvalidateVisual", "InvalidateMeasure",
                    "InvalidateArrange", "BringIntoView", "CaptureMouse",
                    "ReleaseMouseCapture", "IsMouseOver", "Opacity",
                    "ToolTip", "Cursor", "Background", "Foreground",
                    "FontFamily", "FontSize", "FontWeight", "Padding",
                    "BorderBrush", "BorderThickness", "MinWidth",
                    "MinHeight", "MaxWidth", "MaxHeight", "Tag",
                    "ContextMenu", "Style", "Template", "Language",
                    "FlowDirection", "SnapsToDevicePixels",
                    "UseLayoutRounding", "ClipToBounds", "IsHitTestVisible",
                    "Focusable", "IsFocused", "IsKeyboardFocused",
                    "TabIndex", "IsTabStop", "KeyboardNavigation"},
    "Control": {"FindName", "UpdateLayout", "Measure", "Arrange",
                "FindResource", "Resources", "Width", "Height",
                "ActualWidth", "ActualHeight", "Visibility", "IsEnabled",
                "Focus", "Dispatcher", "Margin", "Content", "DataContext",
                "Name", "Parent", "Background", "Foreground", "FontFamily",
                "FontSize", "FontWeight", "Padding", "BorderBrush",
                "BorderThickness", "Template", "Style", "Tag", "ToolTip"},
    "FrameworkElement": {"FindName", "UpdateLayout", "Measure", "Arrange",
                         "FindResource", "Resources", "Width", "Height",
                         "ActualWidth", "ActualHeight", "Visibility",
                         "IsEnabled", "Dispatcher", "Margin", "Name",
                         "DataContext", "Parent", "Tag", "ToolTip",
                         "HorizontalAlignment", "VerticalAlignment"},
    "UIElement": {"UpdateLayout", "Measure", "Arrange", "Visibility",
                  "IsEnabled", "Focus", "Dispatcher", "RenderSize",
                  "DesiredSize", "InvalidateVisual", "Opacity", "Clip",
                  "IsHitTestVisible", "Focusable", "IsFocused"},
    "DependencyObject": {"Dispatcher", "GetValue", "SetValue",
                         "ClearValue", "ReadLocalValue"},
    "DispatcherObject": {"Dispatcher", "CheckAccess", "VerifyAccess"},
    "Window": {"Show", "ShowDialog", "Close", "Hide", "Title", "Content",
               "Width", "Height", "Visibility", "FindName", "Resources",
               "Owner", "WindowState", "ResizeMode", "Topmost",
               "WindowStartupLocation", "DialogResult", "Activate"},
    "ContentControl": {"Content", "ContentTemplate", "HasContent",
                       "FindName", "UpdateLayout", "Visibility", "Width",
                       "Height", "Resources", "DataContext", "Name"},
    "ItemsControl": {"ItemsSource", "Items", "ItemTemplate", "FindName",
                     "UpdateLayout", "Visibility", "Width", "Height",
                     "Resources", "DataContext", "Name"},
    "Panel": {"Children", "Background", "FindName", "UpdateLayout",
              "Visibility", "Width", "Height", "Resources", "Name"},
    "Border": {"Child", "Background", "BorderBrush", "BorderThickness",
               "CornerRadius", "Padding", "FindName", "Visibility",
               "Width", "Height", "Name"},
    "EventArgs": set(),
    "CancelEventArgs": {"Cancel"},
    "RoutedEventArgs": {"Handled", "Source", "OriginalSource",
                        "RoutedEvent"},
    "Attribute": {"TypeId"},
    "Stream": {"Read", "Write", "Close", "Dispose", "Length", "Position",
               "Seek", "Flush", "CanRead", "CanWrite", "CanSeek",
               "CopyTo", "ReadByte", "WriteByte", "SetLength"},
    "TextWriter": {"Write", "WriteLine", "Flush", "Close", "Dispose",
                   "NewLine", "Encoding"},
    "TextReader": {"Read", "ReadLine", "ReadToEnd", "Close", "Dispose",
                   "Peek"},
    "IDisposable": {"Dispose"},
    "IEnumerable": {"GetEnumerator"},
    "ICollection": {"Count", "Add", "Clear", "Contains", "Remove",
                    "CopyTo", "IsReadOnly"},
    "IList": {"Count", "Add", "Clear", "Contains", "Remove", "IndexOf",
              "Insert", "RemoveAt", "IsReadOnly", "IsFixedSize"},
    "IDictionary": {"Count", "Add", "Clear", "ContainsKey", "Remove",
                    "Keys", "Values", "TryGetValue", "Contains"},
    "INotifyPropertyChanged": {"PropertyChanged"},
    "ICommand": {"CanExecute", "Execute", "CanExecuteChanged"},
    "IValueConverter": {"Convert", "ConvertBack"},
    "IMultiValueConverter": {"Convert", "ConvertBack"},
    "IComparer": {"Compare"},
    "IEqualityComparer": {"Equals", "GetHashCode"},
    "IComparable": {"CompareTo"},
    "IEquatable": {"Equals"},
}
CS_KEYWORDS = {"if", "for", "foreach", "while", "switch", "catch",
               "using", "lock", "return", "sizeof", "typeof", "checked",
               "unchecked", "fixed", "else", "do", "new", "base", "this"}


class EmbeddedScan(object):
    def __init__(self, index, where, code, line_offset):
        self.index = index
        self.where = where          # "tools/x.ps1"
        self.raw = code
        self.text, self.strings = blank_cs(code)
        self.string_at = dict(self.strings)
        self.line_offset = line_offset
        self.usings = []
        self.local_types = {}       # name -> TypeInfo (embedded-defined)
        self.var_types = {}         # var name -> TypeInfo (OMNIX)
        self.type_vars = {}         # var name -> TypeInfo (System.Type)
        self.checked_refs = []

    def line(self, pos):
        return self.line_offset + self.text.count("\n", 0, pos) + 1

    def fail(self, pos, message):
        err("%s:%d" % (self.where, self.line(pos)), message)

    def resolve_simple(self, name):
        """OMNIX type for a simple name via the block's usings, or
        None. Local embedded types shadow OMNIX names."""
        if name in self.local_types:
            return None
        cands = [t for t in self.index.by_name.get(name, [])
                 if t.namespace in self.usings and t.outer is None]
        if len(cands) == 1:
            return cands[0]
        if len(cands) > 1:
            # Ambiguous imports would not compile either; report the
            # first so member checks still run against something real.
            return cands[0]
        return None

    def resolve_dotted(self, dotted):
        """Resolve 'A.B.C' as (type, remaining_member_parts)."""
        if dotted.startswith("OMNIX."):
            info, rest = self.index.resolve_fq(dotted)
            return info, rest
        parts = dotted.split(".")
        info = self.resolve_simple(parts[0])
        if info is None:
            return None, parts
        rest = parts[1:]
        while rest and rest[0] in info.nested:
            info = info.nested[rest[0]]
            rest = rest[1:]
        return info, rest

    def check_type_public(self, pos, info, written):
        stats["checks"] += 1
        self.checked_refs.append(written)
        if info.visibility != "public" or \
                (info.outer is not None and
                 info.outer.visibility != "public"):
            self.fail(pos, "type %s is %s in src/ but the acceptance "
                      "script compiles as an external assembly and can "
                      "only see public types" % (info.fq, info.visibility))

    def check_call(self, pos, info, method, arity, written):
        stats["checks"] += 1
        self.checked_refs.append("%s.%s/%d" % (info.name, method, arity))
        ranges = self.index.method_ranges(info, method, public_only=True)
        if not ranges:
            any_ranges = self.index.method_ranges(info, method,
                                                  public_only=False)
            if any_ranges:
                self.fail(pos, "%s.%s exists in src/ only as non-public "
                          "(arity %s); the script's %d-argument call "
                          "cannot see it -- pass the public API's "
                          "arguments instead" %
                          (info.fq, method, fmt_ranges(any_ranges), arity))
            elif method in BCL_MEMBERS or \
                    self.index.bcl_member(info, method):
                pass
            else:
                self.fail(pos, "%s has no method %s in src/ (script "
                          "calls it with %d argument(s): %s)" %
                          (info.fq, method, arity, written))
            return
        if not arity_ok(arity, ranges):
            self.fail(pos, "%s.%s public overload(s) take %s "
                      "argument(s) in src/; script passes %d (%s)" %
                      (info.fq, method, fmt_ranges(ranges), arity, written))

    def check_member(self, pos, info, member, written):
        stats["checks"] += 1
        self.checked_refs.append("%s.%s" % (info.name, member))
        visibility = self.index.member_visibility(info, member)
        if visibility is None:
            if self.index.method_ranges(info, member, public_only=False):
                self.fail(pos, "%s.%s is a method in src/, not a "
                          "property/field (%s)" % (info.fq, member, written))
            elif member not in BCL_MEMBERS and \
                    not self.index.bcl_member(info, member):
                self.fail(pos, "%s has no property/field/enum member "
                          "%s in src/ (%s)" % (info.fq, member, written))
        elif visibility != "public":
            self.fail(pos, "%s.%s is %s in src/; the script compiles "
                      "as an external assembly and can only see public "
                      "members (%s)" % (info.fq, member, visibility, written))

    def check_ctor(self, pos, info, arity, written):
        stats["checks"] += 1
        self.checked_refs.append("new %s/%d" % (info.name, arity))
        public = [a for v, a in info.ctors if v == "public"]
        if not info.ctors:
            # Implicit parameterless ctor (class/struct without any
            # declared ctor; abstract classes cannot be constructed).
            if arity != 0:
                self.fail(pos, "%s declares no constructor in src/ "
                          "(only the implicit parameterless one); script "
                          "passes %d argument(s) (%s)" %
                          (info.fq, arity, written))
            return
        if not public:
            self.fail(pos, "%s has no public constructor in src/; "
                      "script constructs it with %d argument(s) (%s)" %
                      (info.fq, arity, written))
        elif not arity_ok(arity, public):
            self.fail(pos, "%s public constructor(s) take %s "
                      "argument(s) in src/; script passes %d (%s)" %
                      (info.fq, fmt_ranges(public), arity, written))

    # -- main entry ----------------------------------------------------
    def run(self):
        text = self.text
        for m in re.finditer(r"^\s*using\s+(?:static\s+)?([\w.]+)\s*;",
                             text, re.M):
            ns = m.group(1)
            self.usings.append(ns)
            if ns.startswith("OMNIX"):
                stats["checks"] += 1
                if ns not in self.index.namespaces:
                    self.fail(m.start(), "using %s; -- no such namespace "
                              "in src/" % ns)
        self.collect_local_types()
        self.collect_var_types()
        self.check_readonly_casts()
        self.check_reflection()
        self.check_constructions()
        self.check_calls_and_members()
        self.check_interface_impls()
        return self.checked_refs

    def collect_local_types(self):
        for m in TYPE_DECL.finditer(self.text):
            name = m.group("name")
            info = TypeInfo(name, "", m.group("kind"),
                            visibility_of(m.group("mods"), "class"))
            if m.group("bases"):
                for base in split_top(m.group("bases")):
                    bm = re.search(r"(%s)\s*(?:<.*>)?$" % IDENT,
                                   base.strip())
                    if bm:
                        info.bases.append(bm.group(1))
            brace = self.text.find("{", m.end())
            semi = self.text.find(";", m.end())
            if brace >= 0 and (semi < 0 or brace < semi):
                end = match_bracket(self.text, brace)
                index_members(self.index, info, self.text,
                              brace + 1, end - 1)
            # First definition wins; nested duplicates keep the outer.
            self.local_types.setdefault(name, info)

    def collect_var_types(self):
        """Track variable -> OMNIX type. A name reused with a
        different (or non-OMNIX) type anywhere in the block is
        poisoned and dropped: without real scope analysis, checking
        it would report the other scope's members as drift (the
        workspace harness reuses view/host/probe/client/c for
        unrelated types)."""
        text = self.text
        candidates = {}

        def offer(var, info):
            candidates.setdefault(var, set()).add(
                info.fq if info is not None else None)

        # Type var = / Type var; / Type var, / (Type var) parameters.
        decl = re.compile(
            r"\b(%s(?:\.%s)*)\s*(?:<[^;(){}]*>)?\s*(?:\[\])?\s+(%s)\s*"
            r"(?=[=;,\))])" % (IDENT, IDENT, IDENT))
        for m in decl.finditer(text):
            written, var = m.group(1), m.group(2)
            if written.split(".")[0] in CS_KEYWORDS:
                continue
            info, rest = self.resolve_dotted(written)
            if info is not None and not rest:
                offer(var, info)
            elif written[0].isupper() or written in (
                    "string", "int", "bool", "long", "double", "float",
                    "object", "var"):
                # Declared with a BCL/local type: poison the name.
                if written != "var":
                    offer(var, None)
        # var x = new Type(...) / var x = (Type)...
        for m in re.finditer(
                r"\bvar\s+(%s)\s*=\s*(?:new\s+(%s(?:\.%s)*)\s*(?:<[^;()]*>)?\s*\(|"
                r"\(\s*(%s(?:\.%s)*)\s*\))" % (IDENT, IDENT, IDENT, IDENT, IDENT),
                text):
            written = m.group(2) or m.group(3)
            info, rest = self.resolve_dotted(written)
            offer(m.group(1), info if info is not None and not rest
                  else None)
        for m in re.finditer(r"\bvar\s+(%s)\s*=(?!=)\s*(\S+)" % IDENT,
                             text):
            # var x = <method call / property / ...>: return type
            # unknown, so the name cannot be trusted in any scope.
            # (new/cast/typeof forms were offered precisely above.)
            if m.group(2) not in ("new", "typeof") and \
                    not m.group(2).startswith("("):
                offer(m.group(1), None)
        for var, types in candidates.items():
            if len(types) == 1:
                fq = next(iter(types))
                if fq is not None:
                    self.var_types[var] = self.index.by_fq[fq]
        # System.Type variables: var x = typeof(T); / = ...GetType("FQ")
        for m in re.finditer(
                r"\bvar\s+(%s)\s*=\s*typeof\(\s*(%s(?:\.%s)*)\s*\)"
                % (IDENT, IDENT, IDENT), text):
            info, rest = self.resolve_dotted(m.group(2))
            if info is not None and not rest:
                self.type_vars[m.group(1)] = info
        for start, value in self.strings:
            if not value.startswith("OMNIX."):
                continue
            stmt_start = max(text.rfind(";", 0, start),
                             text.rfind("{", 0, start),
                             text.rfind("}", 0, start))
            stmt = text[stmt_start:start]
            vm = re.search(r"\bvar\s+(%s)\s*=" % IDENT, stmt)
            if vm and "GetType(" in stmt:
                info, rest = self.resolve_dotted(value)
                if info is not None and not rest:
                    self.type_vars[vm.group(1)] = info

    def check_readonly_casts(self):
        """Flag `x.Member as IList<...>` / `(List<...>)x.Member` (and
        the method-call form) when Member is declared with a
        read-only collection type in src/. It compiles -- the cast
        target is an interface the runtime object may implement --
        then Add/indexer-set throws "Collection is read-only" when
        the product returns AsReadOnly()/a read-only wrapper, which
        is exactly how ProviderRegistry.All broke the privacy
        acceptance harness on CI. The fix is composing through the
        private backing field by reflection (the workspace harness
        pattern) or copying into a new list, never weakening the
        product's read-only view."""
        mutable = (r"(?:System\.Collections\.Generic\.)?"
                   r"(?:IList|ICollection|IDictionary|ISet|List|"
                   r"Dictionary|HashSet|SortedList|Queue|Stack)")
        patterns = [
            # expr.Member as IList<...>   /   expr.Method() as IList<...>
            re.compile(r"\b(?P<lhs>%s(?:\.%s)+)(?P<call>\s*\(\s*\))?"
                       r"\s+as\s+%s\s*<" % (IDENT, IDENT, mutable)),
            # (List<...>)expr.Member   /   (IList<...>)expr.Method()
            re.compile(r"\(\s*%s\s*<[^(){};]*>\s*\)\s*\(?\s*"
                       r"(?P<lhs>%s(?:\.%s)+)(?P<call>\s*\(\s*\))?"
                       % (mutable, IDENT, IDENT)),
        ]
        readonly = re.compile(
            r"\b(?:IReadOnlyList|IReadOnlyCollection|"
            r"IReadOnlyDictionary|IReadOnlySet|ReadOnlyCollection|"
            r"ReadOnlyDictionary)\s*<")
        for pat in patterns:
            for m in pat.finditer(self.text):
                parts = m.group("lhs").split(".")
                info = self.var_types.get(parts[0])
                if info is None:
                    info = self.resolve_simple(parts[0])
                if info is None:
                    continue
                # Walk intermediate members by their declared type.
                ok = True
                for member in parts[1:-1]:
                    declared = self.index.member_type(info, member)
                    if not declared:
                        ok = False
                        break
                    base = re.search(r"(%s)\s*(?:<.*>)?$" % IDENT,
                                     declared.strip())
                    nxt = self.resolve_simple(base.group(1)) \
                        if base else None
                    if nxt is None:
                        cands = self.index.by_name.get(
                            base.group(1), []) if base else []
                        nxt = cands[0] if len(cands) == 1 else None
                    if nxt is None:
                        ok = False
                        break
                    info = nxt
                if not ok:
                    continue
                member = parts[-1]
                if m.group("call"):
                    declared_types = self.index.method_return_types(
                        info, member)
                else:
                    declared = self.index.member_type(info, member)
                    declared_types = {declared} if declared else set()
                stats["checks"] += 1
                self.checked_refs.append(
                    "%s.%s (read-only cast)" % (info.name, member))
                for declared in declared_types:
                    if readonly.search(declared or ""):
                        self.fail(
                            m.start(),
                            "%s.%s is declared %s in src/ but the "
                            "script casts it to a mutable collection "
                            "(%s); mutating the read-only view throws "
                            "\"Collection is read-only\" at runtime "
                            "-- compose through the private backing "
                            "field by reflection or copy it instead"
                            % (info.fq, member, declared.strip(),
                               m.group(0).strip()))
                        break

    def check_reflection(self):
        text = self.text
        # Assembly.GetType("OMNIX...") existence / negative assertion.
        for start, value in self.strings:
            if not value.startswith("OMNIX."):
                continue
            before = text[max(0, start - 80):start]
            if "GetType(" not in before:
                continue
            stats["checks"] += 1
            self.checked_refs.append("GetType(%s)" % value)
            info, rest = self.index.resolve_fq(value)
            exists = info is not None and not rest
            # Negative form: GetType("...") == null
            close = match_bracket(text, text.rfind("(", 0, start))
            after = text[close:close + 20]
            negative = re.match(r"\s*==\s*null", after)
            if negative and exists:
                self.fail(start, "script asserts type %s must NOT exist "
                          "(GetType(...) == null) but it exists in src/"
                          % value)
            elif not negative and not exists:
                self.fail(start, "reflection GetType(\"%s\") -- no such "
                          "type in src/" % value)
        # typeof(T) existence/public.
        for m in re.finditer(r"\btypeof\(\s*(%s(?:\.%s)*)\s*\)"
                             % (IDENT, IDENT), text):
            written = m.group(1)
            info, rest = self.resolve_dotted(written)
            if info is not None and not rest:
                self.check_type_public(m.start(), info, written)
            elif written.startswith("OMNIX."):
                self.fail(m.start(), "typeof(%s) -- no such type in src/"
                          % written)
        # GetMethod/GetProperty/GetField/GetEvent("Name", ...)
        pat = re.compile(
            r"(?P<recv>typeof\(\s*(?P<ttype>%s(?:\.%s)*)\s*\)|"
            r"(?P<vtype>%s)\.GetType\(\)|(?P<typevar>%s))"
            r"\s*\.\s*(?P<kind>GetMethod|GetProperty|GetField|GetEvent)"
            r"\s*\(" % (IDENT, IDENT, IDENT, IDENT))
        for m in pat.finditer(text):
            info = None
            if m.group("ttype"):
                info, rest = self.resolve_dotted(m.group("ttype"))
                if rest:
                    info = None
            elif m.group("vtype") and m.group("vtype") in self.var_types:
                info = self.var_types[m.group("vtype")]
            elif m.group("typevar") and \
                    m.group("typevar") in self.type_vars:
                info = self.type_vars[m.group("typevar")]
            if info is None:
                continue
            open_paren = m.end() - 1
            close = match_bracket(text, open_paren)
            # First string literal inside the call is the member name.
            name = None
            for start, value in self.strings:
                if open_paren < start < close:
                    name = value
                    break
            if name is None:
                continue
            stats["checks"] += 1
            self.checked_refs.append("%s.%s(\"%s\")" %
                                     (info.name, m.group("kind"), name))
            exists = self.index.has_member_any(info, name)
            after = text[close:close + 20]
            negative = re.match(r"\s*==\s*null", after)
            if negative and exists:
                self.fail(m.start(), "script asserts %s.%s must NOT "
                          "exist (%s(...) == null) but it exists in src/"
                          % (info.fq, name, m.group("kind")))
            elif not negative and not exists:
                self.fail(m.start(), "reflection %s(\"%s\") on %s -- no "
                          "such member in src/" %
                          (m.group("kind"), name, info.fq))
            elif (not negative and m.group("kind") == "GetMethod" and
                  len(self.index.method_ranges(
                      info, name, public_only=False)) > 1 and
                  "new[]" not in text[open_paren:close] and
                  "Type[]" not in text[open_paren:close]):
                # Name-only GetMethod over overloads throws
                # AmbiguousMatchException at runtime (provider
                # diagnostics DetectModelsCoreAsync 3/4-arg).
                self.fail(m.start(), "reflection GetMethod(\"%s\") on %s "
                          "is ambiguous (%d overloads) -- pin parameter "
                          "types" % (name, info.fq,
                                     len(self.index.method_ranges(
                                         info, name,
                                         public_only=False))))

    def check_constructions(self):
        text = self.text
        for m in re.finditer(r"\bnew\s+(%s(?:\.%s)*)\s*(?:<[^;(){}]*>)?\s*(\(|{)"
                             % (IDENT, IDENT), text):
            written = m.group(1)
            info, rest = self.resolve_dotted(written)
            if info is None or rest:
                if written.startswith("OMNIX."):
                    self.fail(m.start(), "new %s -- no such type in src/"
                              % written)
                continue
            self.check_type_public(m.start(), info, written)
            if m.group(2) == "(":
                arity, close = call_arity(text, m.end() - 1)
                self.check_ctor(m.start(), info, arity,
                                "new %s(...)" % written)
                init_at = close
            else:
                self.check_ctor(m.start(), info, 0,
                                "new %s { ... }" % written)
                init_at = m.end() - 1
            # Object initializer: new T(...) { A = ..., B = ... }
            j = init_at
            while j < len(text) and text[j] in " \t\r\n":
                j += 1
            if j < len(text) and text[j] == "{":
                end = match_bracket(text, j)
                for part in split_top(text[j + 1:end - 1]):
                    im = re.match(r"\s*(%s)\s*=" % IDENT, part)
                    if im:
                        self.check_member(m.start(), info, im.group(1),
                                          "new %s { %s = ... }" %
                                          (written, im.group(1)))

    def check_calls_and_members(self):
        text = self.text
        # Dotted chains: A.B, A.B.C, optionally called.
        chain = re.compile(r"(?<![\w.])(%s(?:\.%s)+)(\s*(?:<[^;(){}]*>)?\s*\()?"
                           % (IDENT, IDENT))
        for m in chain.finditer(text):
            dotted = m.group(1)
            parts = dotted.split(".")
            if parts[0] in CS_KEYWORDS:
                continue
            # Skip using directives and namespace declarations.
            before = text[max(0, m.start() - 30):m.start()]
            if re.search(r"\b(using|namespace)\s+$", before):
                continue
            is_call = m.group(2) is not None
            # Static: longest type prefix + one member segment.
            info, rest = self.resolve_dotted(".".join(parts[:-1]))
            if info is not None and not rest:
                member = parts[-1]
                if is_call:
                    arity, _ = call_arity(text, m.end() - 1)
                    self.check_call(m.start(), info, member, arity, dotted)
                else:
                    self.check_member(m.start(), info, member, dotted)
                continue
            # FQ type with no member (declaration/cast/typeof position)
            info, rest = self.resolve_dotted(dotted)
            if info is not None and not rest and not is_call:
                self.check_type_public(m.start(), info, dotted)
                continue
            if dotted.startswith("OMNIX.") and not is_call:
                # OMNIX.* chain that resolves to nothing: either a
                # namespace (using/qualified namespace prefix) or drift.
                if dotted not in self.index.namespaces and \
                        not any(ns.startswith(dotted + ".")
                                for ns in self.index.namespaces):
                    self.fail(m.start(), "%s does not resolve to any "
                              "type/member in src/" % dotted)
                continue
            # Instance: var.Member / var.Method(...)
            if len(parts) == 2 and parts[0] in self.var_types:
                info = self.var_types[parts[0]]
                member = parts[1]
                if is_call:
                    arity, _ = call_arity(text, m.end() - 1)
                    self.check_call(m.start(), info, member, arity, dotted)
                else:
                    self.check_member(m.start(), info, member, dotted)

    def check_interface_impls(self):
        for name, local in self.local_types.items():
            for base_name in local.bases:
                info = self.resolve_simple(base_name)
                if info is None:
                    info, rest = self.resolve_dotted(base_name)
                    if rest:
                        info = None
                if info is None:
                    continue
                stats["checks"] += 1
                self.checked_refs.append("%s : %s" % (name, info.name))
                if info.kind == "interface":
                    for member, overloads in info.methods.items():
                        for visibility, arity in overloads:
                            got = local.methods.get(member, [])
                            if not any(arity_ok(arity[0], [a]) and
                                       a[0] <= arity[0]
                                       for _, a in got):
                                self.fail(0, "embedded class %s implements "
                                          "%s but does not implement %s "
                                          "with %s argument(s) -- the "
                                          "interface gained/changed a "
                                          "member" %
                                          (name, info.fq, member,
                                           fmt_ranges([arity])))
                    for member in info.members:
                        if member not in local.members and \
                                member not in local.methods:
                            self.fail(0, "embedded class %s implements %s "
                                      "but does not implement property "
                                      "%s" % (name, info.fq, member))
                # Overrides must exist on the base chain.
                for member, overloads in local.methods.items():
                    if not self.index.method_ranges(info, member,
                                                    public_only=False) and \
                            member not in BCL_MEMBERS:
                        # Only an error if the embedded method is an
                        # override; plain new methods are fine. The
                        # local index does not retain 'override', so
                        # check the raw text.
                        if re.search(r"\boverride\b[^;{}()]*\b%s\s*\("
                                     % re.escape(member), self.text):
                            self.fail(0, "embedded class %s overrides "
                                      "%s.%s which no longer exists in "
                                      "src/" % (name, info.fq, member))


# ---------------------------------------------------------------------------
# PowerShell-direct scan (outside embedded C# here-strings)
# ---------------------------------------------------------------------------

HERE_STRING = re.compile(r"@'\n(.*?)\n'@", re.S)


def ps_arg_count(text, open_paren):
    """Count PowerShell call arguments: comma-separated at depth 0.
    Also handles @(...) array literals (same counting)."""
    end = match_bracket(text, open_paren)
    inner = text[open_paren + 1:end - 1].strip()
    if not inner:
        return 0, end
    # PowerShell also separates some argument lists by whitespace only
    # in command position; method calls use commas. Count commas at
    # depth 0 via split_top but <> is not bracketed in PowerShell
    # (comparisons), so neutralise angle brackets first.
    inner = inner.replace("<", "(").replace(">", ")")
    return len([p for p in split_top(inner, count_angle=False) if p.strip()]), end


class PowerShellScan(object):
    def __init__(self, index, where, text):
        self.index = index
        self.where = where
        self.text = text
        self.var_types = {}       # $name -> TypeInfo
        self.checked_refs = []

    def line(self, pos):
        return self.text.count("\n", 0, pos) + 1

    def fail(self, pos, message):
        err("%s:%d" % (self.where, self.line(pos)), message)

    def check_call(self, pos, info, method, arity, written):
        stats["checks"] += 1
        self.checked_refs.append("%s.%s/%d" % (info.name, method, arity))
        ranges = self.index.method_ranges(info, method, public_only=True)
        if not ranges:
            if method not in BCL_MEMBERS and \
                    not self.index.bcl_member(info, method):
                self.fail(pos, "%s has no public method %s in src/ "
                          "(PowerShell calls it with %d argument(s): %s)"
                          % (info.fq, method, arity, written))
        elif not arity_ok(arity, ranges):
            self.fail(pos, "%s.%s public overload(s) take %s "
                      "argument(s) in src/; PowerShell passes %d (%s)"
                      % (info.fq, method, fmt_ranges(ranges), arity, written))

    def check_member(self, pos, info, member, written):
        stats["checks"] += 1
        self.checked_refs.append("%s.%s" % (info.name, member))
        visibility = self.index.member_visibility(info, member)
        if visibility is None:
            if member not in BCL_MEMBERS and \
                    not self.index.bcl_member(info, member) and not \
                    self.index.method_ranges(info, member,
                                             public_only=False):
                self.fail(pos, "%s has no property/field/enum member "
                          "%s in src/ (%s)" % (info.fq, member, written))
        elif visibility != "public":
            self.fail(pos, "%s.%s is %s in src/; PowerShell can only "
                      "see public members (%s)" %
                      (info.fq, member, visibility, written))

    def check_ctor(self, pos, info, arity, written):
        stats["checks"] += 1
        self.checked_refs.append("new %s/%d" % (info.name, arity))
        public = [a for v, a in info.ctors if v == "public"]
        if not info.ctors:
            if arity != 0:
                self.fail(pos, "%s declares no constructor in src/ "
                          "(only the implicit parameterless one); "
                          "PowerShell passes %d argument(s) (%s)" %
                          (info.fq, arity, written))
        elif not public:
            self.fail(pos, "%s has no public constructor in src/ (%s)"
                      % (info.fq, written))
        elif not arity_ok(arity, public):
            self.fail(pos, "%s public constructor(s) take %s "
                      "argument(s) in src/; PowerShell passes %d (%s)"
                      % (info.fq, fmt_ranges(public), arity, written))

    def resolve_fq_type(self, pos, fq, written):
        info, rest = self.index.resolve_fq(fq)
        if info is None or rest:
            self.fail(pos, "%s does not resolve to a type in src/ (%s)"
                      % (fq, written))
            return None
        stats["checks"] += 1
        self.checked_refs.append(fq)
        if info.visibility != "public":
            self.fail(pos, "type %s is %s in src/ but PowerShell can "
                      "only see public types (%s)" %
                      (fq, info.visibility, written))
        return info

    def run(self):
        text = self.text
        self.collect_new_object_vars()
        self.collect_function_param_types()
        # [OMNIX.Core.X]::Method(args) / ::Member
        for m in re.finditer(r"\[(OMNIX(?:\.%s)+)\]::(%s)(\s*\()?"
                             % (IDENT, IDENT), text):
            info = self.resolve_fq_type(m.start(), m.group(1), m.group(0))
            if info is None:
                continue
            if m.group(3):
                arity, _ = ps_arg_count(text, m.end() - 1)
                self.check_call(m.start(), info, m.group(2), arity,
                                m.group(0))
            else:
                self.check_member(m.start(), info, m.group(2), m.group(0))
        # Bare [OMNIX.Core.X] type literals / casts.
        for m in re.finditer(r"\[(OMNIX(?:\.%s)+)\](?!::)" % IDENT, text):
            self.resolve_fq_type(m.start(), m.group(1), m.group(0))
        # New-Object 'OMNIX.Core.X' [-ArgumentList @(...)]
        for m in re.finditer(
                r"New-Object\s+(?:-TypeName\s+)?['\"](OMNIX(?:\.%s)+)['\"]"
                r"(\s+-ArgumentList\s+(@\(|\())?" % IDENT, text):
            info = self.resolve_fq_type(m.start(), m.group(1), m.group(0))
            if info is None:
                continue
            if m.group(3):
                arity, _ = ps_arg_count(text, m.end() - 1)
            elif re.match(r"\s+-ArgumentList\s+\$", text[m.end():]):
                continue  # variable argument list: arity unknowable
            else:
                arity = 0
            self.check_ctor(m.start(), info, arity, m.group(0))
        # Helper-call form: New-Adapter 'OMNIX.Core.X' @(args) -- a
        # quoted OMNIX type name immediately followed by an argument
        # array is a constructor call through a local helper.
        for m in re.finditer(r"['\"](OMNIX(?:\.%s)+)['\"]\s+@\(" % IDENT,
                             text):
            info = self.resolve_fq_type(m.start(), m.group(1), m.group(0))
            if info is None:
                continue
            arity, _ = ps_arg_count(text, m.end() - 1)
            self.check_ctor(m.start(), info, arity, m.group(0))
        # $var.Method(args) / $var.Member for tracked variables.
        for m in re.finditer(r"\$(%s)\.(%s)(\s*\()?" % (IDENT, IDENT),
                             text):
            info = self.var_types.get(m.group(1))
            if info is None:
                continue
            if m.group(3):
                arity, _ = ps_arg_count(text, m.end() - 1)
                self.check_call(m.start(), info, m.group(2), arity,
                                m.group(0))
            else:
                self.check_member(m.start(), info, m.group(2), m.group(0))
        # $var.GetType().GetProperty('Name') reflection.
        for m in re.finditer(
                r"\$(%s)\.GetType\(\)\.(GetMethod|GetProperty|GetField)"
                r"\(\s*['\"](%s)['\"]" % (IDENT, IDENT), text):
            info = self.var_types.get(m.group(1))
            if info is None:
                continue
            stats["checks"] += 1
            self.checked_refs.append("%s.%s('%s')" %
                                     (info.name, m.group(2), m.group(3)))
            if not self.index.has_member_any(info, m.group(3)):
                self.fail(m.start(), "reflection %s('%s') on %s -- no "
                          "such member in src/" %
                          (m.group(2), m.group(3), info.fq))
        return self.checked_refs

    def collect_new_object_vars(self):
        text = self.text
        for m in re.finditer(
                r"\$(%s)\s*=\s*New-Object\s+(?:-TypeName\s+)?"
                r"['\"](OMNIX(?:\.%s)+)['\"]" % (IDENT, IDENT), text):
            info, rest = self.index.resolve_fq(m.group(2))
            if info is not None and not rest:
                self.var_types[m.group(1)] = info
        # $var = New-Adapter 'OMNIX...' @(...) helper form.
        for m in re.finditer(
                r"\$(%s)\s*=\s*%s\s+['\"](OMNIX(?:\.%s)+)['\"]\s+@\("
                % (IDENT, IDENT, IDENT), text):
            info, rest = self.index.resolve_fq(m.group(2))
            if info is not None and not rest:
                self.var_types[m.group(1)] = info
        # $var = [OMNIX.Core.X]::Method(...) -- return type unknown,
        # deliberately not tracked.

    def collect_function_param_types(self):
        """function F($a, $b) { ... $a.Method() } with call sites
        F $x $y where $x/$y have tracked types; also functions that
        return a tracked variable give their callers a type."""
        text = self.text
        functions = {}
        for m in re.finditer(r"function\s+(%s)\s*(?:\(([^)]*)\))?\s*\{"
                             % IDENT, text):
            params = []
            if m.group(2):
                for part in split_top(m.group(2)):
                    pm = re.search(r"\$(%s)" % IDENT, part)
                    if pm:
                        params.append(pm.group(1))
            body_end = match_bracket(text, m.end() - 1)
            functions[m.group(1)] = (params, text[m.end():body_end - 1],
                                     m.start())
        # Return types: return $tracked / return New-Object 'OMNIX...'
        return_types = {}
        for name, (params, body, _) in functions.items():
            rm = re.search(r"return\s+\$(%s)\b" % IDENT, body)
            if rm and rm.group(1) in self.var_types:
                return_types[name] = self.var_types[rm.group(1)]
            rm = re.search(r"return\s+New-Object\s+(?:-TypeName\s+)?"
                           r"['\"](OMNIX(?:\.%s)+)['\"]" % IDENT, body)
            if rm:
                info, rest = self.index.resolve_fq(rm.group(1))
                if info is not None and not rest:
                    return_types[name] = info
        for name, info in return_types.items():
            for m in re.finditer(r"\$(%s)\s*=\s*%s\b" % (IDENT, name),
                                 text):
                self.var_types.setdefault(m.group(1), info)
        # Parameter types from call sites (positional $var arguments).
        for name, (params, body, _) in functions.items():
            if not params:
                continue
            for m in re.finditer(r"(?<![\w$-])%s((?:\s+\$%s)+)"
                                 % (re.escape(name), IDENT), text):
                args = re.findall(r"\$(%s)" % IDENT, m.group(1))
                for param, arg in zip(params, args):
                    if arg in self.var_types and \
                            param not in self.var_types:
                        self.var_types[param] = self.var_types[arg]


# ---------------------------------------------------------------------------
# Driver
# ---------------------------------------------------------------------------

def scan_script(index, path):
    where = str(path.relative_to(ROOT))
    raw = path.read_text(encoding="utf-8-sig", errors="replace")
    refs = []
    # Embedded C# here-strings.
    masked = list(raw)
    for m in HERE_STRING.finditer(raw):
        code = m.group(1)
        if "using " in code or "class " in code:
            stats["embedded_blocks"] += 1
            line_offset = raw.count("\n", 0, m.start(1))
            scan = EmbeddedScan(index, where, code, line_offset)
            refs.extend(scan.run())
        for k in range(m.start(), m.end()):
            if masked[k] != "\n":
                masked[k] = " "
    ps = PowerShellScan(index, where, "".join(masked))
    refs.extend(ps.run())
    return refs


def run_gate(verbose=False):
    index = build_index()
    scripts = sorted((ROOT / "tools").glob("*.ps1")) + \
        sorted((ROOT / "build").glob("*.ps1"))
    for path in scripts:
        stats["scripts"] += 1
        before = len(errors)
        refs = scan_script(index, path)
        if verbose:
            print("%s: %d OMNIX reference(s) checked%s" %
                  (path.relative_to(ROOT), len(refs),
                   "" if len(errors) == before else
                   " (%d error(s))" % (len(errors) - before)))
            for ref in sorted(set(refs)):
                print("    %s" % ref)
    return index


def self_test():
    """Negative control: prove the gate catches the exact drift class
    that broke CI (token-less CompleteRequest), a renamed member, a
    missing interface implementation and a stale reflection name --
    and passes the corrected forms."""
    global errors, stats
    index = build_index()
    cases = [
        # (embedded C#, should_pass, label)
        ("using OMNIX.Core.Logging;\nclass H { void M() { "
         "RuntimeDiagnosticJournal.CompleteRequest(\"success\", 1, 0, true); } }",
         False, "token-less CompleteRequest (the CI break)"),
        ("using OMNIX.Core.Logging;\nclass H { void M() { "
         "string t = RuntimeDiagnosticJournal.BeginRequest(\"Excel\", true, 0, 0, false); "
         "RuntimeDiagnosticJournal.CompleteRequest(t, \"success\", 1, 0, true); "
         "RuntimeDiagnosticJournal.AbandonRequest(t, \"x\", null); } }",
         True, "token-carrying CompleteRequest/AbandonRequest"),
        ("using OMNIX.Core.Logging;\nclass H { void M() { "
         "RuntimeDiagnosticJournal.AbandonRequest(\"x\", null); } }",
         False, "token-less AbandonRequest"),
        ("using OMNIX.Core.Logging;\nclass H { void M() { "
         "var x = DiagnosticReport.NoSuchMethod(1); } }",
         False, "renamed/removed method"),
        ("using OMNIX.Core.Logging;\nclass H { void M() { "
         "var x = typeof(Logger).GetProperty(\"NoSuchProperty\"); } }",
         False, "stale reflection property name"),
        ("using OMNIX.Core.NoSuchNamespace;\nclass H { }",
         False, "removed namespace"),
        ("class H { void M() { var x = new OMNIX.Core.Agent.ExecutionPlan(1, 2); } }",
         False, "constructor arity drift"),
        ("using OMNIX.Core.AiGateway;\nclass H { void M() { "
         "var x = typeof(ProviderDiagnostics).GetMethod(\"DetectModelsCoreAsync\", "
         "System.Reflection.BindingFlags.Static | "
         "System.Reflection.BindingFlags.NonPublic); } }",
         False, "ambiguous name-only GetMethod over overloads"),
        ("using OMNIX.Core.AiGateway;\nclass H { void M() { "
         "var registry = new ProviderRegistry(); "
         "var mutable = registry.All as "
         "System.Collections.Generic.IList<IProviderAdapter>; "
         "mutable.Add(null); } }",
         False, "read-only All cast to IList (the CI break)"),
        ("using OMNIX.Core.AiGateway;\nclass H { void M() { "
         "var registry = new ProviderRegistry(); "
         "var mutable = (System.Collections.Generic.List"
         "<IProviderAdapter>)registry.All; mutable.Add(null); } }",
         False, "read-only All direct-cast to List"),
        ("using OMNIX.Core.AiGateway;\nclass H { void M() { "
         "var registry = new ProviderRegistry(); "
         "var mutable = (System.Collections.Generic.List"
         "<IProviderAdapter>)typeof(ProviderRegistry)"
         ".GetField(\"_providers\", System.Reflection.BindingFlags"
         ".NonPublic | System.Reflection.BindingFlags.Instance)"
         ".GetValue(registry); mutable.Add(null); "
         "var copy = new System.Collections.Generic.List"
         "<IProviderAdapter>(registry.All); } }",
         True, "backing-field composition + copy of read-only All"),
        ("using OMNIX.Core.AiGateway;\nusing System.Threading;\nclass H { void M() { "
         "var x = typeof(ProviderDiagnostics).GetMethod(\"DetectModelsCoreAsync\", "
         "System.Reflection.BindingFlags.Static | "
         "System.Reflection.BindingFlags.NonPublic, null, "
         "new[] { typeof(IProviderAdapter), typeof(ProviderCredentials), "
         "typeof(CancellationToken) }, null); } }",
         True, "parameter-type-pinned GetMethod"),
    ]
    failures = 0
    for code, should_pass, label in cases:
        errors = []
        stats = {"scripts": 0, "embedded_blocks": 0, "checks": 0}
        EmbeddedScan(index, "<self-test>", code, 0).run()
        passed = not errors
        ok = passed == should_pass
        if not ok:
            failures += 1
        print("self-test %-52s %s (gate %s)" %
              (label, "OK" if ok else "WRONG",
               "passed" if passed else "failed: " + errors[0]))
    # PowerShell-direct negative control.
    errors = []
    stats = {"scripts": 0, "embedded_blocks": 0, "checks": 0}
    PowerShellScan(index, "<self-test>",
                   "$p = New-Object -TypeName 'OMNIX.Core.Agent.ExecutionPlan' "
                   "-ArgumentList @(1,2)\n"
                   "[OMNIX.Core.Tools.ExcelTableBuilder]::Apply($a)\n").run()
    ok = len(errors) == 2
    if not ok:
        failures += 1
    print("self-test %-52s %s (gate %s)" %
          ("PowerShell ctor + static arity drift",
           "OK" if ok else "WRONG",
           "failed x%d" % len(errors) if errors else "passed"))
    errors = []
    if failures:
        print("check-acceptance-scripts self-test: %d case(s) WRONG"
              % failures, file=sys.stderr)
        return 1
    print("check-acceptance-scripts self-test: OK (%d cases)"
          % (len(cases) + 1))
    return 0


def main(argv):
    if "--self-test" in argv:
        return self_test()
    run_gate(verbose="--verbose" in argv)
    if errors:
        print("check-acceptance-scripts: %d acceptance-script API "
              "drift error(s) across %d script(s):" %
              (len(errors), stats["scripts"]), file=sys.stderr)
        for e in errors:
            print("  " + e, file=sys.stderr)
        return 1
    print("check-acceptance-scripts: OK (%d scripts, %d embedded C# "
          "blocks, %d OMNIX references checked against src/)" %
          (stats["scripts"], stats["embedded_blocks"], stats["checks"]))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
