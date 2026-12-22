# OMNIX old vs new audit — 2026-12-20 (v0.2)

Old base `1cec6c5` (pre-rebuild) vs current v0.2. 219 files changed,
+45,191/−1,979 lines, 117 added, 1 deleted. Ali's report verified:
the old installer did auto-register the tab (`LoadBehavior=3`, ribbon
after Home, pane auto-shown) and models did connect — database building
failed because the model itself was the builder (hand-authored plan,
hand-computed cell/formula references, prose playbook, no skills, no
validator, no tests). The rebuild inverts that: model picks a template
or composition digits; deterministic code validates, compiles, designs,
executes in verified stages and repairs.

| Area | Old | New | Remaining gap |
|---|---|---|---|
| Installer/registration | Versioned registry key bug, single ~40MB installer | Canonical `HKCU\...\Addins\OMNIX`, LoadBehavior=3, manifest URI encoding, Lite/Offline, compat gate Office≥15/Win≥10240, maintenance repair, bug-monitor files created by installer | Trust-pending can report exit-10 FAILED; dual VSTOInstaller+vstolocal leftovers; maintenance detection narrower than installer; real-Office load unproven |
| Model connection | Gemini default, stale "free" labels, 402/429 generic, no custom Gemini | 18 providers free-first (Kilo keyless, Z.ai default), custom OpenAI/Anthropic/Gemini, DPAPI hardened, stream-truncation detection, 402/429 classified, honest test tiers | No live provider proof; SuggestFailover unwired; first-run default needs key while Kilo is keyless |
| Database/skills | No skills, model-as-builder, 4 sample plans | 5 skill packs + mandatory load_skill gate, ≤2,600-char slices, 13 Afghan/gov templates, 31 compositional primitives, validator with Fix hints, formula catalogue, deterministic design, preview/verify/repair, 3,824 tests | Intent cross-check + deterministic fallback added in this round; stock typed not derived in some templates; no live weak-model eval; real Office unproven |
| UI/fa-en | English-leaning, 98 keys | 234 fa+en keys, RTL/LTR, deep chat, Ask/Plan/Edit, citations, journal accept/reject | Ribbon labels + AutomationNames English-only; 76 localization warnings |
| Capabilities | 202 | 216 (Excel 92/Word 69/PPT 55) + pictures/pivot/charts | Most old capabilities lack read-back/revert; descriptions English-only |
| Learning | — | Recipes + checksum knowledge pack, opt-in sharing | Write-only: recipes not yet consumed in build path |
| Diagnostics | Logs | Bug monitor JSON + proactive self-audit | Never run on real Office yet |
| Dead/stale | — | VstoHostItemResolver removed this round; INSTALL.md corrected | 37 untouched tools/*.ps1, 23 stale docs, Chunker unused |

## Implemented in this round

- Intent cross-check (`AfghanIntent.TemplateMismatch`): a valid but
  wrong template (shop for تانگ تیل) is rejected with a repair hint
  naming the detected domain before preview/build.
- Deterministic fallback: after spec-retry exhaustion, the detected
  template builds through the same preview/confirmation instead of
  dead-ending.
- Dead `VstoHostItemResolver` (168 lines, zero references) removed.
- Knowledge-pack version displayed two-number ("1.0"); internal
  no-downgrade version unchanged.
- `docs/INSTALL.md`: v0.2 Lite/Offline names, no false
  untrust/Disabled-Items-cleaning claims, bug-monitor path.

Verification: 3,824 tests passed, 0 failed; localization gate OK
(234 keys). Real Windows/Office behaviour remains unproven — Ali's
real-PC checklist is the gate, per the live-proof rule.
