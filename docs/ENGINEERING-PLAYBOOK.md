# OMNIX Engineering Playbook

> How OMNIX v0.1 was built, what broke, how each bug class was fixed,
> and the exact checklist for every future upgrade.
>
> **Honest status:** OMNIX v0.1 is proven by automated tests and CI.
> Real Microsoft Office behaviour is **not yet proven**. That proof is
> tracked in issue #53 and remains open until OMNIX is installed and
> exercised in real Word, Excel, and PowerPoint on Windows.

## Current snapshot

| Item | Value |
|---|---|
| Release | v0.1 |
| Main commit | `10c250e` |
| Automated tests | 10,134 |
| UI language keys | 334 fa/en keys |
| Capabilities | 323 total |
| Excel capabilities | 161 |
| Word capabilities | 83 |
| PowerPoint capabilities | 79 |
| Real Office proof | **Unproven — issue #53** |

Version rule: user-visible versions always use exactly two numbers,
for example v0.1. OMNIX stays on v0.1 through upgrade rounds until
real-Office behaviour is proven. Only then may the version move.

---

## 1. How OMNIX succeeded

### 1.1 Deterministic database compiler

The model does not build a database directly, cell by cell. Instead:

1. The model produces a short structured database specification
   (template name or composition of primitives).
2. Deterministic OMNIX code validates it, with repair hints the model
   can act on within a bounded retry budget.
3. OMNIX code compiles it into sheets, native Excel tables, headers,
   formulas from a code catalogue (never model-invented), validation,
   formatting, totals, and relationships — in confirmed stages, with
   Stop, speed control, postcondition checks, bounded repair, and a
   final self-verification pass.

This separation is the core reliability decision. A language model is
good at understanding intent and naming domain concepts; it is not
reliable at emitting hundreds of exact Office operations, cell
addresses, and formulas without duplication or inconsistency. The
compiler makes the same specification produce the same workbook every
time, and rejects or repairs invalid specifications before touching
Office. Sale rates are snapshotted per sale, stock is derived from
movements, cancelled/returned rows are excluded from totals, and AFN
and USD are never summed together.

### 1.2 Mandatory `load_skill` gate

Before domain work begins, the relevant skill must be loaded through
the `load_skill` tool. This is a gate, not a suggestion: builders are
blocked until the matching skill is loaded, Afghan builds require the
afghan-business skill, weak models get the skill auto-loaded, and the
returned slice is token-bounded with examples first and forbidden-term
checks never dropped. Skills live in the background (model-only) and
never leak into the UI. Skill packs follow the Agent Skills `SKILL.md`
shape with one level of `references/`, but OMNIX is deliberately
stricter: no `scripts/` ever — deterministic execution stays in signed
C# code.

### 1.3 Compositional primitives

OMNIX does not depend on one fixed template per request. Like digits
0–9 combining into any number, 34 tested primitives (customer,
supplier, product, inventory, sale, purchase, payment/قرض/باقی,
expense, employee, attendance, appointment, rental, order, delivery,
service job, vehicle, property/room, course, patient record, document,
approval, summary metrics, and government digits for payroll, leave,
correspondence, archive, budget, procurement, warehouse, travel, cash
book, assets, petitions) compose into databases nobody templated —
car rental, tailoring, hotel, laboratory, wedding hall, and more are
tested end to end. Unknown-domain requests retrieve a token-bounded
composition slice; unknown digits return a catalogue repair hint.

### 1.4 Afghan and Dari lexicon

OMNIX includes Afghan/Dari domain vocabulary and real local use cases:
تانگ تیل (fuel station — never بنزین فروشی), طلا فروشی, خوراکه فروشی,
دواخانه, موبایل فروشی, رستورانت, مکتب, کلینیک, حاضری و معاش, and
government offices (بست/قدم, وارده/صادره, تحویلخانه, تخصیص, سفریه).
A lexicon of 130+ canonical headings is enforced in code: forbidden
substitutes are rejected in generated output. Persian UI is fully RTL
and English fully LTR, selected never mixed, with bidi isolation;
334 fa/en keys are kept in exact parity by a localization gate.
Unverified official rates are never invented; they stay configurable.

### 1.5 Parallel lanes plus integration

