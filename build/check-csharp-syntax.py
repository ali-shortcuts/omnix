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
import xml.etree.ElementTree as ET
import sys
import tempfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
# CS0501 (body-less method in a class) and CS0136 (local redeclared
# in nested scope) are semantic but csc emits them during this parse
# even without references, and both were union-splice damage that
# only failed Windows CI (v0.2 round 3). Zero false positives: the
# parse has no reference assemblies, so neither can be triggered by
# a missing WPF/COM type.
SYNTAX = re.compile(r"error (CS1\d{3}|CS0106|CS0111|CS0101|CS0501|CS0136)\b")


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


# --- Missing-using scan -------------------------------------------------
# The syntax parse above cannot see CS0246 (type not found): a split
# partial-class file that uses KeyEventArgs without
# `using System.Windows.Input;` parsed clean locally and only failed
# the Windows CI build (ChatView.HeroTools.cs, v0.2 round 2). This
# scan checks a curated map of WPF namespaces to type names: a type
# used in a strong position (declaration/parameter/new/is/as/typeof/
# cast/generic/array) or as a static qualifier (Type.Member), in a
# file that neither imports the namespace nor fully qualifies the
# use, fails the gate. Weak positions (member names, enum labels,
# object-initializer names) never fail. Types defined by the project
# itself are excluded. Verified zero false positives on the tree.
WPF_TYPES = {
    "System.Windows": """RoutedEventArgs RoutedEvent DependencyObject
        DependencyProperty DependencyPropertyChangedEventArgs
        FrameworkElement UIElement Window Application MessageBox
        Visibility Thickness CornerRadius GridLength
        ResourceDictionary Style Setter Trigger DataTemplate
        ControlTemplate Freezable SizeChangedEventArgs DragEventArgs
        SystemParameters Clipboard DragDrop HorizontalAlignment
        VerticalAlignment TextWrapping TextAlignment FontWeights
        FontStyles FlowDirection""",
    "System.Windows.Controls": """UserControl Button TextBox TextBlock
        Grid StackPanel DockPanel Canvas Border ScrollViewer ListBox
        ListView ComboBox CheckBox RadioButton Label ContentControl
        ItemsControl TabControl TabItem Menu MenuItem ContextMenu
        ToolTip ProgressBar Slider Image MediaElement RichTextBox
        PasswordBox Expander GroupBox Separator Viewbox WrapPanel
        DataGrid TreeView TreeViewItem HeaderedContentControl
        AccessText Frame Page InkCanvas DocumentViewer
        TextChangedEventArgs SelectionChangedEventArgs
        ScrollChangedEventArgs Orientation Dock ScrollBarVisibility
        VirtualizingStackPanel""",
    "System.Windows.Controls.Primitives": """ToggleButton Popup Thumb
        ScrollBar Selector ButtonBase RangeBase UniformGrid
        RepeatButton TickBar Track""",
    "System.Windows.Input": """KeyEventArgs MouseEventArgs
        MouseButtonEventArgs MouseWheelEventArgs Keyboard Key Cursors
        IInputElement KeyboardFocusChangedEventArgs
        TextCompositionEventArgs MouseButton ModifierKeys KeyGesture
        InputBinding CommandBinding RoutedCommand FocusManager
        TraversalRequest FocusNavigationDirection Mouse Cursor
        QueryCursorEventArgs CanExecuteRoutedEventArgs
        ExecutedRoutedEventArgs""",
    "System.Windows.Documents": """FlowDocument Paragraph Run Inline
        Block TextRange TextPointer Hyperlink Span Bold Italic
        Underline TextElement Adorner AdornerLayer""",
    "System.Windows.Media": """Brush SolidColorBrush Colors
        Brushes DrawingContext Visual ImageSource FontFamily
        Typeface GradientStop LinearGradientBrush RadialGradientBrush
        Transform ScaleTransform RotateTransform TranslateTransform
        Geometry PathGeometry EllipseGeometry RectangleGeometry
        LineGeometry StreamGeometry DrawingGroup RenderOptions
        TextOptions VisualTreeHelper HitTestResult""",
    "System.Windows.Media.Imaging": """BitmapImage BitmapSource
        BitmapFrame PngBitmapEncoder JpegBitmapEncoder
        RenderTargetBitmap BitmapEncoder BitmapDecoder""",
    "System.Windows.Media.Animation": """Storyboard DoubleAnimation
        ColorAnimation Timeline EasingFunctionBase
        QuadraticEase CubicEase""",
    "System.Windows.Automation": """AutomationProperties AutomationPeer
        AutomationElement InvokePattern ValuePattern SelectionPattern
        ExpandCollapsePattern TogglePattern ScrollPattern""",
    "System.Windows.Shapes": """Rectangle Ellipse Line Polygon
        Polyline Shape""",
    "System.Windows.Threading": """Dispatcher DispatcherTimer
        DispatcherPriority DispatcherObject DispatcherFrame
        DispatcherOperation""",
    "System.Windows.Data": """Binding BindingOperations
        CollectionViewSource IValueConverter IMultiValueConverter
        PropertyGroupDescription BindingMode UpdateSourceTrigger""",
    "System.Windows.Navigation": """NavigationService PageFunction
        NavigationWindow""",
    "System.Windows.Interop": """WindowInteropHelper HwndSource
        ComponentDispatcher InteropBitmap""",
}
# Static-qualifier uses that are really inherited members / fields.
MEDIUM_ALLOW = {"Dispatcher", "Application"}


