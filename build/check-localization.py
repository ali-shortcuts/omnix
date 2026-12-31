#!/usr/bin/env python3
"""Localization gate: fa/en key parity + no hard-coded visible strings
(XAML or UI code-behind) + every referenced string key exists + the
embedded-resource wiring that localization depends on cannot regress.

Allowlisted literals: brand/host names, language names in their own language,
compatibility mode names, and the spec-mandated About page content.

Screen-reader names, ribbon labels, fa/en ternary literals and
defined-but-unreferenced keys were once warning-only known debt; they
are all localized/wired now and every category below is a hard error,
so the debt cannot silently return.
"""
import pathlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
X = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
ARABIC = re.compile(r"[\u0600-\u06FF]")

errors = []
warnings = []


def load(name):
    """Key -> value, failing on duplicate/missing keys (a plain dict would
    silently overwrite duplicates, which then crash Strings.LoadValues)."""
    tree = ET.parse(ROOT / "src/OMNIX.Core/Localization" / name)
    values = {}
    for el in tree.getroot():
        if not el.tag.endswith("}String"):
            errors.append(f"{name}: unexpected element {el.tag!r} (only sys:String entries are read)")
            continue
        key = el.get(X)
        if not key:
            errors.append(f"{name}: String entry without x:Key: {(el.text or '')!r}")
        elif key in values:
            errors.append(f"{name}: duplicate key {key}")
        else:
            values[key] = "".join(el.itertext())
    return values


en = load("Strings-en.xml")
fa = load("Strings-fa.xml")

# Brand names legitimately identical / non-Persian in both languages.
IDENTICAL_OK = {"S.Ribbon.TabLabel", "S.Ribbon.TabKeytip"}
for key in sorted(set(en) | set(fa)):
    if key not in en:
        errors.append(f"missing en: {key}")
        continue
    if key not in fa:
        errors.append(f"missing fa: {key}")
        continue
    if not en[key].strip() or not fa[key].strip():
        errors.append(f"empty value: {key}")
    # Bidi/format controls in a table value would visually
    # reverse UI text; only ZWNJ/ZWJ are legitimate here.
    for lang, table in (("en", en), ("fa", fa)):
        bad = [hex(ord(c)) for c in table[key]
               if ord(c) in range(0x202A, 0x202F)
               or ord(c) in range(0x2066, 0x2070)
               or ord(c) in (0x200E, 0x200F, 0xFEFF)]
        if bad:
            errors.append(f"{lang} value has bidi controls {bad}: {key}")
        # Malformed format items crash string.Format at runtime;
        # parity alone never validated the shape. Escaped {{ }}
        # are literals, not placeholders.
        stripped = table[key].replace("{{", "").replace("}}", "")
        for item in re.findall(r"\{[^}]*\}|[{}]", stripped):
            if not re.fullmatch(r"\{\d+(,-?\d+)?(:[^}]*)?\}", item):
                errors.append(
                    f"{lang} value has malformed placeholder {item!r}: {key}")
    # string.Format placeholders must match, or one language crashes /
    # drops an argument at runtime.
    # Escaped {{0}} is literal text, not a placeholder: comparing
    # unstripped made en="{{0}}" vs fa="{0}" compare equal while
    # fa alone needed a Format argument. Index gaps ({1} only)
    # crash string.Format with the natural argument count.
    def placeholders(value):
        return sorted(re.findall(r"\{(\d+)[^}]*\}",
                                 value.replace("{{", "").replace("}}", "")))
    if placeholders(en[key]) != placeholders(fa[key]):
        errors.append(f"placeholder mismatch (escaped-aware): {key}: en={en[key]!r} fa={fa[key]!r}")
    for lang, table in (("en", en), ("fa", fa)):
        idx = sorted({int(i) for i in placeholders(table[key])})
        if idx and idx != list(range(max(idx) + 1)):
            errors.append(f"{lang} placeholder index gap {idx}: {key}")
    if key not in IDENTICAL_OK:
        if en[key] == fa[key]:
            errors.append(f"fa identical to en (untranslated?): {key}: {en[key]!r}")
        elif not ARABIC.search(fa[key]):
            errors.append(f"fa value has no Persian text: {key}: {fa[key]!r}")
    if ARABIC.search(en[key]):
        errors.append(f"en value contains Persian text: {key}: {en[key]!r}")
    # Persian UI writes Persian digits; a fixed Latin-digit count in the
    # fa table (65,536) is a half-localized leak. Placeholders (filled
    # with LocalizeDigits output) and HTTP status codes are exempt.
    fa_fixed = re.sub(r"\{\d+[^}]*\}|HTTP \d+|UTF-8", "", fa[key])
    if re.search(r"[0-9]", fa_fixed):
        errors.append(f"fa value has Latin digits (use Persian digits): "
                      f"{key}: {fa[key]!r}")
    # Dari terminology stays one spelling: کمپیوتر / ارائه‌دهنده, never
    # the Iranian کامپیوتر or the loanword پرووایدر mixed into the table.
    for banned in ("کامپیوتر", "پرووایدر"):
        if banned in fa[key]:
            errors.append(f"fa value uses non-Dari term {banned}: {key}: {fa[key]!r}")
    # "{0} models" renders "1 models"; count strings must be
    # plural-neutral, except S.Settings.ModelsFound whose singular
    # S.Settings.ModelFound covers count 1 ("33 models" style is spec).
    if key != "S.Settings.ModelsFound" and (
            re.search(r"\{\d+\}\s+[A-Za-z]{3,}s\b", en[key]) or
            # "{0} more chats" evaded the direct-plural check above
            # and rendered "1 more chats" at exactly cap+1.
            re.search(r"\{\d+\}\s+more\s+[A-Za-z]{3,}s\b", en[key]) or
            # "{0} new messages" evaded both forms above.
            re.search(r"\{\d+\}\s+[A-Za-z]+\s+[A-Za-z]{3,}s\b",
                      en[key])):
        errors.append(f"en count string not plural-neutral: {key}: {en[key]!r}")
    # User-visible versions are exactly two numbers (v0.3, never v0.3.0).
    for lang, table in (("en", en), ("fa", fa)):
        if re.search(r"v\d+\.\d+\.\d+", table[key]):
            errors.append(f"{lang} value has three-number version: {key}: {table[key]!r}")

