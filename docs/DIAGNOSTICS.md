# Diagnostics, environment detection, language/RTL

## Error logging

- Logs: `%LOCALAPPDATA%\OMNIX\logs\*.log`, rotated at 5 MB, 3 backups kept.
- Every line passes through `LogRedactor` before disk: API keys, bearer
  tokens, password/secret assignments, user-profile paths, URL query strings
  and long opaque tokens are stripped. Document contents are never logged.
- Structured errors: `errors.jsonl` — timestamp, host app, Office version,
  operation, error type, HRESULT, redacted message + capped stack.
- Global capture in each add-in: `AppDomain.UnhandledException` and
  `TaskScheduler.UnobservedTaskException` are recorded, never silent.
- About tab: **System** card + recent-error count + one-click diagnostic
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
  (139 keys), no empty values, no hard-coded visible XAML strings outside
  the allowlist (brand/host names, compatibility mode names, spec-mandated
  About content).
- Known limit: the custom ComboBox template keeps its chevron on the right
  in both directions; verify visually on the real machine.
