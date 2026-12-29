# OMNIX — Requirements Traceability (2026-12-19)

Evidence-based re-audit of every requirement Ali gave on 2026-12-19, verified
against code + tests on branch `muse/database-engine` (not memory claims).
Six parallel area audits; feasible gaps fixed in the same round.

**Verification after compositional + government + lexicon round
(2026-12-19):** pure-logic suite **3,272 passed, 0 failed** (corpus
1,316 cases; +composition 12 novel domains, government templates,
Dari lexicon, detail dead-ends); localization gate **228 keys
fa+en** PASS. Contract-gate PowerShell scripts could not run on
this Linux box (no pwsh) — CI must confirm; no workflow files were
changed in this round. End-to-end chain:
`AGENT-WIRING.md`; security decisions: `SECURITY.md`. Real Windows/Office behaviour remains
**UNPROVEN** until CI + the real-machine test (`DATABASE-REAL-MACHINE-TEST.md`).

**Learning focus round (2026-12-21):** pure-logic suite **4,803 passed,
0 failed**; localization **311 keys fa+en**. Row 7 below was refreshed to
current behaviour; other rows remain the 2026-12-19 snapshot.

**Lane integration round (2026-12-21):** database/Afghan, providers/
security, UI fa/en RTL, installer/settings/bug-monitor, learning and
About-socials lanes integrated onto the reconciled v0.2 base; pure-logic
suite **5,502 passed, 0 failed**; localization **328 keys fa+en**.
Word/PPT, docs-sweep and competitor-implementation lanes were not
included (awaiting Ali's go-ahead). Real Windows/Office behaviour remains
**UNPROVEN**.

**Lane integration round 2 (2026-12-21):** math, skill-eval, perf,
security-deep, startup/memory, old-hosts, old-UI, old-build, old-core and
size-payload lanes integrated onto the reconciled v0.2 base; pure-logic
suite **7,082 passed, 0 failed**; localization **328 keys fa+en**.
Word/PPT, docs-sweep, competitor-implementation, capability and compat
lanes were not included. Real Windows/Office behaviour remains
**UNPROVEN**.

**Docs/version lane (2026-12-21):** three-number version literals removed
from user-visible docs (CONTRIBUTING example, release-notes header,
unified-development preview tags, master-spec Persian-digit milestone),
stale counts refreshed (13 templates/recipes, skill content version,
fa/en release test counts), and a guard test now scans every Markdown
file for three-segment versions (third-party/internal allowlist) and
pins the current test/key/template counts against each other; pure-logic
suite **7,094 passed, 0 failed**; localization **328 keys fa+en**.
Real Windows/Office behaviour remains **UNPROVEN**.

**Capabilities integration (2026-12-21, Ali-approved):** Excel capability
expansion + analysis planner, Word lane, PowerPoint expansion, docs sweep,
competitor gaps (tracked-changes review list, per-app standing
instructions, @skill), coverage guard, Office compatibility, price
snapshot (نرخ ثابت هر فروش — past sales frozen), db/skill, provider/
security, UI and installer lanes integrated onto the reconciled v0.2
base. Registry **323 capabilities** (Excel 161 / Word 83 / PowerPoint 79,
zero duplicates; `review.accept_one`/`review.reject_one` exist once, with
the identity-key guard and pane review list); pure-logic
suite **84,571 passed, 0 failed**; localization **410 keys fa+en**.
ExcelAnalysis planner is library-only (adapter to capability JSON tested;
no model/UI entry point yet). Real Windows/Office behaviour remains
**UNPROVEN**.

**Salvage integration (2026-12-21):** `search_document` ported from
`audit/feature/office-search-retrieval` into the shipped Excel/Word/
PowerPoint adapters (`IDocumentSearchProvider`, no decorator layer;
query ≤200, results ≤20 default 8, output ≤6,000, untrusted-wrapped,
typed schema, whitelist now 27 tools) and privacy evidence binding from
`audit/hardening/privacy-core-evidence-binding` (producer schema 2 with
`TimestampUtc` + `CoreEvidenceBinding` source/Core hash; final gate
passes `-PrivacyReport` to the binding guard, which now accepts and
validates it — schema/freshness ≤72h/source/Core — fail-closed).
Capability registry unchanged (323); localization 410 keys;
pure-logic suite **84,571 passed, 0 failed**.
Real Windows/Office search behaviour remains **UNPROVEN** (#53).

Legend: DONE = in code + tested · PARTIAL = works with stated limits ·
UNPROVEN = needs real Windows/Office.

| # | Requirement | Status | Evidence / notes |
|---|---|---|---|
| 1 | Reliable database, weak model | DONE / UNPROVEN | Deterministic compiler (`DatabaseCompiler`), spec validation with `Fix:` repair hints, code-enforced retry budget 3, dependency-ordered stages + 1–12 postconditions/stage, partial-failure report. **Critical fix:** 80-stage cap would have rejected 5 templates (83–113 stages) in real Excel → bound 192 + regression test. Formula cycles, duplicate choices now rejected. |
| 2 | Visible step-by-step, speed, Stop, click map | DONE / UNPROVEN | Inspect→Preview→Apply→Verify with reveal+pace per stage; pace chosen in Settings (stage-pause slider) or by the model settings tool — no speed button in the shipped composer (Instant = no timer); Stop cancels via CTS checked around preview/confirm/apply; action indicator with concrete target; click maps now in all 5 skills. Teaching mode floors pace at 700ms (`VisualLoop.EffectivePaceMs`). |
| 3 | Windows 10/11, Office 2013+ | DONE / UNPROVEN | Lane 8 matrix (`docs/OFFICE-COMPATIBILITY.md`, `LaneCompatTests`): 2013/2016/2019/2021/2024/365 classified by ProductReleaseIds (16.0 build alone never proves family; no ids = 2016 floor), 32/64-bit AnyCPU, detector probes both registry views. Installer hard gate Office≥15 + Windows build≥10240 (English only); runtime gate stays passive in pre-2013 side-by-side host with fa/en ribbon message; model formulas gated per release (TEXTJOIN≥2019, XLOOKUP/FILTER≥2021, TEXTSPLIT/LAMBDA≥2024, GROUPBY 365-only) with fallbacks, catalog stays ≤2013. PIA interop types embedded (no GAC dependency). Real Office + Inno compile UNPROVEN locally — Windows CI + Ali's machine must prove. |
| 4 | Afghan templates + lexicon | DONE | 13 templates (school, clinic, attendance/payroll, shop, تانگ تیل, طلا فروشی, خوراکه فروشی, دواخانه, موبایل فروشی, رستورانت + government gov_payroll/correspondence/warehouse), 158 aliases tested (بنزین فروشی→تانگ تیل), Jalali, AFN, 34 provinces, phone validation now wired, units, قرض/باقی, forbidden terms, no invented prices, عیار as choice. Stock derived (opening + purchases − sales, لغو/برگشتی excluded) in grocery/pharmacy/mobile/shop/clinic; fuel tank received/sold remain typed period figures reconciled against dip measurement. |
| 5 | fa/en only, RTL/LTR, chat depth | DONE / UNPROVEN | Selectable, never both, no Pashto UI; full RTL fa / LTR en incl. dialogs; bidi isolation; immediate switch + persist. Fixes: `Strings.T` follows current language (~35 hard-coded English strings localized, +42 keys), ComboBox chevron mirrors in RTL (shared `Controls.xaml`), copy on every bubble, contrast fixes. Chat: full-height list, 13px, pinned scroll + pill, markdown, 100-msg render window. About system-card cached across pane recreation (language/host-keyed, no placeholder flicker; recent errors still refresh). Legacy ConfirmEveryWrite checkbox removed; saved flag consumed once in migration (Plan kept, explicit Ask/Edit preserved, legacy false never becomes Edit). |
| 6 | Self-verification, corpus, formula catalogue | DONE / UNPROVEN | Per-stage postconditions + final re-read; bounded repair (idempotent only); 18-pattern catalogue, guarded division/average (Average unguarded → fixed); corpus 1,316 cases reconciled independently. |
| 7 | Learning persistent + GitHub pack, opt-in | DONE / UNPROVEN in real Office | Recipes `%AppData%\OMNIX\memory\recipes.json` survive restart/update, removed completely on uninstall, cap 500/dedupe, anonymized by construction (template whitelist resolves Dari aliases, e.g. تانگ تیل→fuel_station); pack versioned+SHA-256, no downgrade, offline fallback, 13 bundled seeds identical to `knowledge/knowledge-pack.json`. About "Learning & memory" card: explicit-click update, prefilled editable `recipe.yml` issue form with required review confirmation, export, schema-checked import, pause (fail-closed, lock-shared with recording), delete. Advisor consumes recipes/pack advisory-only. No silent upload. Evidence: `docs/LEARNING.md`, LearningDeepTests (focus2 contract tests pin repo pack + issue form). |
| 8 | Providers free-first + custom modes | DONE / UNPROVEN live | Kilo keyless, Z.ai default, Groq/OpenRouter/Cloudflare/SambaNova/Cohere/Qwen; NVIDIA present, Gemini/NVIDIA demoted with AF reasons; custom OpenAI/Anthropic/Gemini-compatible streaming+tools+listing; 429 short-Retry-After only. Fixes: 402/429 localized errors wired; fallback default gemini→zai. OpenCode: paid-only/free-locked documented, no preset (Custom covers). |
| 9 | Lightweight, slim installer | DONE / UNPROVEN sizes | Lite default (VSTO download-on-demand, consent, SHA-256+Authenticode) / Offline; CI size gate Lite ≤10MB; chat/storage caps; no heavy animation found. Actual sizes await CI. |
| 10 | Testing, logging, detection | DONE / UNPROVEN | Redacted structured `errors.jsonl`, rotation 5MB×3, registry/file detection (no shell), About System card, diagnostic export. Fixes: handlers registered first in all hosts, self-check hints in selected language, VSTO v4 fallback, App Paths file-exists, HKCU LoadBehavior precedence. Hardening: DispatcherUnhandledException captured in all hosts (fatal/repeat-loop policy), export redaction strips URLs to scheme only (incl. old log lines), log writer never throws (disk-full/locked/rotation-race tested). |
| 11 | Competitor patterns | DONE/PARTIAL | `COMPETITOR-RESEARCH.md` sourced + status table. Ask/Plan/Edit (Plan default). **Hardening round:** undo journal (every applied write, before-snapshot where feasible, DPAPI-persisted, caps) + per-change accept/reject (Reject reverts that change only; no snapshot ⇒ disabled with reason); citations + target preview-diff generalized to general/capability writes; `=OMNIX()` researched and **decided against for now** with evidence + future design (`COMPETITOR-RESEARCH.md` §11.1). Real-Office revert behaviour UNPROVEN. |
| 12 | Live test | DONE (docs/CI) / UNPROVEN | `LIVE-TEST-PLAN.md` honest ladder (Wine/QEMU/licensing), `windows-smoke.yml`, 5-prompt real-machine doc. |
| 13 | Full Office access, screenshot/vision | DONE / UNPROVEN | 323 capabilities verified in registry (Excel 161/Word 83/PPT 79, zero dupes/orphans): pictures, pivots, charts, sparklines, transitions, sections, styles. Final capture + vision routing (override>flag>table>unknown=no-vision) + structural fallback with fa/en disclosure; budgets 3 captures/2 repairs enforced. Clipboard preserved around Excel/Word capture (snapshot/restore all formats, empty→clear, locked/unrestorable/oversized→skip to structural; pure decision tested). Structural adapter exposes real metrics per host (Excel widths/heights/merged/print-area/chart series, Word paragraph/table, PPT shape bounds/overflow/font). Real-Office capture/clipboard behaviour UNPROVEN. |
| 14 | Skills background, load_skill gate | DONE / UNPROVEN | 5 native packs, model-only (status leak fixed), ≤2600-char slice examples-first, mandatory gate + auto-load (2 rejections/gateway pre-load), Afghan requires afghan-business, small edits exempt, user-extensible folder, forbidden lists in all packs. |
| 15 | Design system details | DONE / UNPROVEN | Alignment rules, palette contrast recomputed ≥4.5:1, borders, tab colours. Builder applies widths/RTL/print/footer/font plus subtitle row (split heading, Jalali/Gregorian date) and notes row from design object (hostile design re-validated). Word/PPT writers consume design constants (Word 22/16/11 plan + table shading/banding/repeat; PPT 32/20 plan, 18pt floor, accent bar/table). Remaining: totals medium border, Word footer field, sheet protection. |
| 16 | Formula precision, examples honesty | DONE | Guarded arithmetic, unit-aware formats (فیصدی→%, گرام decimals, افغانی label), `AFGHAN-EXAMPLES.md` honest (zero downloadable Afghan templates; synthetic corpus counts updated to measured values). |
| 17 | Safety | DONE/PARTIAL | Preview/confirm (Plan default; Edit auto-apply is user-chosen, journalled), whitelist 27 tools, no VBA/shell/connections/mail-merge/export. **Fix:** external-access smuggling closed — hyperlink schemes, Word field whitelist, external/DDE/WEBSERVICE formula refusal, validation-source restriction (`OfficeWriteSafety`, 48 tests). Hardening: SSRF metadata-endpoint block (all encodings; LAN Ollama kept working, documented), legacy plaintext keys migrated to DPAPI + purged, path-traversal/device-name validation, knowledge-pack caps/integrity fuzz. PARTIAL: Excel grouped undo (no API), DB partial build keeps sheets by design (journal covers created sheets). |

| 18 | Compositional skill (digits 0–9) | DONE / UNPROVEN | 34 primitives (`CompositionPrimitives.cs`) with fa/en headings, formulas, forbidden mistakes; unknown domain → load_skill composition slice (≤2600 chars, gate enforced, weak-model auto-load) → model lists digits in `spec.compose` → code expands/validates/compiles. 15 novel domains end-to-end mocked (کرایه موتر، خیاطی، رهنمای معاملات، هوتل، لابراتوار، چاپخانه، سالون عروسی، کورس آموزشی، زراعت، مالداری، کتابخانه، ورکشاپ ترمیم، دفتر نقدی، ثبت دارایی ثابت، عریضه) totals reconciled; weak-model partial/unknown/duplicate variants repaired or precisely rejected. `COMPOSITIONAL-SKILL.md`. |
| 19 | Afghan government offices | DONE / UNPROVEN | 9 gov digits (gov_employee بست/قدم, gov_payroll قابل تادیه, leave, correspondence وارده/صادره, archive_file, budget_allotment تخصیص, procurement تدارکات, warehouse_issue تحویلخانه, travel_expense) + template family gov_payroll/correspondence/warehouse; aliases شعبه/ریاست/وزارت/بست/قدم. Rates/grades never invented — configurable fields; attested structure + sources + unverified list in `AFGHAN-GOVERNMENT.md`. |
| 20 | Dari lexicon + detail dead-ends | DONE | 85+ canonical headings with variants/transliterations (`DariLexicon.cs`), forbidden Iranian substitutes enforced by validator (بنزین فروشی، داروخانه، بیمارستان، دانشگاه، خودرو، تلفن همراه، مغازه…); every primitive heading tested clean. Details encoded+tested: ولد/تذکره duplicates, same-day نمبر, نیمه‌پرداخت, برگشتی/لغو, Jalali leap/rollover, negative موجودی exposed, نرخ snapshot, AFN/USD separated, امضا sign-off, ثبت‌کننده audit, soft-delete. `DARI-LEXICON.md`. |

## Remaining unproven (needs real Windows/Office)
VSTO loading, pane/RTL visuals, staged COM smoothness + pacing feel,
native tables/validation/formula fill, capture targeting, vision verdicts,
14 media capabilities, Lite download path + real sizes, installer lifecycle,
live provider calls + AF signup, weak-model `load_skill` behaviour,
Ask/Plan/Edit toggle. Next: CI green → installer → 5-prompt acceptance on
Ali's PC → fix loop.