def strip_comments_strings(text):
    """Blank comments, string and char literals (verbatim-aware),
    preserving length and newlines."""
    out = list(text)
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        two = text[i:i + 2]
        if two == "//":
            j = text.find("\n", i)
            j = n if j < 0 else j
            for k in range(i, j):
                out[k] = " "
            i = j
        elif two == "/*":
            j = text.find("*/", i + 2)
            j = n if j < 0 else j + 2
            for k in range(i, j):
                if out[k] != "\n":
                    out[k] = " "
            i = j
        elif c == "@" and text[i + 1:i + 2] == '"':
            j = i + 2
            while j < n:
                if text[j] == '"':
                    if text[j + 1:j + 2] == '"':
                        j += 2
                        continue
                    j += 1
                    break
                j += 1
            for k in range(i, min(j, n)):
                if out[k] != "\n":
                    out[k] = " "
            i = j
        elif c == '"' or (c == "$" and text[i + 1:i + 2] == '"'):
            j = i + 1 if c == '"' else i + 2
            while j < n and text[j] not in '"\n':
                if text[j] == "\\":
                    j += 1
                j += 1
            j = min(j + 1, n)
            for k in range(i, j):
                if out[k] != "\n":
                    out[k] = " "
            i = j
        elif c == "'":
            j = i + 1
            while j < n and text[j] not in "'\n":
                if text[j] == "\\":
                    j += 1
                j += 1
            if j < n and text[j] == "'":
                j += 1
                for k in range(i, j):
                    out[k] = " "
                i = j
            else:
                i += 1
        else:
            i += 1
    return "".join(out)


def _match_delim(text, start, open_ch, close_ch):
    depth = 0
    for j in range(start, len(text)):
        if text[j] == open_ch:
            depth += 1
        elif text[j] == close_ch:
            depth -= 1
            if depth == 0:
                return j
    return -1


