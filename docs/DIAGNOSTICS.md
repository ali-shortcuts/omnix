# Diagnostics, environment detection, language/RTL

## Bug monitor (send this file)

- Canonical bug file: **`%LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json`** — one
  valid JSON document (schema 1, appVersion `v0.2`), updated atomically,
  capped at 500 events / ~2 MB, cross-process mutex, corrupt-file recovery
  (original preserved as `omnix-bugs.json.corrupt-<timestamp>`).
- Recorded automatically: installer stages/errors
  (`install-events.jsonl`, path-redacted, rotated at 1 MB, local timestamps
  labelled `tsLocal`; imported into `omnix-bugs.json` itself on first
  managed load, fingerprint-deduped) and the installer's
  `pre-managed-evidence.json` snapshot (outcome
  in-progress/verified/trust-pending/failed/blocked, detected
  Windows/Office, helper exit codes, per-host canonical registration
  read-back — LoadBehavior + manifest kind/file only, never profile paths;
  written by Setup even when managed code never loads, imported the same
  way, and printed by `tools/OMNIX-Diagnose.bat`, which queries the
  canonical `Office\<Host>\Addins\OMNIX` keys for all three hosts).
  The installer also creates `omnix-bugs.json` if absent so it exists even
  when the add-in never loads. Post-install verification, VSTO static-ctor/startup/shutdown,
  ribbon creation, task-pane lifecycle, environment snapshot + self-check,
  provider/tool stage failures (with trace id), COM failures, UI/dispatcher
  and unhandled/unobserved exceptions. Coverage is exhaustive by design:
  install/uninstall stages, startup/shutdown, ribbon clicks, pane
  visibility/chrome, every UI click/selection (chat, workspace tabs,
  templates, settings, About, bubble copy/citation/journal decisions),
  settings save/provider/model changes, Detect models / Test model(s) /
  per-model probe phases, provider/model request phases and wait phases,
  skill/tool/plan, confirmation, staging, reveal, verification, undo
  (change journal), errors and performance timings. Each event carries
  `tsUtc` and `tsLocal` (both millisecond precision; local includes the
  UTC offset), `seq`/`sessionId`/`traceId`, `durationMs` (measured where
  known, 0 for instant events), severity, category, operation, status, a
  concise redacted `summary` (≤240 chars), host, Office version,
  process/thread, error type, HRESULT (decimal + hex), redacted
  message/detail and capped stack, inner exceptions, a stable
  fingerprint, repeat count for deduped repeats, structured
  `tool`/`capability`/`skill`/`mode`/`outcome` fields (ids/enums only,
  extracted from the detail tokens callers already emit), and the last
  breadcrumbs before a failure. `outcome` is
  success/failure/ambiguous/other: an unverified or partially failed
  "success" is **ambiguous** (warning severity, counted apart, never in
  `successCount`). Formula work (`insert_formula`, formula-bearing
  capabilities) is its own `formula` category and diagnostics/recipes
  export outcomes (saved/cancelled/invalid_path/failed, duration and
  counts only, never the destination path) are `export` particles. The
  document `summary` counts events by
  severity/category/operation/status/check/tool/capability/skill/mode/
  host/audit-category and outcome, totals duration by category,
  attributes wait phases (`waitPhaseMs`, e.g. provider vs confirmation),
  lists the slowest events, names the `lastFailure` (with structured
  tool/capability/skill/mode/outcome) with exact timestamps, and carries
  dropped/dedupe counts (`droppedEvents`, `dedupedEvents`,
  `repeatCountTotal`, `truncatedEvents`); the sendable report adds
  session `droppedDeferredInfo`/`droppedBreadcrumbs`/
  `dedupedEventsSession`/`suppressedUiRepeats`. Nothing is dropped or
  deduped silently. The same schema is used by `runtime-events.jsonl`
  (structured journal; also merged into the sendable report),
  `runtime-journey.log` (human timeline), `errors.jsonl` and the
  installer's `install-events.jsonl` (local millisecond timestamps;
  Setup has no UTC clock, so no `tsUtc` is invented there). Privacy:
  prompts, document content, tool arguments, provider bodies, API keys
  and custom endpoints are never recorded — ids, enums, counts,
  booleans and durations only. Complete uninstall still deletes the
  whole logs tree last and nothing logs after that sweep, so no monitor
  file survives uninstall.
- About (☰ menu; About is not a tab in the shipped pane) → **Bug monitor /
  مانیتور باگ** (fa/en): shows the exact path,
  copies it, opens the folder, and **Save complete bug report (JSON)**
  exports one sendable file merging the bug monitor, installer events,
  structured errors, runtime traces, environment, self-check and bounded
  redacted log tails. Nothing is uploaded automatically.
- How Ali sends it: About → Save complete bug report (JSON), then send that
  file complete; if the pane never appears, send
  `%LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json` plus
  `pre-managed-evidence.json` and `install-events.jsonl` from the same
  folder (the latter two are the pre-managed evidence).

