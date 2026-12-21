#!/usr/bin/env python3
"""UI contrast gate: WCAG ratios for the Light/Dark theme palettes.

Text pairings that actually occur in the pane must reach 4.5:1
(normal text); control boundaries (C.Border) must reach 3:1
(WCAG 1.4.11 non-text contrast). Disabled-state opacity is exempt
under WCAG and not checked.
"""
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent


def palette(name):
    text = (ROOT / "src/OMNIX.Core/Theming/Themes" / name).read_text(encoding="utf-8")
    return dict(re.findall(r'<Color x:Key="C\.(\w+)">(#[0-9A-Fa-f]{6})</Color>', text))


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
    ("Success", "Background"), ("Success", "Surface"),
    ("CodeKeyword", "CodeBackground"), ("CodeString", "CodeBackground"),
    ("CodeComment", "CodeBackground"), ("CodeNumber", "CodeBackground"),
]
BORDER_PAIRS = [("Border", "Background"), ("Border", "Surface")]

errors = []
for theme in ("Light.xaml", "Dark.xaml"):
    colors = palette(theme)
    for fg, bg in TEXT_PAIRS:
        value = ratio(colors[fg], colors[bg])
        if value < 4.5:
            errors.append(f"{theme}: text {fg} on {bg} = {value:.2f}:1 (< 4.5:1)")
    for fg, bg in BORDER_PAIRS:
        value = ratio(colors[fg], colors[bg])
        if value < 3.0:
            errors.append(f"{theme}: border {fg} on {bg} = {value:.2f}:1 (< 3:1)")

if errors:
    print("UI CONTRAST GATE FAILED")
    for error in errors:
        print(" -", error)
    sys.exit(1)
print("UI contrast OK: text >= 4.5:1, borders >= 3:1 (Light + Dark).")