# --- Static self-recursion scan ----------------------------------------
# Round 16 cache CountForHost computed its cache miss by calling
# CountForHost(host) with the identical argument: unbounded recursion,
# StackOverflowException in the Windows workspace-startup Prelude
# (OfficeReference.Search -> OfficeCapabilityRegistry.Search ->
# CountForHost -> itself; lock(Counts) is re-entrant on one thread so
# nothing stops it). The file is COM-adjacent and never compiles into
# the Linux test harness, so no local test could catch it. A static
# method calling itself with exactly its own parameter list can never
# make progress toward a base case on argument values (instance
# dispatcher re-posts and parser recursion on mutable state are the
# legitimate same-args shapes, hence static-only). Zero false
# positives on the tree when added.
STATIC_DECL = re.compile(
    r"(?m)^[ \t]*(?:public|private|protected|internal)?[ \t]*"
    r"(?:static[ \t]+(?:async[ \t]+|unsafe[ \t]+)?)"
    r"[\w<>\[\],\?\.]+\s+(\w+)\s*(?:<[^;{}()]*>)?\s*\(")


def static_self_recursion_errors(files):
    errors = []
    for rel in files:
        if not rel.startswith("src/"):
            continue
        text = strip_comments_strings(
            (ROOT / rel).read_text(encoding="utf-8", errors="replace"))
        for decl in STATIC_DECL.finditer(text):
            name = decl.group(1)
            paren = text.find("(", decl.start())
            close = _match_delim(text, paren, "(", ")")
            if close < 0:
                continue
            params = text[paren + 1:close]
            rest = text[close + 1:close + 80].lstrip()
            if not (rest.startswith("{") or rest.startswith("where")):
                continue
            brace = text.find("{", close)
            end = _match_delim(text, brace, "{", "}") if brace >= 0 else -1
            if end < 0:
                continue
            pnames = []
            for part in params.split(","):
                toks = re.findall(r"\w+", re.sub(r"=.*", "", part))
                if toks:
                    pnames.append(toks[-1])
            if not pnames:
                continue
            body = text[brace:end]
            for call in re.finditer(
                    r"(?<!new )(?<![\w.])" + name + r"\s*\(", body):
                cp = body.find("(", call.start())
                cc = _match_delim(body, cp, "(", ")")
                if cc < 0:
                    continue
                inner = body[cp + 1:cc].strip()
                args = [a.strip() for a in inner.split(",")] if inner else []
                if args == pnames:
                    line = text.count("\n", 0, brace + call.start()) + 1
                    errors.append(
                        "%s(%d): static %s calls itself with identical "
                        "arguments (unbounded recursion / stack overflow)"
                        % (rel, line, name))
    return errors


def missing_using_errors(files):
    type_ns = {}
    for ns, names in WPF_TYPES.items():
        for name in names.split():
            type_ns.setdefault(name, []).append(ns)
    texts = {}
    defined = set()
    for rel in files:
        raw = (ROOT / rel).read_text(encoding="utf-8", errors="replace")
        texts[rel] = strip_comments_strings(raw)
        defined.update(re.findall(
            r"\b(?:class|struct|enum|interface)\s+(\w+)", texts[rel]))
    errors = []
    for rel in files:
        if not rel.startswith("src/"):
            continue
        text = texts[rel]
        if text.count("{") != text.count("}"):
            errors.append("%s: stripped brace imbalance (%d/%d); "
                          "scanner or source is broken"
                          % (rel, text.count("{"), text.count("}")))
            continue
        imported = set(re.findall(
            r"^\s*using\s+(?:static\s+)?([\w.]+)\s*;",
            text, re.M))
        words = set(re.findall(r"\w+", text))
        for name, namespaces in sorted(type_ns.items()):
            if name in defined or name not in words:
                continue
            if any(ns in imported for ns in namespaces):
                continue
            strong = re.search(
                r"(?<![\w.])(?:new\s+|is\s+|as\s+|typeof\s*\(\s*"
                r"|<\s*)" + name + r"\b"
                r"|(?<![\w.])" + name +
                r"\s*(?:\[\]|\?)?\s+\w+\s*[,)=;{]"
                r"|(?<![\w.])" + name + r"\s*<", text)
            medium = None
            if not strong and name not in MEDIUM_ALLOW:
                medium = re.search(
                    r"(?<![\w.])" + name + r"\s*\.\s*\w", text)
            hit = strong or medium
            if hit:
                line = text.count("\n", 0, hit.start()) + 1
                errors.append(
                    "%s(%d): %s used without using %s;"
                    % (rel, line, name, " or ".join(namespaces)))
    return errors