- **Proactive self-audit (doctor):** the monitor does not wait for a crash.
  Once per session (from the host self-check) and in full on bug-report
  export it hunts the smallest wrong details and records each finding in
  `omnix-bugs.json` with check id, severity, allowlist evidence and fa/en
  fix hints, deduped by fingerprint with repeat counts: design colour
  contrast (WCAG AA), font/row-height truncation risk, fa/en alignment;
  missing/placeholder-mismatched/untranslated/truncation-risk UI strings;
  LoadBehavior/registry, Office/Windows/bitness/.NET/VSTO; logs-folder
  writability, free disk, corrupt-file recovery; assembly-vs-v0.2 version;
  capability completeness (duplicate/incomplete/shrunk surface vs the
  161 Excel / 83 Word / 79 PowerPoint baselines; the audit report carries
  `capabilityBaselines` + `capabilityCounts`, or `not_run` when rows were
  not supplied); settings validity (agent mode, language, non-HTTPS or
  credential-embedded endpoints — values never recorded); skill-pack
  completeness, fa/en routing probes and a `skillInventory` (count,
  per-host counts, bounded id list with explicit truncation/omitted
  counts, instruction-size totals, packs over the 2600-char slice budget,
  titles at the parser cap, bundled texts that failed to parse);
  table/formula rules (forbidden
  Dari terms, duplicate/empty headers, risky/external functions); slow
  operations and provider latency/error-rate budgets; memory pressure.
  Patterns: Sentry fingerprint/breadcrumb/scrub, VS Code doctor
  pass/warn/fail, health-check startup/readiness — offline, no upload.
- **Timing/provider samples (wired in production):** host startup,
  ribbon load and pane open are timed against the startup/UI budgets;
  every gateway provider round records a latency sample (success/failure;
  user cancellation is not an error sample, unknown HTTP status stays 0).
  Over-budget samples become findings immediately; normal samples aggregate
  into the report's `performance` section (count/last/min/max/avg/p95 per
  operation, count/errors/error-rate/max/last per provider).
- **Persistence under contention:** bug-monitor writes are batched (audit
  findings and snapshot imports rewrite the document once) and a batch
  that cannot take the cross-process mutex is queued (bounded) and retried
  in the background, flushed on export/shutdown — never silently dropped.
  Routine settings toggles (mode/speed/language/theme switch)
  persist through a debounced queued save (caller-thread snapshot, same
  mutex/three-way-merge/atomic-write path off the UI thread; a stale
  queued snapshot can never revert a newer explicit save, and
  privacy/provider/API-key saves stay synchronous).

## Error logging

- Logs: `%LOCALAPPDATA%\OMNIX\logs\*.log`, rotated at 5 MB, 3 backups kept.
- Every line passes through `LogRedactor` before disk: API keys, bearer
  tokens, password/secret assignments, user-profile paths, URL query strings
  and long opaque tokens are stripped. Document contents are never logged.
- Structured errors: `errors.jsonl` — `tsUtc`/`tsLocal` (ms),
  session/trace, category/status/summary/durationMs, host app, Office
  version, operation, error type, HRESULT, redacted message + capped
  stack. Plain log lines likewise carry UTC + local millisecond
  timestamps.
- Global capture in each add-in: `AppDomain.UnhandledException` and
  `TaskScheduler.UnobservedTaskException` are recorded, never silent.
- About (☰ menu): **System** card + recent-error count + one-click diagnostic
  report export (JSON: structural traces, environment, recent structured
  errors — no prompts, documents, endpoints, model IDs or credentials).

## Environment auto-detection

`EnvironmentDetector` (registry/file checks only, never shells out, cached,
off the startup path): installed Office apps (App Paths), Office version +
bitness (Click-to-Run, MSI fallback), Windows build, .NET Framework 4.8,
VSTO runtime, and OMNIX add-in `LoadBehavior` per host. The pane shows a
short card, e.g. `Excel · Microsoft 365 / Office 2016+ · 64-bit · Windows 11 · Ready ✅`.
If registration/load is broken (disabled add-in, missing runtime), a short
Persian/English fix hint is shown and logged instead of failing silently.
`OfficeCompatibility` is the tested matrix: the formula catalog only emits
functions available in Office 2013+ (INDEX/MATCH, not XLOOKUP), written via
COM `Range.Formula` (canonical en-US, locale-safe; never `FormulaLocal`).

## Language / RTL

- Selected language only — never bilingual labels. Settings → Language:
  English or فارسی, applied immediately (dictionary swap + whole-pane
  `FlowDirection`), persisted, no Office restart.
- Persian = full RTL mirroring; English = full LTR. Hard-coded left/right
  alignments in the pane were removed so layout mirrors correctly.
- Mixed content uses Unicode bidi isolates (`BidiText`): English model/
  provider names, numbers, codes and paths inside Persian text stay
  readable left-to-right, and vice versa.
- Gate: `python3 build/check-localization.py` (CI) — fa/en key parity
  (425 keys), no empty values, no hard-coded visible XAML strings outside
  the allowlist (brand/host names, compatibility mode names, spec-mandated
  About content).
- Known limit: the custom ComboBox template keeps its chevron on the right
  in both directions; verify visually on the real machine.
