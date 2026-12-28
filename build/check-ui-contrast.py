#!/usr/bin/env python3
"""UI contrast gate: WCAG ratios for the Light/Dark theme palettes.

Text pairings that actually occur in the pane must reach 4.5:1
(normal text); control boundaries (C.Border) must reach 3:1
(WCAG 1.4.11 non-text contrast). Disabled-state opacity is exempt
under WCAG and not checked.

Light/Dark must define the same C.* keys, each with its B.* brush,
as plain #RRGGBB (an alpha/named colour would silently escape the
ratio math). HighContrast.xaml cannot be ratio-checked (its colours
are the user's SystemColors), so it is checked structurally: every
C.* key mapped to a SystemColors value, every B.* brush present —
a missing key would fall back to OMNIX purple/grey under forced
colours.
"""
import pathlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
THEMES = ROOT / "src/OMNIX.Core/Theming/Themes"


def palette(name, errors):
    text = (THEMES / name).read_text(encoding="utf-8")
    # Commented-out entries must not be ratio-checked (or mask the
    # real colour); duplicate x:Key throws at WPF load and the
    # dict silently kept only one.
    text = re.sub(r"<!--.*?-->", "", text, flags=re.S)
    for kind in ("Color", "SolidColorBrush"):
        keys = re.findall(rf'<{kind} x:Key="([CB]\.\w+)"', text)
        for key in sorted({k for k in keys if keys.count(k) > 1}):
            errors.append(f"{name}: duplicate {kind} x:Key {key!r} "
                          "(WPF load throws; palette dict masked it)")
    colors = {}
    for key, value in re.findall(r'<Color x:Key="C\.(\w+)">([^<]+)</Color>', text):
        if not re.fullmatch(r"#[0-9A-Fa-f]{6}", value.strip()):
            errors.append(f"{name}: C.{key} = {value!r} is not #RRGGBB "
                          "(alpha/named colours escape contrast checking)")
        else:
            colors[key] = value.strip()
    brushes = set(re.findall(r'<SolidColorBrush x:Key="B\.(\w+)"', text))
    # B.X must bind C.X: ratio math runs on C.* only, so swapping
    # B.Foreground to C.Background (invisible text) passed.
    bound = dict(re.findall(
        r'<SolidColorBrush x:Key="B\.(\w+)"[^>]*Color="\{DynamicResource C\.(\w+)\}"',
        text))
    for key in sorted(brushes):
        if bound.get(key) != key:
            errors.append(f"{name}: B.{key} binds "
                          f"{bound.get(key)!r}, not C.{key}")
    for key in sorted(set(colors) - brushes):
        errors.append(f"{name}: C.{key} has no B.{key} brush")
    for key in sorted(brushes - set(colors)):
        errors.append(f"{name}: B.{key} brush has no C.{key} colour")
    return colors


def luminance(hex_color):
    channels = [int(hex_color[i:i + 2], 16) / 255 for i in (1, 3, 5)]
    channels = [c / 12.92 if c <= 0.03928 else ((c + 0.055) / 1.055) ** 2.4
                for c in channels]
    return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2]


def ratio(fg, bg):
    hi, lo = sorted((luminance(fg), luminance(bg)), reverse=True)
    return (hi + 0.05) / (lo + 0.05)


# (foreground, background, minimum) pairings used by the views/bubbles.
TEXT_PAIRS = [
    ("Foreground", "Background"), ("Foreground", "Surface"),
    ("ForegroundDim", "Background"), ("ForegroundDim", "Surface"),
    ("ForegroundDim", "BubbleAi"), ("BubbleAiForeground", "BubbleAi"),
    ("Accent", "Background"), ("Accent", "Surface"), ("Accent", "BubbleAi"),
    ("AccentForeground", "Accent"),
    ("BubbleUserForeground", "BubbleUser"),
    ("Link", "Background"), ("Link", "Surface"), ("Link", "BubbleAi"),
    ("Danger", "Background"), ("Danger", "Surface"),
    ("Success", "Background"), ("Success", "Surface"), ("Success", "BubbleAi"),
    ("Foreground", "CodeBackground"), ("BubbleAiForeground", "Surface"),
    ("Foreground", "BubbleAi"), ("Danger", "BubbleAi"),
    ("ForegroundDim", "CodeBackground"),
    ("CodeKeyword", "CodeBackground"), ("CodeString", "CodeBackground"),
    ("CodeComment", "CodeBackground"), ("CodeNumber", "CodeBackground"),
    ("SelectionForeground", "Selection"),
    ("Danger", "CodeBackground"), ("Success", "CodeBackground"),
]
BORDER_PAIRS = [("Border", "Background"), ("Border", "Surface"),
                ("Border", "BubbleAi"), ("Border", "CodeBackground")]