Work is split into parallel lanes with clear file ownership, then
integrated in one place. Lanes audit, implement, and test independent
areas at the same time; the integrator resolves conflicts, checks
cross-lane interactions, runs the full gates, and owns the push
decision. Old code was audited file by file the same way, and proven
products (Claude for Office, Copilot, ChatGPT add-in, Microsoft Agent
Skills/RibbonX, Odoo/QuickBooks stock patterns) were compared before
building each feature.

### 1.6 Preflight and the root-class rule

The most important process rule is the **root-class rule**:

> When a bug is found, audit the whole class it belongs to, not only
> the single reported instance.

Preflight means, before pushing: audit every member of the affected
class repo-wide, simulate Windows CI locally as far as possible
(Roslyn against real Office PIAs, ISPP expansion simulation, contract
needle simulation), add permanent gates/tests for the class,
mutation-test the gates themselves, fix everything found, then make
**one push** — never a push/red/fix-one-line cycle. This rule was
adopted after repeated CI reds each exposed a sibling of the previous
failure.

### 1.7 Live-proof rule

Automated tests are necessary, never sufficient. A project is not
called complete on code/simulated tests alone: install it in the real
host, click through it live, and test the real paths. For OMNIX that
means real Windows and real Microsoft Office — tab appears, pane
opens, providers connect, databases build correctly. Until that proof
exists the honest status stays: **real Office unproven, issue #53
open**. No release note, README, or summary may claim otherwise.

### 1.8 Bug monitor JSON

OMNIX records install/runtime failures — and imperfections such as
wrong colour, layout, or wording — into
`%LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json`, created by the installer
even if the add-in never loads, with a proactive self-audit (contrast,
localization, registry, disk, capability registry, settings, skills,
formulas, performance) and export-grade redaction before anything
reaches disk. The user sends the file whole; diagnosis never depends
on describing an error from memory.

### 1.9 Size discipline

The ~40 MB Offline installer is almost all Microsoft's VSTO runtime
(39.72 MiB). The default Lite installer (~3 MB) downloads that runtime
on demand only if missing, with SHA-256 + Authenticode checks and
consent; a CI size gate fails if Lite grows past 10 MB, and a payload
guard fails if GAC/PIA assemblies leak into the payload.

---

## 2. Bug classes fixed

### 2.1 Duplicate headers breaking Excel tables

Seven Afghan templates generated the header «ولایت» twice; Excel
tables require unique column names, so real builds would have failed.
Header uniqueness is now guaranteed across the whole table in the
compiler, before calling Office. Lesson: generated names are an
interface with strict host rules — validate in the compiler.

### 2.2 Guessed Office PIA APIs

`Cell.MergeWidth/MergeHeight`, `wdContentControlDropDownList`,
`Table.HorizBanding`/`FirstCol`, `HeaderFooter.IsLinked`,
`PageSetup.FitToPage`, `ppPlaceholderText`, and more were used as if
they existed in the Office 15 PIAs. They do not. Every Office call is
now checked with Roslyn against the real PIA15 + .NET Framework 4.8
references locally, so wrong members fail in preflight, not on a
user's machine. Lesson: the reference assembly is the authority.

### 2.3 Dynamic lambda compile error (CS1977)

`Excel.Range.Value2`/`Formula` surface as `dynamic`; a lambda passed
into a dynamically dispatched call does not compile. Fixed with typed
locals and an explicitly typed delegate, then all 610 lambdas in the
core were audited for the same pattern. Lesson: search for the
pattern, not only the error location.

### 2.4 GAC/PIA payload leak

VSTO/framework/WPF references without `<Private>False</Private>`
copied Microsoft assemblies into the installer payload. All such
references are now explicit, and `package.ps1` guards the payload and
manifest so the leak cannot return silently. Lesson: reference
settings are release behaviour — guard the payload.

### 2.5 Inno Setup installer defects

ISPP defines passed quoted made quotes part of the value (comma
expected at emission); `{app}` inside a Pascal `{…}` comment ended the
comment early; `FileSize` with an `Int64` variable needed
`FileSize64`; `IntToHex` does not exist in Inno's Pascal Script;
Persian text was mangled through AnsiString; the license file was
staged but dropped by allowlists. Fixes: bare defines with quote
stripping, `//` comments, `FileSize64`, `Format('%.2x', …)`, JSON
`\u` escapes, manifest guard — plus `build/check-installer-iss.py`
simulating ISPP expansion and Pascal type shapes, mutation-tested.
Lesson: the installer is code; it gets the same gates as the app.

