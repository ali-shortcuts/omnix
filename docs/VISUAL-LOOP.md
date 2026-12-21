# Visual verification loop (computer-use, hybrid)

## Decision

OMNIX acts through the Office COM object model (exact, fast, undoable) and
*sees* through bounded captures of the current Office view. There is no blind
mouse clicking, no synthetic keyboard control, and nothing outside Office is
ever touched. UI Automation is not used (see below). Stop (the request
CancellationToken + document-scope validator) is honoured before capture,
after capture, and before any repair write, exactly as for every other tool.

## How the loop runs

1. A tool result is produced as before, including structured self-verification
   (native postconditions re-read). That stays authoritative.
2. `VisualLoop.Decide` (pure logic, `src/OMNIX.Core/Tools/VisualLoop.cs`)
   decides whether to also capture the current view:
   - `build_database` success → capture (`DatabaseComplete`).
   - `build_database` partial failure → capture (`Failure`), so the model sees
     the partial state it must repair, not a duplicate rebuild.
   - Layout-sensitive writes (`create_data_table`, `format_range`,
     `insert_slide`, `rewrite_selected_text`, and `execute_office_capability`
     chart/table/textbox/shape/picture/pivot/sparkline creation, slide
     add/duplicate/layout/background, TOC/caption/content-control,
     header/footer set) success or failure → capture. The id list is
     registry-checked (dead id `image.insert` removed; real
     `shape.textbox`/`table.add`/`chart.insert`/`pivot.create` added).
     `paragraph.write`/`shape.text`/`table.cell_text` are deliberately
     excluded: document/deck builds repeat them per paragraph/slide,
     and the finished result is captured once at `verify_execution_plan`.
   - The last capture of the budget is reserved for the finished
     result or a failure (`capture_reserved_for_final`): per-slide
     layout captures can no longer spend all 3 before the completed
     deck/document is looked at.
   - `verify_execution_plan` success → capture (`FinalResult`): one
     screenshot of the finished result after a multi-step job verifies,
     not per-step captures. Failure → capture of the state to repair.
   - Everything else (cell writes, formulas, highlight, notes, reads) → no
     capture; structured re-read already proves those.
   - Nothing written (`WriteNotStarted`: spec error, plan rejection, user
     cancel) → no capture; there is no new layout to inspect.
   - Database stages are *not* captured individually: each stage is already
     postcondition-verified, and per-stage images would flood cost, privacy
     surface and time. The capture happens once at build completion/failure.
3. Before looking, the selection is moved to the finished result
   (`RevealOperation` Verify stage; database builds reveal their last —
   summary/final — stage), so Excel captures the built range, PowerPoint
   that slide, Word that view. Host captures stay bounded as before
   (Excel selection cell cap, PowerPoint 1280×720, Word selection) plus a
   6 MB PNG cap (`VisualLoop.MaxCapturePngBytes`); an empty/oversized
   capture is dropped and the structural check below runs instead.