errors = []

# Selection colour must come from the theme accent pair (checked
# above at >=4.5:1, High Contrast -> Highlight/HighlightText); a
# hardcoded hex/named SelectionBrush anywhere under Ui/ escapes
# both the ratio math and forced colours (was #007AFF, 3.28:1).
for path in sorted((ROOT / "src/OMNIX.Core/Ui").rglob("*")):
    if path.suffix not in (".xaml", ".cs"):
        continue
    text = path.read_text(encoding="utf-8")
    for m in re.finditer(r'Selection(?:Text)?Brush\s*=\s*"([^"]+)"', text):
        if "DynamicResource" not in m.group(1):
            errors.append(f"{path.relative_to(ROOT)}: hardcoded "
                          f"selection brush {m.group(1)!r}; use "
                          "{DynamicResource B.Accent/B.AccentForeground}")
    if re.search(r"SelectionBrush\s*=\s*new SolidColorBrush", text):
        errors.append(f"{path.relative_to(ROOT)}: hardcoded "
                      "SelectionBrush SolidColorBrush; use "
                      "SetResourceReference B.Accent")
# A text surface with NO SelectionBrush at all falls back to the
# default system-blue selection, escaping Dark/HC just as surely as a
# hardcoded one (InlineConfirmDetails, ReferenceText, the editable
# ComboBox part and the PasswordBox all shipped that way). Every
# TextBox/PasswordBox/RichTextBox in Ui XAML must carry the themed
# brush directly or through a named style that sets it.
def _style_selection_keys(text):
    keys = set()
    for m in re.finditer(
            r'<Style x:Key="([^"]+)"[^>]*>(.*?)</Style>', text, re.S):
        if 'Property="SelectionBrush"' in m.group(2):
            keys.add(m.group(1))
    return keys


_controls_text = (ROOT / "src/OMNIX.Core/Ui/Resources/Controls.xaml").read_text(
    encoding="utf-8")
_shared_selection_styles = _style_selection_keys(_controls_text)
for path in sorted((ROOT / "src/OMNIX.Core/Ui").rglob("*.xaml")):
    text = path.read_text(encoding="utf-8")
    selection_styles = _style_selection_keys(text) | _shared_selection_styles
    for m in re.finditer(r'<(TextBox|PasswordBox|RichTextBox)\b([^>]*)>', text):
        attrs = m.group(2)
        if 'SelectionBrush="{DynamicResource B.Accent}"' in attrs:
            continue
        style_m = re.search(r'Style="\{StaticResource ([^}]+)\}"', attrs)
        if style_m and style_m.group(1).strip() in selection_styles:
            continue
        name_m = re.search(r'x:Name="([^"]+)"', attrs)
        errors.append(
            f"{path.relative_to(ROOT)}: {m.group(1)} "
            f"{name_m.group(1) if name_m else '(unnamed)'} has "
            "no themed SelectionBrush (default system-blue selection "
            "escapes Dark/HighContrast)")

# Hover/pressed opacity fades TEXT toward the page background too:
# white-on-accent at 0.85 over Light Surface is 4.27:1, pressed 0.7
# is 3.19:1. Interactive opacity must stay >= 0.9 (4.68:1); the
# disabled state (0.45) is WCAG-exempt and allowed.
for path in sorted((ROOT / "src/OMNIX.Core/Ui").rglob("*")):
    if path.suffix not in (".xaml", ".cs"):
        continue
    text = path.read_text(encoding="utf-8")
    for m in re.finditer(
            r'Opacity(?:" Value="|Property,\s*)(0\.\d+)', text):
        line_start = text.rfind("\n", 0, m.start()) + 1
        if "IsEnabled" in text[line_start:m.start()]:
            continue  # disabled state, WCAG-exempt
        value = float(m.group(1))
        if value < 0.9 and abs(value - 0.45) > 1e-9:
            errors.append(
                f"{path.relative_to(ROOT)}: hover opacity {value} "
                "fades text below 4.5:1; keep interactive opacity "
                ">= 0.9 (disabled 0.45 exempt)")