### 2.6 WPF dispatcher deadlock and harness waits

Gateway continuations capture the dispatcher; blocking the STA thread
in `GetResult()` deadlocked the startup harness, and a frame-exit at
Background priority starved. All harness waits are now bounded
dispatcher-pumping waits with phase markers and watchdogs, and product
async-void paths route through the dispatcher. Lesson: never block
the UI thread waiting for work that needs the UI thread.

### 2.7 Regex quadratic hang in `TextDirection`

Streaming chat chunks ran a URL/email regex over the full text per
chunk; it backtracked quadratically on long unbroken tokens and could
hang the Office pane. Replaced with a linear bounded pattern and
fast paths; the whole regex surface (150 sites) was audited and
sibling quadratic patterns fixed. Lesson: any regex on user text
needs a worst-case test.

### 2.8 Relative URI registration and stale registry keys

A relative `-InstallDir` produced a relative `.vsto` path and
`System.Uri` threw during registration audit. Install paths are now
absolutized once and fail closed when empty, in every sibling script.
Stale add-in keys are swept from all HKCU roots with one ownership
predicate; HKLM is audited in both registry views and reported, never
silently elevated or deleted. Lesson: audit every root and leftover,
not only the path the current installer writes.

### 2.9 Certificate and trust-store ordering

Three related trust bugs: (1) certificate cleanup ran before VSTO
deployment removal, which re-validated signed-manifest trust and
re-added the publisher — cleanup is now the last trust-store writer,
with evidence written directly to the install log; (2) logical
CurrentUser stores inherit LocalMachine physical copies, so the
unelevated uninstaller tried to delete the LocalMachine copy and got
Access denied — removal now opens only the physical CurrentUser
`.Default` store for TrustedPublisher/Root, bound to the bundled
certificate identity, leaving foreign, My, and LocalMachine untouched;
(3) the smoke test checked a registry key for the file-based My store
that never existed and falsely accused the uninstaller — My survival
is now baselined before install and checked with its private key.
Lesson: read trust state from the store Office actually uses, in the
order Office processes it; a wrong checker is a bug, not evidence.

### 2.10 Contract needle defects

Contract gates search files for required strings ("needles"); the
needles themselves were buggy: PowerShell `-like` treated `[$i]` as a
character class, a double-quoted needle interpolated `$StoreName`
under StrictMode, and a stale `'CurrentUser'` needle kept asserting
the logical-store shape the physical-store fix deliberately removed.
Gates now match literally, and `build/check-harness-preflight.py`
simulates all 1,036 contract needles with PowerShell string semantics
before any push. Lesson: tests that check text must themselves be
tested for literal versus pattern matching.

### 2.11 Documentation count drift

Test, key, and capability counts in docs drifted from code — including
a Persian-digit capability claim the gate could not see.
`build/check-docs-counts.py` now derives keys/capabilities from code,
scans every Markdown file in both digit scripts, compares test counts
against the suite log, and allowlists historical snapshots explicitly
with staleness checks. Lesson: every printed number needs a gate.

### 2.12 Provider and agent-loop defects

Hidden 402/429 responses, Retry-After in bodies, proxy stalls on
loopback/LAN endpoints (now bypassed for local models), SSRF through
wildcard domains and IPv6 forms, API keys with CR/LF, plaintext keys
left beside DPAPI copies, a duplicate-call circuit breaker, and a
tool-result continuation bug that stopped website models completing
one tool round — each fixed with typed schemas, classification,
redaction, and mocked-model integration tests. Live provider proof
remains separate from mocked proof.

### 2.13 Task-pane chrome is Office-owned (dropdown arrow + X)

Real-Excel feedback (v0.1) asked to remove the task-pane title-bar
dropdown arrow (Move / Resize / Close) and keep only one button.
Investigated against Microsoft's own documentation; the honest
answer is that Office owns that chrome and there is **no supported**
way for an add-in to hide the dropdown, hide the X, or merge them:

