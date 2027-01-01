# OMNIX — Agent Wiring (Area G audit, 2026-12-19)

End-to-end audit of how the agentic loop, tool calling and skills are wired
together, traced in code on branch `muse/database-engine`. Requirements rows
1, 2, 11, 14, 17 (`REQUIREMENTS-TRACEABILITY.md`). Integration evidence:
`tests/OMNIX.DatabaseTests/WiringTests.cs` (mocked model + mocked Office
host, real pure components in production order). Real Windows/Office
behaviour remains UNPROVEN until the real-machine test.

## The chain

```
User request (e.g. «برای تانگ تیلم دیتابیس بساز»)
  │  WorkspaceController.SendMessageAsync — CTS (Stop), document-scope
  │  validator, WriteConfirmation, ResultObserver(citations),
  │  ConversationSearch, checkpoint load/save        [Ui/WorkspaceController.cs]
  ▼
AiGateway.ChatAsync                                  [AiGateway/AiGateway.cs]
  ├─ AgentMode read once (Ask ⇒ no mutation enforcement, no auto-load)
  ├─ MutationIntentDetector.IsLikelyMutation (fa/en markers, negatives win)
  ├─ ToolExecutor.ResetVisualLoop + ResetSkillGate; Execution.Begin
  ├─ checkpoint resume («ادامه»/continue) → verify before any new write
  ├─ skill AUTO-LOAD: SkillSelector.Select + SkillGate.Primary
  │    → gate marked loaded + ≤2600-char slice injected in system prompt
  ├─ mutation preflight: read_office_access + read_document_map (measured)
  └─ provider/tool loop: ≤24 rounds × ≤3 progress segments, 10-min cap,
       120-s round cap; privacy gate before first send per provider;
       vision routing per round (override > flag > model table > unknown=no)
        │  one tool call per round (native or ```omnix_tool text);
        │  multiple/malformed/non-whitelisted ⇒ ≤2 protocol-repair turns;
        │  text-only on a mutation request ⇒ ≤2 mutation-repair turns;
        │  final text before read-back ⇒ ≤2 verification-repair turns
        ▼
ToolExecutor.ExecuteAsync                            [Tools/ToolExecutor.cs]
  ├─ whitelist (31 tools) → Ask-mode write block → SKILL GATE
  ├─ load_skill → SkillGate.Resolve (id / Dari term / domain) →
  │    RenderSlice (checklist + lexicon + examples-first, ≤2600 chars),
  │    marks gate loaded; model-only, never shown in the pane
  ├─ build_database → template/spec → validation (Fix: repair hints,
  │    SpecRetryBudget = 3) → DatabaseCompiler (staged plan, 1–12
  │    postconditions/stage) → ExecutionPlan.SubmitCompiled →
  │    ONE preview (BuildPreviewDiff fa/en) + mode confirmation →
  │    staged ApplyWrite with reveal/pace, Stop/scope checked per stage,
  │    postconditions after each stage, bounded idempotent self-repair,
  │    final VerifyAll re-read
  ├─ other writes → ExecutionPlan.BeforeWrite (exact next plan step) →
  │    adapter PrepareWrite preview → confirmation → ApplyWrite →
  │    AfterWrite postconditions
  ├─ reads → adapter reads, untrusted-data wrapped
  └─ visual loop after build/layout write/verify: vision model ⇒ bounded
       capture + verdict prompt (≤3 captures, ≤2 safe format_range
       repairs); no-vision/unknown ⇒ NO image captured or sent,
       structural layout report appended instead (fa/en disclosure)
        ▼
