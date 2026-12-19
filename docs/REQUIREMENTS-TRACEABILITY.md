# OMNIX — Requirements Traceability (2026-12-19)

Evidence-based re-audit of every requirement Ali gave on 2026-12-19, verified
against code + tests on branch `muse/database-engine` (not memory claims).
Six parallel area audits; feasible gaps fixed in the same round.

**Verification at audit end:** pure-logic suite **1,530 passed, 0 failed**
(corpus 1,316 cases, 31,856 formulas checked, 13,812 values reconciled);
localization gate **213 keys fa+en**; all 14 contract-gate scripts in
`contract.yml` PASS (pwsh). Real Windows/Office behaviour remains
**UNPROVEN** until CI + the real-machine test (`DATABASE-REAL-MACHINE-TEST.md`).

Legend: DONE = in code + tested · PARTIAL = works with stated limits ·
UNPROVEN = needs real Windows/Office.

| # | Requirement | Status | Evidence / notes |
|---|---|---|---|
| 1 | Reliable database, weak model | DONE / UNPROVEN | Deterministic compiler (`DatabaseCompiler`), spec validation with `Fix:` repair hints, code-enforced retry budget 3, dependency-ordered stages + 1–12 postconditions/stage, partial-failure report. **Critical fix:** 80-stage cap would have rejected 5 templates (83–113 stages) in real Excel → bound 160 + regression test. Formula cycles, duplicate choices now rejected. |
| 2 | Visible step-by-step, speed, Stop, click map | DONE / UNPROVEN | Inspect→Preview→Apply→Verify with reveal+pace per stage; SpeedBox آهسته/عادی/سریع/فوری (Instant = no timer); Stop cancels via CTS checked around preview/confirm/apply; action indicator with concrete target; click maps now in all 5 skills. Teaching mode floors pace at 800ms (by design, undisclosed in SpeedBox). |
| 3 | Windows 10/11, Office 2013+ | PARTIAL / UNPROVEN | Formulas ≤2013 only (INDEX/MATCH), fail-closed compat matrix (365-only fns now sentinel 17); detection C2R+MSI, bitness, Office15/16. Fixes: `IsReady` ≥15 (was ≥14), installer `root\Office15` paths. Remaining: installer has no hard Office≥15/OS gate (App Paths of older Office would register). |
| 4 | Afghan templates + lexicon | DONE | 10 templates (school, clinic, attendance/payroll, shop, تانگ تیل, طلا فروشی, خوراکه فروشی, دواخانه, موبایل فروشی, رستورانت), 158 aliases tested (بنزین فروشی→تانگ تیل), Jalali, AFN, 34 provinces, phone validation now wired, units, قرض/باقی, forbidden terms, no invented prices, عیار as choice. PARTIAL: stock typed (not derived) in grocery/pharmacy/mobile/shop. |
| 5 | fa/en only, RTL/LTR, chat depth | DONE / UNPROVEN | Selectable, never both, no Pashto UI; full RTL fa / LTR en incl. dialogs; bidi isolation; immediate switch + persist. Fixes: `Strings.T` follows current language (~35 hard-coded English strings localized, +42 keys), ComboBox chevron mirrors in RTL (shared `Controls.xaml`), copy on every bubble, contrast fixes. Chat: full-height list, 13px, pinned scroll + pill, markdown, 100-msg render window. Residual: About system-card regenerates on next load. |
| 6 | Self-verification, corpus, formula catalogue | DONE / UNPROVEN | Per-stage postconditions + final re-read; bounded repair (idempotent only); 18-pattern catalogue, guarded division/average (Average unguarded → fixed); corpus 1,316 cases reconciled independently. |
| 7 | Learning persistent + GitHub pack, opt-in | DONE (UI wired this round) | Recipes `%AppData%\OMNIX\memory\recipes.json` survive uninstall, cap 500/dedupe, anonymized by construction; pack versioned+SHA-256, no downgrade, offline fallback. **Fix:** fetch/share/export UI was unwired → About "Learning & memory" card (explicit-click update, prefilled editable issue, export). No silent upload. |
| 8 | Providers free-first + custom modes | DONE / UNPROVEN live | Kilo keyless, Z.ai default, Groq/OpenRouter/Cloudflare/SambaNova/Cohere/Qwen; NVIDIA present, Gemini/NVIDIA demoted with AF reasons; custom OpenAI/Anthropic/Gemini-compatible streaming+tools+listing; 429 short-Retry-After only. Fixes: 402/429 localized errors wired; fallback default gemini→zai. OpenCode: paid-only/free-locked documented, no preset (Custom covers). |
| 9 | Lightweight, slim installer | DONE / UNPROVEN sizes | Lite default (VSTO download-on-demand, consent, SHA-256+Authenticode) / Offline; CI size gate Lite ≤10MB; chat/storage caps; no heavy animation found. Actual sizes await CI. |
| 10 | Testing, logging, detection | PARTIAL | Redacted structured `errors.jsonl`, rotation 5MB×3, registry/file detection (no shell), About System card, diagnostic export. Fixes: handlers registered first in all hosts, self-check hints in selected language, VSTO v4 fallback, App Paths file-exists, HKCU LoadBehavior precedence. Remaining: no WPF DispatcherUnhandledException; export may retain URL host+path in error messages. |
| 11 | Competitor patterns | DONE/PARTIAL | `COMPETITOR-RESEARCH.md` sourced + status table. Citations/preview-diff wired for DB builds; quick actions wired; formula explainer deterministic for compiled fields. **Implemented this round:** Ask/Plan/Edit modes (Plan default = confirm every write). Backlog documented: accept/reject-per-change, `=OMNIX()` functions. |
| 12 | Live test | DONE (docs/CI) / UNPROVEN | `LIVE-TEST-PLAN.md` honest ladder (Wine/QEMU/licensing), `windows-smoke.yml`, 5-prompt real-machine doc. |
| 13 | Full Office access, screenshot/vision | DONE / UNPROVEN | 216 capabilities verified in registry (Excel 92/Word 69/PPT 55, zero dupes/orphans): pictures, pivots, charts, sparklines, transitions, sections, styles. Final capture + vision routing (override>flag>table>unknown=no-vision) + structural fallback with fa/en disclosure; budgets 3 captures/2 repairs enforced. Gaps: capture clobbers clipboard; structural adapter data thin (widths/heights not exposed). |
| 14 | Skills background, load_skill gate | DONE / UNPROVEN | 5 native packs, model-only (status leak fixed), ≤2600-char slice examples-first, mandatory gate + auto-load (2 rejections/gateway pre-load), Afghan requires afghan-business, small edits exempt, user-extensible folder, forbidden lists in all packs. |
| 15 | Design system details | DONE/PARTIAL | Alignment rules, palette contrast recomputed ≥4.5:1, borders, tab colours. **Fix:** builder now applies widths/RTL view/print setup/footer/font from design object. PARTIAL: subtitle/notes rows documented-only; Word/PPT design constants not consumed by writers (directionally correct). |
| 16 | Formula precision, examples honesty | DONE | Guarded arithmetic, unit-aware formats (فیصدی→%, گرام decimals, افغانی label), `AFGHAN-EXAMPLES.md` honest (zero downloadable Afghan templates; synthetic corpus counts updated to measured values). |
| 17 | Safety | DONE/PARTIAL | Preview/confirm (Plan default; Edit auto-apply is user-chosen, journalled), whitelist 26 tools, no VBA/shell/connections/mail-merge/export. **Fix:** external-access smuggling closed — hyperlink schemes, Word field whitelist, external/DDE/WEBSERVICE formula refusal, validation-source restriction (`OfficeWriteSafety`, 48 tests). PARTIAL: Excel grouped undo (no API), DB partial build keeps sheets by design. |

## Remaining unproven (needs real Windows/Office)
VSTO loading, pane/RTL visuals, staged COM smoothness + pacing feel,
native tables/validation/formula fill, capture targeting, vision verdicts,
14 media capabilities, Lite download path + real sizes, installer lifecycle,
live provider calls + AF signup, weak-model `load_skill` behaviour,
Ask/Plan/Edit toggle. Next: CI green → installer → 5-prompt acceptance on
Ali's PC → fix loop.