# README is English-only (Ali's rule) with two-number versions.
readme = (ROOT / "README.md").read_text(encoding="utf-8")
if ARABIC.search(readme):
    errors.append("README.md contains Persian/Arabic text (English-only rule)")
if re.search(r"v\d+\.\d+\.\d+", readme):
    errors.append("README.md contains a three-number version (v0.3.0 form)")

ALLOW = {
    "OMNIX", "v0.3", "Excel", "Word", "PowerPoint", "English", "فارسی",
    # About page: fixed content mandated by spec Section 8.
    "Powered by Mr Ali", "Email", "Telegram", "Telegram Channel", "Facebook",
    "TikTok", "Instagram", "YouTube", "Ali.hekmati2026@gmail.com",
    "AliShortcuts", "ali-shortcuts",
}
# All XAML, not just Views: Controls/Icons/Themes could gain literals too.
for view in sorted((ROOT / "src").rglob("*.xaml")):
    # Well-formed XML or WPF cannot load it at all (a '--' inside a
    # comment once silently disabled the High Contrast theme).
    try:
        ET.parse(view)
    except ET.ParseError as ex:
        errors.append(f"{view.name}: not well-formed XML ({ex})")
    text = view.read_text(encoding="utf-8")
    for attr, value in re.findall(r'(Text|Content|ToolTip|Header|Title|Watermark|PlaceholderText|StringFormat)\s*=\s*["\']([^"\'{]{2,})["\']', text):
        if value in ALLOW or value.startswith("@") or value.startswith("Created and developed by Mr Ali"):
            continue
        errors.append(f"hard-coded {attr} in {view.name}: {value!r}")
    # Element inner text, e.g. <TextBlock>Hello</TextBlock> (themes hold
    # colour literals, which are not visible strings).
    if "Themes" not in view.parts:
        for value in re.findall(r">([^<>{}]{2,})<", text):
            value = value.strip()
            if value and re.search(r"[A-Za-z\u0600-\u06FF]{2,}", value) and value not in ALLOW:
                errors.append(f"hard-coded inner text in {view.name}: {value!r}")
    # Screen-reader names/help text must be DynamicResource (brand
    # names in ALLOW stay literal, identical in fa/en).
    for attr in ("Name", "HelpText"):
        for value in re.findall(rf'AutomationProperties\.{attr}="([^"{{]{{2,}})"', text):
            if value not in ALLOW:
                errors.append(f"AutomationProperties.{attr} not localized in {view.name}: {value!r}")