- The VSTO surface, `Microsoft.Office.Tools.CustomTaskPane`, exposes
  only `Control`, `DockPosition`, `DockPositionRestrict`, `Height`,
  `Title`, `Visible`, `Width`, `Window` plus `DockPositionChanged` /
  `VisibleChanged`
  (<https://learn.microsoft.com/en-us/dotnet/api/microsoft.office.tools.customtaskpane>).
- The underlying COM `_CustomTaskPane` adds only `Application`,
  `ContentControl` and `Delete()`
  (<https://learn.microsoft.com/en-us/dotnet/api/microsoft.office.core._customtaskpane>),
  and `ICTPFactory.CreateCTP` takes only a ProgID, a title and an
  optional parent window
  (<https://learn.microsoft.com/en-us/office/vba/api/office.ictpfactory.createctp>).
- `DockPositionRestrict` (including `...RestrictNoChange`) only
  restricts where the pane may dock; it does not hide chrome, and
  using it would break Move/docking and keyboard access, so OMNIX
  deliberately does not set it.
- Microsoft's own pane guidance treats the downward arrow + Move and
  the X as standard Office behaviour in Word, Excel and PowerPoint
  (<https://support.microsoft.com/en-au/office/manage-pane-layout-in-office-apps>),
  and the VSTO guidance says users close the pane with the X while
  the add-in must provide its own way to show/hide it again.
- No registry value or group policy for hiding the pane-options
  dropdown was found in Microsoft documentation; OMNIX does not
  write user registry/policy settings for cosmetics anyway.

Rejected: Win32 subclassing / `SetWindowLong` on Office's chrome
windows to paint over or swallow the arrow. That is unsupported,
version- and DPI-fragile, risks Office stability and accessibility
(the dropdown is the keyboard/screen-reader path to Move/Resize),
and a contract test now pins its absence from all three hosts.

Implemented instead, entirely within OMNIX's control: the in-pane
menu gained a localized **Pane** submenu — **Close pane**, **Dock
right**, **Dock left**, **Float (undock)** (fa/en) — applied by the
Excel, Word and PowerPoint task-pane services through the supported
`Visible` / `DockPosition` properties only (`Ui/PaneChrome.cs`,
`PaneChromeTests`). Close takes the exact `Visible = false` path
the Office X takes, so a running request is cancelled the same way
and the ribbon button reopens the pane; the Office X and dropdown
keep working unchanged, and Resize stays the standard pane-edge
drag. Real-Office proof of the menu actions is still issue #53.

---

## 3. Future likely bugs

Not known defects — the places most likely to break next:

1. **Real COM behaviour by Office version/bitness.** Table handling,
   content controls, shape/chart APIs, event ordering, and error codes
   differ across Office 2013–365 and 32/64-bit. Issue #53 collects
   this proof; the formula-function matrix already rejects functions
   (e.g. XLOOKUP) the detected version cannot run.
2. **WPF rendering and RTL.** Persian RTL, mixed fa/en text, long
   labels, high-DPI, dark/High Contrast themes, screen readers.
   Rendering must be checked visually in real Office, both languages.
3. **Provider live schemas and rate limits.** Model lists, streaming
   formats, typed tool schemas, 402/429/quota shapes change; OMNIX
   must fail clearly and recoverably, never half-build silently.
4. **Installer trust and SmartScreen.** Signing trust, VSTO prompts,
   certificate expiry/store placement, download reputation on a clean
   Windows machine.
5. **Formula rendering.** Locale list separators, function-name
   language, number formats can render correct formula strings wrong.
6. **Undo journal under partial COM failure.** A multi-step operation
   failing halfway must journal what already happened and roll back or
   repair; partial failure is more likely in real Office than in tests.
7. **Skill routing for novel domains.** A truly novel request may
   route to the wrong skill or compose primitives domain-wrongly; new
   domains need routing tests with realistic Dari requests first.
8. **Learning/knowledge-pack integrity.** Recipe sharing stays opt-in,
   anonymized, checksum-protected, and downgrade-proof; any silent
   upload path is a critical bug by definition.

---

## 4. Exact upgrade checklist

Follow this order for every upgrade. Do not skip steps because a
previous round was green.

### 4.1 Branch and lanes

- [ ] Branch from current `main`; record the exact starting commit.
- [ ] Split into parallel lanes with clear file ownership; one
      integrator owns conflicts and the push decision.
- [ ] Compare against proven products before building; combine their
      strengths, do not copy blindly.

### 4.2 Preflight gates (all local, before any push)

- [ ] Root-class audit: every sibling of each fixed bug checked.
- [ ] Full test suite green; exact count recorded.
- [ ] Localization gate: fa/en keys in exact parity, RTL/LTR correct.
- [ ] Roslyn compile of Office calls against real PIA15 references.
- [ ] Installer simulation (`check-installer-iss.py`), payload/GAC
      guard, Lite size gate.
- [ ] Contract needle simulation (1,036 needles, literal-safe),
      harness preflight, registration-cleanup and docs-count gates.
- [ ] Mutation checks on any gate that could pass silently while weak.
- [ ] Version scan: no three-number version anywhere user-visible.
- [ ] Claims scan: nothing claims real Office is proven while #53 is
      open; counts in docs match code.

### 4.3 Push and CI

- [ ] One snapshot push after preflight passes. Workflow files go
      through the signed-in browser route (the GitHub App lacks
      workflows permission); confirm the uploaded head is the intended
      snapshot.
- [ ] CI must be **10/10 green on the exact head commit**. Green on an
      older commit proves nothing. Red returns to preflight and the
      whole class is fixed before the next single push.

### 4.4 Merge and release

- [ ] Merge only after exact-head CI 10/10; record new `main`.
- [ ] Refresh the same **v0.1** Lite/Offline/SHA256SUMS assets while
      real Office is unproven; verify hashes after download.
- [ ] Release notes (fa/en): test count, fa/en keys, capability
      split, honest real-Office status with issue #53.
- [ ] Two-number versions only: tag, title, notes, in-program text,
      documentation.

### 4.5 Real-Office proof (issue #53)

- [ ] Install Lite on real Windows; OMNIX tab appears and auto-selects
      in Excel, Word, PowerPoint; fa/en ribbon switch without restart.
- [ ] Run the database prompts step by step (school, clinic,
      attendance/payroll, shop, English library) plus Stop and speed
      tests; verify stock derivation and sale-rate snapshot live.
- [ ] Any failure: send `omnix-bugs.json` complete (plus
      `install-events.jsonl` if the tab never appears).
- [ ] Only after this proof may the version move past v0.1 and #53
      close, together with the signing decision.

### 4.6 Cleanup policy

- [ ] After merge: delete the merged branch and finished worktrees;
      close superseded PRs and genuinely resolved issues.
- [ ] Keep issue #53 and the v0.1 release until real-Office proof.
- [ ] Delete stale docs/logs only when proven dead (no references);
      git history retains them. Keep useful runbooks and audit records.
- [ ] PR/issue history cannot be deleted; do not promise otherwise.
- [ ] Leave no branch, worktree, or document claiming a state `main`
      no longer matches.
- Salvage decisions (2026-12-21): `search_document` was ported from
  `audit/feature/office-search-retrieval` into the shipped host adapters
  (not its decorator layer), and privacy evidence binding (schema 2) from
  `audit/hardening/privacy-core-evidence-binding`, fixing that branch's
  broken guard parameter. The audit branches' separate
  `inspect_office_capability` tool was **deliberately not ported**:
  `list_office_capabilities {query}` already returns the catalog entries
  with their argument shapes, and `execute_office_capability` is the one
  governed mutation path — a second inspect tool would widen the
  whitelist and drift from the registry for no new information. Revisit
  only if catalog pages prove too coarse for weak models in real use.

---

## 5. Rules that do not change

1. The model proposes a specification; deterministic code builds.
2. `load_skill` is a gate, not advice.
3. Fix the bug class, not only the reported instance; simulate CI in
   preflight; push once.
4. Tests are not live proof. Real Office proof is issue #53.
5. Versions are two numbers only; OMNIX stays v0.1 until real-Office
   proof justifies a move.
6. Every printed number needs a gate.
7. If it fails or looks wrong, the bug monitor JSON should say so.
8. Free-first providers; no silent upload of user data, ever.