palettes = {}
for theme in ("Light.xaml", "Dark.xaml"):
    palettes[theme] = palette(theme, errors)
    colors = palettes[theme]
    for fg, bg in TEXT_PAIRS:
        if fg not in colors or bg not in colors:
            errors.append(f"{theme}: missing colour for text pair {fg} on {bg}")
            continue
        value = ratio(colors[fg], colors[bg])
        if value < 4.5:
            errors.append(f"{theme}: text {fg} on {bg} = {value:.2f}:1 (< 4.5:1)")
    for fg, bg in BORDER_PAIRS:
        if fg not in colors or bg not in colors:
            errors.append(f"{theme}: missing colour for border pair {fg} on {bg}")
            continue
        value = ratio(colors[fg], colors[bg])
        if value < 3.0:
            errors.append(f"{theme}: border {fg} on {bg} = {value:.2f}:1 (< 3:1)")

light_keys = set(palettes["Light.xaml"])
dark_keys = set(palettes["Dark.xaml"])
if light_keys != dark_keys:
    errors.append(f"Light/Dark colour keys differ: "
                  f"light-only {sorted(light_keys - dark_keys)}, "
                  f"dark-only {sorted(dark_keys - light_keys)}")

# High Contrast: structural completeness against the Light key set.
hc_text = (THEMES / "HighContrast.xaml").read_text(encoding="utf-8")
# Documented object-element form only: <x:Static x:Key="C.X"
# Member="SystemColors.YColor"/>. The former <Color x:Static="..."/>
# attribute form is not a XAML directive; forbid it so it cannot return.
if 'x:Static="' in re.sub(r'<!--.*?-->', '', hc_text, flags=re.S):
    errors.append("HighContrast.xaml: x:Static= attribute form is not "
                  "valid XAML for a Color resource; use "
                  '<x:Static x:Key="C.X" Member="SystemColors.YColor"/>')
hc_colors = dict(re.findall(
    r'<x:Static x:Key="C\.(\w+)" Member="(SystemColors\.\w+Color)"', hc_text))
hc_brushes = dict(re.findall(
    r'<SolidColorBrush x:Key="B\.(\w+)" Color="\{DynamicResource '
    r'\{x:Static (SystemColors\.\w+ColorKey)\}\}"', hc_text))
for key in sorted(light_keys - set(hc_colors)):
    errors.append(f"HighContrast.xaml: C.{key} not mapped to a SystemColors value")
for key in sorted(set(hc_colors) - light_keys):
    errors.append(f"HighContrast.xaml: unknown C.{key}")
for key in sorted(light_keys - set(hc_brushes)):
    errors.append(f"HighContrast.xaml: missing live B.{key} brush "
                  "(must bind the SystemColors *ColorKey dynamic "
                  "resource, not a load-time snapshot)")
for key in sorted(set(hc_brushes) - light_keys):
    errors.append(f"HighContrast.xaml: unknown B.{key}")
# Brush and colour alias must name the same system colour, or the
# pane (brush) and dialogs (C.* snapshot) would disagree.
for key in sorted(set(hc_colors) & set(hc_brushes)):
    if hc_brushes[key] != hc_colors[key] + "Key":
        errors.append(f"HighContrast.xaml: B.{key} binds "
                      f"{hc_brushes[key]} but C.{key} aliases "
                      f"{hc_colors[key]}")

# Dual-ring keyboard focus invariant: outer ring is Foreground, inner
# ring is AccentForeground. Neither alone reaches 3:1 on every fill a
# button can sit on (Foreground-on-Accent is 2.17:1 in Dark,
# AccentForeground-on-Surface ~1.1:1); at least one ring must.
for theme in ("Light.xaml", "Dark.xaml"):
    colors = palettes[theme]
    for surface in ("Background", "Surface", "BubbleAi", "Accent",
                    "BubbleUser", "CodeBackground"):
        best = max(ratio(colors["Foreground"], colors[surface]),
                   ratio(colors["AccentForeground"], colors[surface]))
        if best < 3.0:
            errors.append(f"{theme}: dual focus ring on {surface} best "
                          f"{best:.2f}:1 (< 3:1)")