# Code-behind: visible text must come from Strings.T / DynamicResource in the
# selected language, never a hard-coded literal (fa/en ternaries and symbols
# like "⧉"/"✓" are fine; brand names in concatenations are not matched).
CODE_PATTERNS = [
    re.compile(r'\.(?:Text|Content|ToolTip|Header|Title)\s*\+?=\s*"([^"]*(?:[A-Za-z]{2,}|[\u0600-\u06FF]{2,})[^"]*)"'),
    re.compile(r'\b(?:ShowError|SetStatus|MakeButton)\("([^"]*[A-Za-z]{2,}[^"]*)"'),
    # Object-initializer form: new Button { Content = "Save" }
    re.compile(r'(?:^|[{,]\s*)(?:Text|Content|ToolTip|Header|Title)\s*=\s*"([^"]*[A-Za-z]{2,}[^"]*)"'),
    re.compile(r'MessageBox\.Show\("([^"]*[A-Za-z]{2,}[^"]*)"'),
]
for source in sorted((ROOT / "src/OMNIX.Core/Ui").rglob("*.cs")):
    text = source.read_text(encoding="utf-8")
    for pattern in CODE_PATTERNS:
        for value in pattern.findall(text):
            errors.append(f"hard-coded visible string in {source.name}: {value!r}")
    for value in re.findall(r'Set(?:Name|HelpText)\([^,]+,\s*"([^"]+)"\)', text):
        errors.append(f"AutomationProperties.SetName/SetHelpText not localized in {source.name}: {value!r}")
    for value in re.findall(r'string\.Format\("([^"]*[A-Za-z]{2,}[^"]*)"', text):
        errors.append(f"hard-coded string.Format literal in {source.name}: {value!r}")
    ternaries = len(re.findall(r'\?\s*"[^"]*[\u0600-\u06FF][^"]*"\s*:\s*"', text))
    # En-first ternary (fa ? "Save" : "ذخیره") evaded the fa-first
    # pattern above; interpolated $"Save {x}" evaded CODE_PATTERNS.
    ternaries += len(re.findall(
        r'\?\s*"[A-Za-z][^"]*"\s*:\s*"[^"]*[\u0600-\u06FF]', text))
    for value in re.findall(r'\$"(?:[A-Za-z]{2,}[^"{}]*)\{', text):
        errors.append(f"hard-coded interpolated visible string in {source.name}: {value!r}")
    if ternaries:
        errors.append(
            f"{source.name}: {ternaries} fa/en ternary literal(s) bypass the dictionaries")

# Every key referenced from code/XAML must exist in both dictionaries
# (parity above then guarantees fa+en), so a typo cannot fall back silently.
# Any "S.…"/"Err.…" literal counts, not just Strings.T(...): key tables,
# SetResourceReference and Strings.IsStringsDictionary's probe key included.
referenced = set()
for source in sorted((ROOT / "src").rglob("*.cs")):
    code = source.read_text(encoding="utf-8", errors="ignore")
    code = re.sub(r"/\*.*?\*/", "", code, flags=re.S)
    code = re.sub(r"//.*", "", code)
    referenced |= set(re.findall(r'"((?:S|Err)\.[A-Za-z0-9_.]+)"', code))
for view in sorted((ROOT / "src").rglob("*.xaml")):
    referenced |= set(re.findall(r"(?:Dynamic|Static)Resource ((?:S|Err)\.[A-Za-z0-9_.]+)",
                                 view.read_text(encoding="utf-8")))
# ActivityLabels phase keys live in its BuiltIn fa/en
# switch only (no XML key-count churn, by design): a
# referenced key with a BuiltIn case is defined, not
# missing. Without this the gate failed on the 11
# BuiltIn-only keys and trained everyone to ignore it.
activity = (ROOT / "src/OMNIX.Core/Localization"
            / "ActivityLabels.cs").read_text(encoding="utf-8")
builtin_keys = set(re.findall(
    r'case "((?:S|Err)\.[A-Za-z0-9_.]+)":', activity))
for key in sorted(referenced - set(en) - builtin_keys):
    errors.append(f"referenced key missing from dictionaries: {key}")
for key in sorted(set(en) - referenced):
    errors.append(f"defined but never referenced: {key}")

