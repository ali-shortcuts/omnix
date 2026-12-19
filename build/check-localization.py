#!/usr/bin/env python3
"""Localization gate: fa/en key parity + no hard-coded visible strings
(XAML or UI code-behind) + every referenced string key exists.

Allowlisted literals: brand/host names, language names in their own language,
compatibility mode names, and the spec-mandated About page content.
"""
import pathlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
X = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"

def load(name):
    tree = ET.parse(ROOT / "src/OMNIX.Core/Localization" / name)
    return {el.get(X): (el.text or "") for el in tree.getroot()}

en = load("Strings.xaml")
fa = load("Strings.fa.xaml")
errors = []
for key in sorted(set(en) | set(fa)):
    if key not in en:
        errors.append(f"missing en: {key}")
    elif key not in fa:
        errors.append(f"missing fa: {key}")
    elif not en[key].strip() or not fa[key].strip():
        errors.append(f"empty value: {key}")

ALLOW = {
    "OMNIX", "v1.0.0", "Excel", "Word", "PowerPoint", "English", "فارسی",
    "OpenAI-compatible", "Anthropic-compatible", "Gemini-compatible",
    # About page: fixed content mandated by spec Section 8.
    "Powered by Mr Ali", "Email", "Telegram", "Telegram Channel", "Facebook",
    "TikTok", "Instagram", "YouTube", "Ali.hekmati2026@gmail.com",
    "AliShortcuts",
}
for view in sorted((ROOT / "src/OMNIX.Core/Ui/Views").glob("*.xaml")):
    text = view.read_text(encoding="utf-8")
    for attr, value in re.findall(r'(Text|Content|ToolTip|Header)="([^"{]{2,})"', text):
        if value in ALLOW or value.startswith("@") or value.startswith("Created and developed by Mr Ali"):
            continue
        errors.append(f"hard-coded {attr} in {view.name}: {value!r}")

# Code-behind: visible text must come from Strings.T / DynamicResource in the
# selected language, never a hard-coded literal (fa/en ternaries and symbols
# like "⧉"/"✓" are fine; brand names in concatenations are not matched).
CODE_PATTERNS = [
    re.compile(r'\.(?:Text|Content|ToolTip|Header|Title)\s*\+?=\s*"([^"]*[A-Za-z]{2,}[^"]*)"'),
    re.compile(r'\b(?:ShowError|SetStatus|MakeButton)\("([^"]*[A-Za-z]{2,}[^"]*)"'),
]
for source in sorted((ROOT / "src/OMNIX.Core/Ui").rglob("*.cs")):
    text = source.read_text(encoding="utf-8")
    for pattern in CODE_PATTERNS:
        for value in pattern.findall(text):
            errors.append(f"hard-coded visible string in {source.name}: {value!r}")

# Every key referenced from code/XAML must exist in both dictionaries
# (parity above then guarantees fa+en), so a typo cannot fall back silently.
referenced = set()
for source in sorted((ROOT / "src").rglob("*.cs")):
    text = source.read_text(encoding="utf-8", errors="ignore")
    referenced |= set(re.findall(r'Strings\.T\("([^"]+)"', text))
    referenced |= set(re.findall(r'SetResourceReference\([^,]+,\s*"((?:S|Err)\.[^"]+)"', text))
for view in sorted((ROOT / "src").rglob("*.xaml")):
    referenced |= set(re.findall(r"DynamicResource ((?:S|Err)\.[A-Za-z0-9_.]+)",
                                 view.read_text(encoding="utf-8")))
for key in sorted(referenced - set(en)):
    errors.append(f"referenced key missing from dictionaries: {key}")

if errors:
    print("LOCALIZATION GATE FAILED")
    for e in errors:
        print(" -", e)
    sys.exit(1)
print(f"Localization OK: {len(en)} keys fa+en, no hard-coded visible strings.")