# Every button template that suppresses the default focus visual must
# draw the dual ring instead (focusRing element + trigger).
for rel in ("src/OMNIX.Core/Ui/Views/ChatView.xaml",
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml",
            "src/OMNIX.Core/Ui/Views/AboutView.xaml",
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml",
            "src/OMNIX.Core/Ui/FlatButton.cs"):
    text = (ROOT / rel).read_text(encoding="utf-8")
    if "focusRing" not in text or "B.AccentForeground" not in text:
        errors.append(f"{rel}: dual-ring focus (focusRing/B.AccentForeground) missing")
# GrayText is the disabled-text colour: normal dim text mapped to it
# can be near-invisible in some HC palettes.
if "GrayText" in re.sub(r"<!--.*?-->", "", hc_text, flags=re.S):
    errors.append("HighContrast.xaml: GrayText must not colour normal text "
                  "(use WindowText)")
# Theme/control XAML must be well-formed XML: a '--' inside a comment
# once made HighContrast.xaml unloadable, silently keeping Light/Dark
# colours under forced colours.
for xaml in sorted(THEMES.glob("*.xaml")) + [
        ROOT / "src/OMNIX.Core/Ui/Resources/Controls.xaml"]:
    try:
        ET.parse(xaml)
    except ET.ParseError as ex:
        errors.append(f"{xaml.name}: not well-formed XML ({ex}); "
                      "WPF would fail to load it")
# Themed scrollbar/tooltip + 24px targets live in Controls.xaml; the
# default WPF scrollbar/tooltip are light system chrome in Dark mode.
controls = (ROOT / "src/OMNIX.Core/Ui/Resources/Controls.xaml").read_text(
    encoding="utf-8")
for needle in ('TargetType="ScrollBar"', 'x:Name="PART_Track"',
               "ScrollBar.PageUpCommand", "ScrollBar.PageLeftCommand",
               'TargetType="ToolTip"'):
    if needle not in controls:
        errors.append(f"Controls.xaml missing {needle!r} (themed dark/HC chrome)")
for target in ("CheckBox", "RadioButton", "Slider"):
    block = re.search(rf'<Style TargetType="{target}">(.*?)</Style>',
                      controls, flags=re.S)
    if not block or 'MinHeight" Value="24"' not in block.group(1):
        errors.append(f"Controls.xaml: implicit {target} style needs "
                      "MinHeight 24 (WCAG target size)")

# Per-style focus: a file merely containing "focusRing" somewhere
# let ModeSegmentStyle ship a single near-invisible ring. Every
# style suppressing the default focus visual must draw BOTH rings
# (outer B.Foreground border + inner B.AccentForeground focusRing)
# inside its own block.
for rel in ("src/OMNIX.Core/Ui/Views/ChatView.xaml",
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml",
            "src/OMNIX.Core/Ui/Views/AboutView.xaml",
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml"):
    text = (ROOT / rel).read_text(encoding="utf-8")
    for m in re.finditer(r'<Style [^>]*x:Key="([^"]+)"[^>]*>(.*?)</Style>',
                         text, flags=re.S):
        key, block = m.group(1), m.group(2)
        if 'FocusVisualStyle" Value="{x:Null}"' not in block:
            continue
        if "focusRing" not in block or "B.AccentForeground" not in block \
                or "B.Foreground" not in block:
            errors.append(f"{rel}: style {key} suppresses focus visual "
                          "without the dual ring in its own template")
# Hardcoded colours in views/code escape theme + forced-colors:
# selection was #007AFF/White in five places, invisible to this gate.
for path in sorted((ROOT / "src/OMNIX.Core/Ui").rglob("*.xaml")) + \
        sorted((ROOT / "src/OMNIX.Core/Ui").rglob("*.cs")):
    text = re.sub(r"<!--.*?-->", "", path.read_text(encoding="utf-8"),
                  flags=re.S)
    text = re.sub(r"//.*", "", text)
    for hexcol in re.findall(r"#[0-9A-Fa-f]{6}\b", text):
        errors.append(f"{path.name}: hardcoded colour {hexcol} "
                      "(use a B.* theme brush; forced-colors)")
    for named in re.findall(
            r'(?:SelectionTextBrush|Foreground|Background|BorderBrush)'
            r'\s*=\s*"(White|Black)"', text):
        errors.append(f"{path.name}: hardcoded {named} brush "
                      "(use a B.* theme brush)")

if errors:
    print("UI CONTRAST GATE FAILED")
    for error in errors:
        print(" -", error)
    sys.exit(1)
print("UI contrast OK: text >= 4.5:1, borders >= 3:1 (Light + Dark), "
      "HighContrast maps every key to SystemColors.")