# --- Embedded-resource wiring traps -------------------------------------
# Strings-*.xml must stay EmbeddedResource (parsed as raw XML by
# Strings.LoadValues) with the exact LogicalName it looks up and
# WithCulture=false: as Page it would BAML-compile away, and named
# Strings.fa.xml MSBuild AssignCulture would move it to a satellite
# assembly — both made localization vanish at runtime in the past.
MSBUILD = "{http://schemas.microsoft.com/developer/msbuild/2003}"
CULTURE_FILE = re.compile(r"\.[a-z]{2}(-[A-Za-z]{2,4})?\.[^.]+$")


def project_items(path):
    """(kind, include, {metadata: text}) for every item in a csproj."""
    items = []
    for el in ET.parse(path).getroot().iter():
        include = el.get("Include")
        if include:
            items.append((el.tag.replace(MSBUILD, ""), include,
                          {c.tag.replace(MSBUILD, ""): (c.text or "") for c in el}))
    return items


core_items = project_items(ROOT / "src/OMNIX.Core/OMNIX.Core.csproj")
for lang in ("en", "fa"):
    include = f"Localization\\Strings-{lang}.xml"
    matches = [(kind, meta) for kind, inc, meta in core_items if inc == include]
    if len(matches) != 1 or matches[0][0] != "EmbeddedResource":
        errors.append(f"OMNIX.Core.csproj: {include} must be exactly one EmbeddedResource, got {matches}")
    else:
        meta = matches[0][1]
        if meta.get("LogicalName") != f"OMNIX.Core.Localization.Strings-{lang}.xml":
            errors.append(f"OMNIX.Core.csproj: {include} LogicalName must be "
                          f"OMNIX.Core.Localization.Strings-{lang}.xml, got {meta.get('LogicalName')!r}")
        if meta.get("WithCulture", "").lower() != "false":
            errors.append(f"OMNIX.Core.csproj: {include} needs <WithCulture>false</WithCulture> "
                          "so AssignCulture cannot satellite it")

for proj in sorted((ROOT / "src").rglob("*.csproj")) + sorted((ROOT / "tests").rglob("*.csproj")):
    for kind, include, meta in project_items(proj):
        if kind in ("EmbeddedResource", "Page", "Resource") and \
                CULTURE_FILE.search(include.replace("\\", "/").rsplit("/", 1)[-1]) and \
                meta.get("WithCulture", "").lower() != "false":
            errors.append(f"{proj.name}: {kind} {include} looks culture-suffixed; "
                          "AssignCulture would move it to a satellite assembly "
                          "(rename with a hyphen or add <WithCulture>false</WithCulture>)")

# Ribbon XML manifest names are pinned by LogicalName (the lookup in each
# host's OmnixRibbon.cs hard-codes them); without it the name derives from
# RootNamespace and a rename silently drops the ribbon.
for host in ("Excel", "Word", "PowerPoint"):
    items = project_items(ROOT / f"src/OMNIX.{host}/OMNIX.{host}.csproj")
    matches = [meta for kind, inc, meta in items
               if kind == "EmbeddedResource" and inc == "OmnixRibbon.xml"]
    if len(matches) != 1 or matches[0].get("LogicalName") != f"OMNIX.{host}.OmnixRibbon.xml":
        errors.append(f"OMNIX.{host}.csproj: OmnixRibbon.xml needs "
                      f"<LogicalName>OMNIX.{host}.OmnixRibbon.xml</LogicalName>, got {matches}")
    # Ribbon text must come from getLabel/getScreentip/getSupertip
    # callbacks over the fa/en dictionaries, invalidated on a language
    # switch — never a hard-coded label/screentip/supertip literal.
    ribbon = (ROOT / f"src/OMNIX.{host}/OmnixRibbon.xml").read_text(encoding="utf-8")
    for attr, value in re.findall(r'(label|screentip|supertip|keytip)="([^"]+)"', ribbon):
        errors.append(f"OMNIX.{host} ribbon {attr} not localized: {value!r}")
    for callback in ("GetLabel", "GetScreentip", "GetSupertip", "GetKeytip"):
        if f'get{callback[3:]}="{callback}"' not in ribbon:
            errors.append(f"OMNIX.{host} ribbon XML missing {callback} callback")
    # Tab + both buttons carry a localized keytip (fa letters, not the
    # static Latin W/S the XML once pinned).
    if ribbon.count('getKeytip="GetKeytip"') != 3:
        errors.append(f"OMNIX.{host} ribbon: tab and both buttons need getKeytip")
    # Large buttons with no image render a blank icon area in Office.
    if ribbon.count('getImage="GetImage"') != 2:
        errors.append(f"OMNIX.{host} ribbon: both large buttons need getImage")
    ribbon_cs = (ROOT / f"src/OMNIX.{host}/OmnixRibbon.cs").read_text(encoding="utf-8")
    for needle in ("public string GetLabel(", "public string GetScreentip(",
                   "public string GetSupertip(", "public string GetKeytip(",
                   "RibbonLabels.KeytipKeyFor", "RibbonLabels.",
                   "Strings.LanguageChanged +=", "_ribbonUi.Invalidate()"):
        if needle not in ribbon_cs:
            errors.append(f"OMNIX.{host} OmnixRibbon.cs missing {needle!r} "
                          "(localized ribbon + immediate language switch)")