def logredactor_replace_errors():
    """CodeQL cs/cleartext-storage taints every string.Replace return
    in LogRedactor (secret-form generation) and traced it to the log
    sink three rounds running. FormReplace slice-rebuild is the only
    allowed replacement there; ban .Replace( outright (comments and
    strings stripped first)."""
    rel = "src/OMNIX.Core/Logging/LogRedactor.cs"
    text = strip_comments_strings(
        (ROOT / rel).read_text(encoding="utf-8", errors="replace"))
    return ["%s(%d): string.Replace banned in LogRedactor "
            "(CodeQL cleartext taint); use FormReplace"
            % (rel, text.count("\n", 0, m.start()) + 1)
            for m in re.finditer(r"\.Replace\s*\(", text)]



def xaml_duplicate_resource_errors():
    """Duplicate implicit style / x:Key in ONE ResourceDictionary is a
    XamlParseException at view construction (round 11: two implicit
    Separator styles in Controls.xaml crashed ChatView on Windows CI;
    Linux never parses XAML). Same key in separate dictionaries
    (ContextMenu.Resources, merged dictionaries) is legal override,
    so scope is each ResourceDictionary / *.Resources element's
    direct children only."""
    errors = []
    xkey = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
    for path in sorted((ROOT / "src").rglob("*.xaml")):
        rel = str(path.relative_to(ROOT))
        try:
            root = ET.parse(path).getroot()
        except ET.ParseError as exc:
            errors.append("%s: XAML not well-formed: %s" % (rel, exc))
            continue
        for scope in root.iter():
            tag = scope.tag.rsplit("}", 1)[-1]
            if tag != "ResourceDictionary" and not tag.endswith(".Resources"):
                continue
            seen = {}
            for child in scope:
                ctag = child.tag.rsplit("}", 1)[-1]
                key = child.get(xkey) or child.get("x:Key")
                if key:
                    ident = "key " + key
                elif ctag == "Style" and child.get("TargetType"):
                    ident = "implicit style " + child.get("TargetType")
                else:
                    continue
                if ident in seen:
                    errors.append(
                        "%s: duplicate %s in one %s "
                        "(XamlParseException at runtime)"
                        % (rel, ident, tag))
                seen[ident] = True
    return errors

# --- Duplicate switch-case scan ---------------------------------------
# CS0152 splice class: the v0.2 integration spliced 31 restore-apply
# cases into PowerPointHostAdapter.ValidateRestoreShapeFields, which
# already had the same 31 labels (and RestoreShapeFields lost them).
# Reference-free csc never emits CS0152 (no constant folding without
# references), and the COM files never compile on Linux, so only a
# textual scan catches this before Windows CI. String/char literals
# are hashed to placeholders (duplicate string cases still detected,
# braces inside literals cannot break block matching); only simple
# constant labels at the switch body's top level count, so nested
# switches and pattern cases are ignored. Zero false positives on
# the tree (223 switches) when added.
_CASE_CONST = re.compile(
    r'^(?:"S[0-9a-f]+"|\'C[0-9a-f]+\'|-?\d[\w.]*'
    r'|[\w]+(?:\.[\w]+)*)$')