Result → gateway tool-result turn (PNG attached only if captured) →
model final text → WorkspaceController bubble + citation chips
(DatabaseCitations, click = CitationNavigator) + history/checkpoint.
Learning: RecipeStore.Record (anonymized structure + outcome only,
%AppData%\OMNIX\memory\recipes.json, cap 500, dedupe by structural hash)
on verified AND partial builds; share/fetch only from explicit About
clicks (LearningService), never silent upload.
```

Deterministic intent sits beside the model, not inside it:
`AfghanIntent.Detect` (158 aliases, longest-match) resolves «تانگ تیل» /
"tang tel" / «بنزین فروشی» → `fuel_station` when the model names a
template (`DatabaseTemplates.Load` → `ResolveTemplateName`), and
`SkillSelector` trigger scoring picks the auto-loaded skill. The model
only chooses template/spec parameters; addresses, formulas, validation
sources and citations are computed by code.

## Per-link verdict

| Link | Verdict | Evidence |
|---|---|---|
| Request → mode/intent | WIRED | `AiGateway.ChatAsync`: Ask disables mutation enforcement + auto-load; `MutationIntentDetector` fa/en with negative markers («فقط بررسی کن», "read only") |
| Intent → skill auto-load | WIRED | `ToolExecutor.AutoLoadSkillForRequest`; Afghan pack outranks generic in Excel (`SkillGate.Primary`); slice via `RenderSlice`, examples preserved |
| Skill gate | WIRED (fixed, below) | `SkillGate.RequirementFor/Check`: 2 recoverable rejections → auto-load slice into tool result → retry allowed; per-request reset; fail-open only with zero packs |
| load_skill → slice | WIRED | `ExecuteLoadSkill`: id/Dari/domain resolution, host-incompatible never resolves, ≤2600 chars, forbidden list + checks + examples in every pack slice |
| Model tool call → dispatch | WIRED | Native + text protocol, `ToolNames.Normalize`, argument JSON validation, 31-tool whitelist re-checked in executor |
| build_database validation/repair | WIRED | Spec errors carry `Fix:` hints; budget 3 code-enforced; unknown template returns available names + Dari-domain hint; no write started on spec error |
| Preview/confirm Ask/Plan/Edit | WIRED | Ask: executor blocks writes (`WriteNotStarted`, recoverable text fa/en). Plan: confirm every write, one dialog per database build. Edit: auto-apply. Confirmation handler also returns false in Ask (defence in depth) |
| Staged execution + Stop | WIRED | Per-stage reveal/pace/scope/CTS checks; Stop during confirmation checked before apply; partial build reports completed/total + citations for created sheets only |
| Postconditions | WIRED | 1–12/stage, `AfterWrite` + final `VerifyAll`; idempotent stages re-applied once on failure, creation never replayed; plan steps immutable after execution starts |
| Visual/structural verification | WIRED | `VisualLoop.Decide` budgets; unknown vision = no capture; structural fallback fa/en; structured verification authoritative over image |
| Citations/report | WIRED | `DatabaseCitations.Build/ReportText` from compiled plan; chips via `ResultObserver`; partial builds cite only completed sheets |
| Learning recipe | WIRED | Recorded on success and partial failure, anonymized by construction (structure only), persisted + deduped; export/share opt-in only |
| Provider 429/402 | WIRED | `HttpStatusMapper` categories; 429 retried only with provider Retry-After ≤30 s (`ProviderProtocol.RateLimitRetryDelayMs` + `RetryPolicy`); 402 fail-fast, localized fa/en; circuit breaker; no provider switch/dialog — selected model stays |

## Gate rules (as enforced in code)

- Gated builders: `build_database`, `create_data_table`, `insert_slide`,
  document-scale `rewrite_selected_text` (>400 chars), and builder
  capabilities `table.add`, `table.create`, `table.insert`,
  `chart.create`, `chart.insert`, `pivot.create`, `slide.add`.
- Exempt small edits: `write_to_cell`, `insert_formula`, `format_range`,
  `highlight_range`, `add_speaker_notes`, short rewrites, all other
  capabilities, all read tools (including `load_skill` itself).
- Afghan-domain builds (request matches afghan-business triggers, or an
  Afghan template name) require `afghan-business`; `excel-database`
  alone does not satisfy the gate.
- Host builders require the host skill: Word `table.insert`/`chart.insert`
  → `word-document`; PowerPoint `table.add`/`chart.insert`/`slide.add` →
  `powerpoint-deck`; Excel chart/pivot/table → `excel-database`
  (`excel-formulas`/`afghan-business` also acceptable for chart/pivot).
- Only host-loadable skills can be required. If none is compatible
  (e.g. `insert_slide` attempted in Excel) the gate fails open and the
  executor's host check returns the precise "not supported by <host>"
  error instead of dead-ending the model on an unloadable skill.
- Recovery is bounded and recoverable: rejection 1–2 instruct
  `load_skill {domain:"<id>"}`; attempt 3 auto-loads the slice into the
  tool result and the retry proceeds. Rejections are `WriteNotStarted`,
  so they never count as failed writes or trigger mutation enforcement.

### Fixes made in this audit (skill-gate code only)

1. `table.create` (Excel) and `table.insert` (Word) were **not gated** —
   only PowerPoint's `table.add` was, although all three are the per-host
   table builders. Now gated.
2. `chart.insert` in Word/PowerPoint required an **Excel** skill
   (`excel-database`), which `load_skill` refuses to resolve in those
   hosts — a dead end until gate auto-load. Now maps to the host skill.
3. Gate acceptable-skill filtering ignored pack host, so e.g.
   `insert_slide` in Excel demanded `powerpoint-deck` (unloadable in
   Excel). Now only host-compatible packs can satisfy the gate.

## Failure branches

| Failure | Behaviour |
|---|---|
| Model skips `load_skill` | 2 rejections (nothing built, no confirmation shown) → slice auto-loaded → retry builds. Gateway auto-load usually pre-empts this for clear requests |
| Malformed spec | `SPEC ERRORS (attempt n/3)` with per-error `Fix:` hints; repaired spec builds; 4th submission refused in code with stop text. Note: unparseable JSON / missing template+spec / compile errors return repair text without consuming budget — still bounded by the 24-round loop |
| User cancels preview | Nothing applied; model told not to retry without asking why; compiled plan can be resubmitted (no stage started) |
| Stop mid-build | CTS checked before/after every stage and around confirmation/apply; already-created sheets remain; checkpoint persisted per stage. Caveat: no partial-build report/citations are shown for a user Stop (cancellation propagates as a request boundary), and checkpoint resume rejects compiled plans >36 steps, so «ادامه» cannot resume a large database build — sheet-collision guard prevents duplicate rebuilds |
| Stage apply/verify failure | Partial report: completed/total, failing stage, citations for created sheets, "repair existing sheets, do not rebuild duplicates"; unverified recipe recorded; resubmitting `build_database` refused once a plan started |
| Provider 429 | Short Retry-After (≤30 s): bounded retry with that delay. Daily-quota/long/no Retry-After: fail fast, localized error, health/circuit recorded |
| Provider 402 | Fail fast (never retried), localized "credit empty" fa/en; selected model stays, no switch dialog |
| Non-vision / unknown model | No image captured or sent; structural layout report + fa/en disclosure appended; capture that fails/oversized also falls through to structural |
| Ask-mode write attempt | Blocked before gate/preview, recoverable fa/en text, model answers with reads/citations; reads incl. `load_skill` still run |
| Document switch mid-request | Scope validator aborts before COM is touched; late results never applied to the new document |
| Model loops / parallel calls / invented tools | ≤2 protocol-repair turns, then safe stop; mutation/verification repair turns bounded; 24×3 round + 10-min budget with honest incomplete report |

## Reachability: tools, skills, capabilities

- **Tools: 31 whitelisted** (20 read, 11 write), all dispatched in
  `ToolExecutor` (reads in `ExecuteRead`, `build_database` special-cased,
  other writes via preview→confirm→`adapter.ApplyWrite`). Governed
  self-access: `list_omnix_tools` (every tool + governance),
  `read_omnix_settings` (provider/model/language/mode/speed/theme/
  privacy/skills/tools; API keys never exposed, only
  `apiKeyConfigured`), `update_omnix_settings` (allowlisted fields,
  provider/model pending to next request, always user-confirmed even
  in Edit, blocked in Ask; secrets rejected in code). Office map:
  `show_office_tool` activates the exact native Ribbon tab and returns
  the control's wired execution path (never simulated clicks;
  not-implemented controls have no path). Every skill pack teaches
  this access map (where to read/search/call and why) plus the
  conversation rules and safe learn/self-improve loop — see
  `docs/SKILLS-HARDENING.md`.
  `search_document` (read-only, salvaged 2026-12-21) runs inside each
  host adapter via `IDocumentSearchProvider` — Excel `Range.Find` over
  all sheets (values + formulas, literal-escaped, deduplicated), Word
  `Range.Find` snippets, PowerPoint `TextRange.Find` over
  shapes/groups/tables/notes — bounded by `DocumentSearchPolicy`
  (query ≤200, results ≤20 default 8, output ≤6,000) and fenced as
  untrusted data. Host support:
  Excel — `create_data_table`, `write_to_cell`, `insert_formula`,
  `highlight_range`, `format_range`, `execute_office_capability`,
  `build_database`; Word — `rewrite_selected_text`,
  `execute_office_capability`; PowerPoint — `insert_slide`,
  `add_speaker_notes`, `execute_office_capability`. Wrong-host writes get
  a precise preview error. Every tool is named in the system prompt
  except `get_office_template`/`submit_execution_plan`, which are
  documented in the playbook contract injected on mutation requests
  (so they are undiscoverable in Ask mode — harmless: both serve writes).
- **Skills: 5 bundled packs** (`afghan-business` any-host,
  `excel-database`, `excel-formulas`, `word-document`,
  `powerpoint-deck`), all embedded in `OMNIX.Core` and the test
  assembly, all loadable by id/Dari term/domain in a compatible host,
  plus user packs from `%AppData%\OMNIX\skills` (override by id).
  `excel-formulas` is loadable/auto-loadable but never gate-required
  (single-formula edits are exempt by design). All five packs share
  one standard structure (Instructions / Access map / Conversation
  rules / Learn-self-improve / Dari dictionary / Checks / Examples /
  Action-click map); the slice renderer reserves examples + forbidden
  checks first, so conversation/access/forbidden-term rules always
  surface within the 2600-char cap. Learning is code-owned and safe:
  verified builds record anonymized structure-only recipes locally
  (pauseable, never uploaded without explicit user action), proven
  shapes feed back as LEARNING hints, and the model may only propose
  skill/standing-instruction changes — never self-modify skills,
  settings, permissions or guardrails.
- **Capabilities: 340 registry descriptors** (Excel 163, Word 98,
  PowerPoint 79; zero duplicates per host), every one with a
  handler case reachable via `list_office_capabilities` →
  `execute_office_capability` (Engine → Extensions → Excel/Media dispatch,
  registry-validated per host at preview). Documented internal-only
  capability use: compiled database stages call `validation.batch` (typed list/decimal/date/text-length/custom-formula items),
  `range.fill_down`, `window.freeze_panes` (plus `create_data_table`,
  `format_range`, `write_to_cell`, `insert_formula`) directly — they
  bypass the model skill gate and per-stage confirmation by design,
  under the single build confirmation and per-stage postconditions.

## Orphans found, with disposition

| Orphan | Disposition |
|---|---|
| `table.create`/`table.insert` ungated; `chart.insert` wrong-host skill; gate could require unloadable skill | **Fixed** in `Tools.cs` (above) + wiring tests |
| Provider switch/failover dialog | **Removed** — selected provider/model never changes automatically and no switch dialog exists; exact error inline, deterministic known-template build still runs |
| `Skills.Reload()` never called — user skill dropped into `%AppData%\OMNIX\skills` mid-session is picked up only after restart | Flagged; documented behaviour until pane/settings wires a reload |
| `Skills.SkillsPromptSection` / `CatalogSummary` — no production caller (gateway deliberately uses `RenderSlice` auto-load instead) | Kept as documented internal/diagnostic API, covered by tests |
| Provider health/circuit (`ProviderHealthTracker`) | Kept for honest error/circuit state only; never routes to another provider |
| `VisualLoop` clipboard/merge/print-area helpers + layout-capability list missing `chart.insert`/`table.add`/`pivot.create` (and dead id `image.insert`) | Flagged for capture/design owner; structural fallback still runs for `build_database` |
| `ExecuteRead` `verify_execution_plan` case unreachable (routed to `ExecuteVerificationAsync` first) | Harmless dead case; left (executor under parallel edit) |
| Recipe recorded `verified=true` when no native verifier exists on the host | Flagged; all three shipped adapters implement verification, so this is a theoretical path |
| Gate auto-load slice for a vague request may truncate the domain example (query has no domain keywords) | Accepted: checklist + template name still delivered; domain-queried slices keep examples first |

## Test evidence

> Snapshot from the wiring audit: the counts in this section (including
> "all 10 templates" below, before the government family landed) describe
> that audit, not the current suite. Current totals live in
> `REQUIREMENTS-TRACEABILITY.md`; there are now 13 templates.

`WiringTests.Run` (registered in `Program.Main`) drives a scripted mock
model through the chain: happy Dari تانگ تیل build (intent → auto-load →
`load_skill` → gate → preview fa/en → one Plan confirmation → all stages
→ citations → recipe persisted/anonymized), Edit auto-apply, skipped
`load_skill` recovery, malformed-spec repair + budget exhaustion, Stop
mid-build (partial citations + unverified recipe), Ask-mode block,
provider 429/402 branches, non-vision structural fallback, and registry
wiring (26 tools, 5 skills loadable, gate host mapping, all 10 templates
compile to whitelisted write stages with bounded postconditions).

Verified on a clean HEAD scratch copy with only this area's changes
overlaid: **2,313 passed, 0 failed** (baseline 1,530 + 783 wiring
checks, the bulk being per-stage tool/postcondition assertions across
templates). On the shared working tree (all parallel areas combined)
all 783 wiring checks pass; the only failures at audit time were 2
in-flight fuzz-area tests outside this area's ownership.
fa/en parity asserted for preview diff, citations, structural report/
prompt, Ask block text and 402/429 errors. No new user-facing strings
were added, so no localization keys changed.

## Still unproven (needs real Windows/Office + live provider)

VSTO pane behaviour, staged COM execution feel, native table/validation/
formula application, capture targeting and vision verdicts, weak-model
`load_skill` compliance in the wild, Ask/Plan/Edit toggle UX, and live
429/402 responses from real providers.