# Every pack://…;component/<path> URI must target a Page item in Core
# (BAML); a Resource/EmbeddedResource entry would not resolve the same way.
page_includes = {inc.replace("\\", "/") for kind, inc, _ in core_items if kind == "Page"}
for source in sorted((ROOT / "src").rglob("*.xaml")) + sorted((ROOT / "src").rglob("*.cs")):
    for uri in re.findall(r"pack://application:,,,/OMNIX\.Core;component/([A-Za-z0-9_./-]+)",
                          source.read_text(encoding="utf-8", errors="ignore")):
        if uri not in page_includes:
            errors.append(f"{source.name}: pack URI {uri} is not a Page item in OMNIX.Core.csproj")

# Dialogs must load the effective theme themselves: the pane theme is
# merged per-view, so Application-resource lookup left every dialog
# light-themed (white/black fallbacks) in Dark mode.
dialogs = (ROOT / "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs").read_text(encoding="utf-8")
for needle in ("EffectiveThemeUri", "MergedDictionaries.Add(_theme)"):
    if needle not in dialogs:
        errors.append(f"OmnixDialogs.cs missing {needle!r} (dark-mode dialog theme)")

# About link cards must stay real Buttons (UIA Invoke + native
# Space/Enter), never focusable Borders with a KeyDown shim.
about = (ROOT / "src/OMNIX.Core/Ui/Views/AboutView.xaml").read_text(encoding="utf-8")
if 'TargetType="Button"' not in about or "LinkCard_KeyDown" in about:
    errors.append("AboutView link cards must be Buttons, not focusable Borders")

# Theme/RTL contract the string checks cannot see: all three themes
# carry the same brush keys, Dark chat background stays pure black
# (Ali), and the ComboBox chevron keeps its RTL flip trigger.
theme_keys = {}
for theme in ("Dark", "Light", "HighContrast"):
    theme_path = ROOT / f"src/OMNIX.Core/Theming/Themes/{theme}.xaml"
    theme_keys[theme] = set(re.findall(r'x:Key="([^"]+)"',
                                       theme_path.read_text(encoding="utf-8")))
if len({frozenset(v) for v in theme_keys.values()}) != 1:
    errors.append(f"theme key parity broken: "
                  f"{ {k: len(v) for k, v in theme_keys.items()} }")
dark = (ROOT / "src/OMNIX.Core/Theming/Themes/Dark.xaml").read_text(encoding="utf-8")
if 'C.Background">#000000' not in dark:
    errors.append("Dark theme C.Background must stay #000000 (black chat)")
controls = (ROOT / "src/OMNIX.Core/Ui/Resources/Controls.xaml").read_text(encoding="utf-8")
if 'Property="FlowDirection" Value="RightToLeft"' not in controls:
    errors.append("Controls.xaml lost the ComboBox RTL chevron trigger")
# A placeholder key bound via DynamicResource renders literal {0}.
placeholder_keys = {k for k, v in en.items() if re.search(r"\{\d+", v)}
for view in sorted((ROOT / "src").rglob("*.xaml")):
    for key in re.findall(r"(?:Dynamic|Static)Resource ((?:S|Err)\.[A-Za-z0-9_.]+)",
                          view.read_text(encoding="utf-8")):
        if key in placeholder_keys:
            errors.append(f"{view.name}: placeholder key {key} bound in XAML "
                          "would render literal {0}")

if warnings:
    print(f"Localization warnings ({len(warnings)}):")
    for w in warnings:
        print(" ~", w)
if errors:
    print("LOCALIZATION GATE FAILED")
    for e in errors:
        print(" -", e)
    sys.exit(1)
print(f"Localization OK: {len(en)} keys fa+en, no hard-coded visible strings.")