def _hash_literals(text):
    import hashlib
    out = []
    i, n = 0, len(text)
    while i < n:
        two = text[i:i + 2]
        if two == "//":
            j = text.find("\n", i)
            j = n if j < 0 else j
            out.append(" " * (j - i))
            i = j
        elif two == "/*":
            j = text.find("*/", i + 2)
            j = n if j < 0 else j + 2
            out.append("".join(
                "\n" if c == "\n" else " " for c in text[i:j]))
            i = j
        elif text[i] == "@" and text[i + 1:i + 2] == '"':
            j = i + 2
            while j < n:
                if text[j] == '"':
                    if text[j + 1:j + 2] == '"':
                        j += 2
                        continue
                    j += 1
                    break
                j += 1
            h = hashlib.md5(text[i:j].encode()).hexdigest()[:10]
            out.append('"S%s"' % h + " " * max(0, j - i - 13))
            i = j
        elif text[i] == '"' or (text[i] == "$"
                                and text[i + 1:i + 2] == '"'):
            j = i + 1 if text[i] == '"' else i + 2
            while j < n and text[j] not in '"\n':
                if text[j] == "\\":
                    j += 1
                j += 1
            j = min(j + 1, n)
            h = hashlib.md5(text[i:j].encode()).hexdigest()[:10]
            out.append('"S%s"' % h + " " * max(0, j - i - 13))
            i = j
        elif text[i] == "'":
            j = i + 1
            while j < n and text[j] not in "'\n":
                if text[j] == "\\":
                    j += 1
                j += 1
            if j < n and text[j] == "'":
                j += 1
                h = hashlib.md5(text[i:j].encode()).hexdigest()[:8]
                out.append("'C%s'" % h + " " * max(0, j - i - 11))
                i = j
            else:
                out.append(text[i])
                i += 1
        else:
            out.append(text[i])
            i += 1
    return "".join(out)


def duplicate_switch_case_errors(files):
    errors = []
    for rel in files:
        raw = (ROOT / rel).read_text(encoding="utf-8", errors="replace")
        if "switch" not in raw:
            continue
        text = _hash_literals(raw)
        for m in re.finditer(r"\bswitch\s*\(", text):
            paren = text.find("(", m.start())
            close = _match_delim(text, paren, "(", ")")
            if close < 0:
                continue
            brace = text.find("{", close)
            if brace < 0 or text[close + 1:brace].strip():
                continue
            end = _match_delim(text, brace, "{", "}")
            if end < 0:
                continue
            body = text[brace + 1:end]
            seen = set()
            depth = 0
            for cm in re.finditer(
                    r"[{}]|\bcase\s+([^:;{}]+):|\bdefault\s*:", body):
                tok = cm.group(0)
                if tok == "{":
                    depth += 1
                    continue
                if tok == "}":
                    depth -= 1
                    continue
                if depth != 0:
                    continue
                if tok.startswith("default"):
                    label = "default"
                else:
                    label = re.sub(r"\s+", "", cm.group(1))
                    if not _CASE_CONST.match(label):
                        continue
                if label in seen:
                    line = text.count(
                        "\n", 0, brace + 1 + cm.start()) + 1
                    errors.append(
                        "%s(%d): duplicate switch case label %s "
                        "(CS0152 splice class; reference-free csc "
                        "cannot see it)" % (rel, line, label))
                seen.add(label)
    return errors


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
    errors.extend(static_self_recursion_errors(files))
    errors.extend(duplicate_switch_case_errors(files))
    errors.extend(missing_using_errors(files))
    errors.extend(logredactor_replace_errors())
    errors.extend(xaml_duplicate_resource_errors())
    if errors:
        print("check-csharp-syntax: %d syntax/using error(s) in %d files:"
              % (len(errors), len(files)))
        for e in sorted(set(errors)):
            print("  " + e)
        return 1
    print("check-csharp-syntax: OK (%d .cs files parsed, plain + "
          "OMNIX_PURE_TEST, LangVersion 7.3; missing-using scan clean; "
          "CS0501/CS0136 splice scan clean; static self-recursion scan "
          "clean; duplicate switch-case scan clean; "
          "LogRedactor Replace ban clean; "
          "XAML duplicate-resource scan clean)"
          % len(files))
    return 0


if __name__ == "__main__":
    sys.exit(main())
