#!/usr/bin/env python3
"""Localization gate: fa/en key parity + no hard-coded visible XAML strings.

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

if errors:
    print("LOCALIZATION GATE FAILED")
    for e in errors:
        print(" -", e)
    sys.exit(1)
print(f"Localization OK: {len(en)} keys fa+en, no hard-coded visible strings.")