4. The PNG rides the existing `ToolResult.CapturedPng` path into the next
   provider turn, with a short verdict prompt (fa/en, user's UI language):
   judge layout only — overlap, cut-off text, misalignment, frame/line and
   chart/table look; if fine, say so briefly and finish; if not, at most
   the remaining safe fixes, then stop and report. Data/formulas must
   never change because of the image.
5. Bounded repair, enforced in code (`ToolExecutor`), not just in the prompt:
   - At most **3 automatic captures** and **2 visual repairs** per request
     (`ResetVisualLoop` at request start in `AiGateway.ChatAsync`).
   - A visual repair is only `format_range` carrying nothing beyond target +
     `autofitColumns` / `autofitRows` / `wrapText` / alignment keys
     (`VisualLoop.IsSafeVisualRepair`). Any other key makes it a normal
     write under the normal confirmation policy, not an automatic repair.
   - The same fix kind + target is never replayed.
   - A repair write is itself layout-sensitive, so it triggers a fresh
     capture (within budget): capture → fix → capture → fix → capture is the
     longest possible chain. It cannot loop forever.
   - Repairs still pass preview/confirmation policy like any write
     (routine-format auto-apply only when the user enabled it).

## Vision capability + privacy

Models differ: not all accept images, and sending one to a text model
errors the whole request. Routing is one pure function
(`VisualLoop.RouteVision`, tested) behind `VisionCapability.Effective`,
which every adapter's `SupportsVisionNow()` now calls with its own
evidence as flags — so the gateway probe, the strip-guard, PrivacyGate
routing, failover and adapter send-guards all agree. Precedence:

1. **User override** in Settings → Execution → "Model vision"
   (Auto / Vision: yes / Vision: no, fa/en; `OmnixSettings.VisionOverride`,
   default Auto, old settings files deserialize as Auto). Yes/No always win.
2. **Live provider flag** saying yes (OpenRouter/Hugging Face catalog
   image-input lists, Gemini, per-adapter pattern checks, custom-endpoint
   probe/config).
3. **Known-model table** (`VisualLoop.KnownVisionModels`, dated
   `KnownVisionTableDate` = 2026-12-19, consolidated from the adapter
   checks and dated ProviderPresets notes): provider-scoped patterns
   (e.g. groq scout/maverick, zai glm-4.6v) then generic vision families
   (gpt-4o/4.1/5, claude, gemini, pixtral, llava, qwen*-vl, -vl, …) then
   known text-only families (gpt-oss, glm-4.7/4.5-flash, deepseek, …).
   First match wins; maintain by editing the table and its date.
   This is what lets compatible presets (zai/qwen/kilo/…) capture at all:
   they previously reported no vision unconditionally.
4. Provider flag saying no (e.g. Cerebras).
5. **Unknown → no vision** (fail safe). No image is captured or sent.

- Capture happens only when routing says vision AND the privacy gate
  allows sending document content to that provider (approval runs before
  `SendAsync`, per provider identity; LocalOnly routing only ever
  resolves a local provider). Non-gateway callers get no automatic check
  (probes null = fail closed).
- If the model changes mid-request (failover) to one without vision, the
  gateway strips the image from the tool-result turn, keeps the structured
  result, and tells the model the check was structural. A capture can
  never break a verified build. (User-attached images keep the previous
  explicit error.)
- Known limit, shared with existing capture tools: the cloud-send approval
  dialog names the provider and document context, not "an image of the
  current view" specifically. Making that explicit is future UI work.
- **Clipboard is never clobbered.** Excel `CopyPicture` and Word
  `CopyAsPicture` write to the user's clipboard, so both run inside
  `ClipboardGuard`: every format is snapshotted (detached, ≤32 MB)
  first and restored afterwards (empty clipboard → cleared, so the
  capture image is not pasted by accident). Locked clipboard,
  unrestorable format, or oversized payload → capture is skipped and
  the structural check runs instead. Decision logic is pure
  (`VisualLoop.DecideClipboardCapture`, tested). PowerPoint
  `Slide.Export` / Excel `Chart.Export` never touch the clipboard.
- Capture failure is advisory: it is logged/journalled and never turns a
  verified write into a failure. Cancellation/scope loss always propagates.

## No-vision fallback: structural layout check

When routing says no vision, the same completion/layout/failure moments
run a structural check instead of capturing (`VisualLoop.StructuralCheck`,
pure, synthetic-data tested; same per-request budget and safe-repair
bounds as captures). `ToolExecutor` re-reads what the existing adapters
expose, bounded: content lengths per column from the current selection
(or exact headers/rows/title for `create_data_table`), title length, and
chart/table/shape counts from the document map. Values themselves are
never copied into the report — only lengths/counts/positions.

Scoring flags: column/table-column too narrow for its content (known
width, no wrap), far-too-wide columns, very long text where width is
unknown, title longer than its merged width, tiny row heights, hidden
rows/columns, print area excluding content columns, chart with zero or
>8 series, very long Word paragraphs, long tables without repeating
headers, tables wider than the page, shapes beyond slide bounds, text
shapes overflowing their frame or using tiny fonts, heavily overlapping
text shapes. The short fa/en report always states
"Visual check was structural (model has no vision)" /
«بررسی ظاهری ساختاری بود (مدل تصویر نمی‌بیند)», is appended to the tool
result with the same bounded safe-fix instruction, and the model must
repeat that disclosure in its final report.

Adapter reads now expose the real metrics (`IStructuralLayoutHost`,
bounded, lengths/counts/positions only): Excel column widths/wrap/hidden,
row heights/hidden, merged-title width, print-area span vs content
columns, chart series count; Word paragraph lengths, table column widths
vs cell content, header-repeat on long tables, table width vs page
content width; PowerPoint slide size, shape bounds, rendered-text
overflow (`BoundHeight` vs frame height), smallest font, table columns.
`ToolExecutor` merges these with exact `create_data_table` lengths
(`VisualLoop.MergeStructural`). Unknown metrics still skip, never guess.

## Action indicator

- The real Office selection already follows the target (`RevealOperation`:
  sheet/range/slide selection + relevant ribbon tab via `ActivateTabMso`).
- The pane status line now also names the concrete target, e.g.
  `Applying · create_data_table · مکتب!A1:F20`, and database stage lines carry
  their sheet/range. The label is sanitized, length-capped, local-only, and
  never sent to a provider.
- A "Checking layout / بررسی چیدمان" phase shows while capturing.
- **No highlight flash.** Flashing a fill would have to restore the original
  fill exactly (mixed fills, themes, conditional formatting), would pollute
  the native undo stack, and could leave residue if Stop lands mid-flash.
  Selection + status line already show where the agent acts; the risk/benefit
  of a flash is negative. Revisit only with a COM-safe overlay mechanism.

## Speed audit

Pacing points: before dispatch (inspect), before apply, after apply
(verify reveal), and per database stage (apply + verify). Presets were
Slow 1500 / Normal 800 / Fast 300 / Instant 1 ms, clamped to ≥1 ms — so
"Instant" still paid `Task.Delay(1)` ≈ 15 ms of Windows timer granularity at
every point, and Fast paid 300 ms × 2 per database stage (≈12 s of pure
waiting on a 20-stage build).

Now (`VisualLoop.EffectivePaceMs`):
- **Instant (≤1 ms setting): 0** — no timer wait; one dispatcher yield at
  Render priority so the selection reveal can paint and Stop can run.
- **Fast (300 preset): 40 ms** — selection movement stays perceptible,
  ~7× faster than before. (A custom slider value of exactly 300 also maps
  to the fast band; other slider values 100–2000 are honoured as chosen.)
- Normal/Slow/custom unchanged; teaching mode still forces ≥800 ms per
  step (the 800 ms floor). This is disclosed in the UI, not silent: the
  composer speed button tooltip (`S.Speed.TeachingFloor`, fa/en) and the Settings
  teaching-mode hint both state that Fast/Instant cannot go below
  800 ms while teaching mode is on.
- Other delays audited and intentionally kept: provider retry backoff
  (`Resilience.cs`, network politeness, not pacing), privacy-gate probe
  timeout. `Agent/ExecutionPlan.cs` has a `Task.Delay(1)` per verification
  check — same timer-granularity cost in Instant mode; it is outside this
  change's ownership and is flagged for the coordinator.

## UI Automation fallback: not implemented, on purpose

What COM already reaches: ribbon tab activation (`IRibbonUI.ActivateTabMso`,
used by every host adapter), selection/navigation, all document mutation,
capture rendering. The remaining UIA candidates would be ribbon *buttons*
and modal Office dialogs.

Why not now:
- **Dialogs are a safety boundary, not an obstacle.** The dialogs that block
  COM are typically security/confirmation prompts (macro security, protected
  view, save/overwrite, credential prompts). Auto-dismissing them with UIA
  would defeat exactly the protections the user relies on. The few benign
  ones are already handled in COM (e.g. `DisplayAlerts` toggling with
  restore, in the host adapters).
- **Ribbon buttons add nothing COM lacks.** Every command OMNIX needs has an
  object-model equivalent that is exact and undoable; invoking the button
  instead would be slower, focus-stealing, and version/locale-dependent
  (UIA names change with Office language and build).
- **Cost/weight:** UIA needs `UIAutomationClient` references, tree-walking
  on the Office STA, and careful timeouts so a hung dialog cannot hang
  Office — real weight and hang risk for zero capability gain today.
- **Scope creep risk:** a general UIA invoker is one step from arbitrary
  desktop control, which this product explicitly refuses.

What would be needed if a concrete COM-unreachable, non-security element
ever justifies it: a hard allowlist of (host, control id, action) triples —
never name-based search across the desktop; invoke only inside the Office
window that owns the request document; bounded wait with Stop honoured;
journal every invocation; real-Windows test matrix across Office versions
and fa/en UI languages. Until such a case exists, UIA stays out.

## Unproven on real Windows

- Capture quality/timing of `CaptureCurrentViewAsImage` right after a staged
  build (does the rendered view include the final stage's formatting?).
- Dispatcher-yield paint behaviour in Instant mode (selection visible vs
  flicker) and Stop responsiveness during a long synchronous COM stage —
  Stop is honoured between operations, never mid-COM-call.
- Vision models' actual layout judgement on fa/RTL sheets (merged title
  rows, Jalali dates) and whether 40 ms Fast pacing feels right.
- The full chain capture → repair → re-capture with a real vision provider,
  including the confirmation dialog flow in Plan mode (legacy ConfirmEveryWrite
  checkbox removed; Ask/Plan/Edit supersede it).
- Final-result targeting: does revealing the last database stage reliably
  select the summary/built range before capture on real Excel, and does a
  passed verify leave the selection on the finished result?
- Known-model table accuracy per provider (dated 2026-12-19; catalogs
  change) and the Settings vision override combo in the real pane.
- Structural fallback on a real no-vision model: report usefulness and
  whether models repeat the structural disclosure in the final reply.
- Clipboard snapshot/restore with real payloads (Excel range copy, image,
  file drop, delayed-rendering OLE) and the skip-capture path when a
  format cannot be detached.
