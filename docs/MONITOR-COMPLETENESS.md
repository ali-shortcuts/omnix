# Monitor completeness (lane D) — one complete monitor, two witnesses

Ali evidence (real Excel, v0.2): the monitor missed prompt/response
text (only char counts), had no formula text, no expected/actual in
verification, and dropped 5,531 events in one database build
(5,230 by the breadcrumb cap). Clarification: record **every action
live with expected/actual**, no dropping during a build, and decide
one vs two monitors by evidence.

## Audit of the three recorders (code evidence)

| Recorder | What it stores | Live? | Drops how |
|---|---|---|---|
| BugMonitor (primary) | Full event JSON document `omnix-bugs.json`, capped 5,000 events / 16 MB, breadcrumbs identity-only capped 3,000, info deferred/coalesced, repeats deduped | Mostly; info deferred ~1.2 s | Event/byte/breadcrumb/deferred (1,024)/pending caps — the 5,531 dropped |
| ShadowMonitor | Same batch duplicated to `shadow/omnix-bugs-shadow.json`, breadcrumbs stripped to a count, strings cut at 32,768 | No — flush debounced 5–30 s | Same 5,000 doc cap + 5,000 drop-oldest queue: drops/delays exactly what the primary drops |
| DualMonitor | Identity only (`id/seq/severity/category/operation/status/outcome/fingerprint/host/trace` + SHA-256 hash chain) in `omnix-bugs-second.jsonl` | Yes, append per event | Rotation at 5 MB deletes oldest generation; mutex timeout counted dropped. No content at all: no prompt, response, formula, expected or actual |
| Runtime journal | `runtime-events.jsonl`, rich chat text, detail capped 900 chars, token fields capped 100 chars | Yes | Line >65,536 chars becomes an oversize marker (text lost); rotation deletes generations |

Conclusion from the evidence: neither second recorder can
reconstruct what happened. The shadow is a delayed duplicate with
the same caps; the dual stream can only prove a gap exists. Their
disagreement machinery (eviction allowances, false-disagreement
fixes across many monitor rounds) mostly reconciles losses the caps
themselves caused.

## Decision

**One complete monitor**: BugMonitor plus its append-only
build-session spool (`omnix-monitor-spool.jsonl`) is the source of
truth. Shadow and Dual stay **only as witnesses** — shadow for
corrupt-primary reseed, dual for gap/tamper disagreement — because
that recovery/integrity value is proven in code
(`RestorePrimaryFromShadow`, `ReconcileAndRepair`, hash-chain
comparison at export/self-check). Completeness must never depend on
either. Removing them outright would delete proven recovery and
break the export/self-check contract for no completeness gain;
keeping them as co-equal "second monitors" was the false promise.

During a build session both witnesses get raised caps / rotation
off so they do not diverge falsely, and the shadow is flushed when
the session ends.

## What is recorded now

- **Full prompt** per provider round (`prompt_text`/`promptText`,
  131,072 cap): system + history + current turn as composed at the
  gateway, live before the send. **Full model response**
  (`response_text`/`responseText`, same cap) including native
  tool-call names/arguments. Both gated by the disclosed
  `MonitorFullChatText` opt-out (default on) and secret-redacted
  (`LogRedactor.RedactForExport`) in the journal and again in
  BugMonitor; API keys are headers, never prompt text, and any
  secret-shaped text inside is redacted. User/model chat text
  (`chat_text`) is unchanged for compatibility.
- **Every action live with expected/actual** (`action_result`,
  `expectedText`/`actualText`, 16,384 cap each): every tool call
  (expected = tool + exact arguments, actual = success/writes +
  result text; cancelled/error paths included) and every database
  stage (expected = stage id/description/args, actual = outcome).
- **Formula text written** (`formula_written`/`formulaText`,
  8,192 = Excel limit): every distinct formula in a write tool's
  arguments and in each applied database stage, with sheet/address
  when known and an occurrence count (row formulas are not one
  event per cell).
- **UI clicks** (`ui_click`, existing particle-per-click) are
  spooled during a build like everything else, and programmatic
  repeat suppression (`show_*`, `reference_changed`) is disabled
  inside a build session.
- **Verification expected vs actual** (`verification_check`):
  every plan check (expected = exact check JSON, actual = failure
  text or readback-matched) plus Excel readback particles with the
  real cell value/formula/heading text. The final VerifyAll pass
  re-checks only deferred/waived/never-passed steps
  (`onlyUnpassed`); identical ledger repeats dedupe and any
  changed actual always emits.

## No dropping during a database build

A build session (`BugMonitor.BeginBuildSession`, opened by the
gateway for a predicted database-build request and nested by
`build_database` itself) makes recording no-drop:

- Every accepted event is appended **live** to
  `omnix-monitor-spool.jsonl` before deferral/dedupe/trim, with no
  rotation during the session. The spool is included in the
  sendable report (`monitorSpool`, newest 64 MB / 50,000 events).
  Between sessions the file is bounded: an outermost session
  start trims an oversize spool to its newest 32 MB behind a
  `spoolTrimmed` marker line, trimmed lines counted as dropped —
  unbounded growth (every write now spools) would fill the disk
  with evidence past the export tail that could never be sent.
  A bare `write_tool` session end does not synchronously flush
  the shadow/pending documents (that rewrote both whole
  documents after every write); its evidence is live in the
  spool and the timers/export/shutdown flush land the
  documents. Request-scoped sessions still flush at end.
- Caps raised for the session: events/breadcrumbs/deferred
  5,000/3,000/1,024 → 50,000; pending batches 1,000 → 10,000;
  document 16 MB → 24 MB (under the 32 MB read cap); shadow queue
  and doc 5,000 → 50,000; dual/shadow journal rotation off.
- Spool failures are counted (`spoolFailuresSession` in the
  export), journaled to the drop-counter sidecar immediately,
  merged into `droppedByReason` as `spool_append_failed`, and
  named in `exportIncompleteReasons` — never silent, and a
  crash cannot erase the loss.
- Rich text over its cap (prompt/response/expected/actual)
  truncates head+tail with an explicit middle marker, not
  head-only: the current user turn at a prompt's tail and a
  tool result's final error line survive. Each segment is
  redacted with secret headroom past its cut.

Outside a build session the historical caps still apply to the
document/breadcrumbs (disk and Office memory are finite); the
spool guarantee is scoped to builds, as ordered.

Lane B widened the session scope after Ali's v0.3 file (272
dropped, reveal = ribbon + hash only): any likely-mutation
gateway request and every individual write tool now run inside
a no-drop session, so an unpredicted mutation spools its
prompt/response/actions/reveals too. Reveal particles carry the
exact target — nested capability args, qualified `Sheet!A1`,
destination-style keys, Word paragraph/story, PowerPoint
slide/shape — and Excel `live_follow` journals the exact
sheet/cell shown plus the intended target when throttled,
skipped or failed; Word/PowerPoint journal `live_follow`
attempts (they journaled nothing). A mid-stream provider
error/cancel records the partial response (`partial=true`),
finish-error replies are recorded before the throw, the prompt
record names the native tools offered, and a non-whitelisted
tool rejection records expected (tool + exact arguments) vs
actual like every other action.

Cycle8 speed/monitor lane: batched model writes
(`format_range` ranges, `insert_formula`/`write_to_cell` cells,
`validation.batch` items) now reveal/journal their exact first
target instead of ribbon + hash; the spool serializes each event
in place instead of deep-cloning it (a prompt-sized event was
walked three times per append on the caller's thread); deferred
and pending cap trims are one-pass instead of `RemoveAt(0)`
victim loops that stalled the recorder gate quadratically at
the 50,000 build cap; Dari/Pashto secret labels that leaked
verbatim — `کد تایید من …` OTP, `عبارت بازیابی:` recovery
phrase, Pashto `پټنوم:` — are redacted.

Cycle9 speed/monitor lane: the per-sheet cosmetic finishers
(tab colour, freeze, print setup, banding) batch across sheets
in one `items=[{sheet,...}]` stage each instead of one stage
per sheet; the stage journal line carries `items=N` beside the
exact first target, the full item list rides the stage
action-result args, and a failed sheet is named in the
aggregate stage warning while the other sheets still apply.
Compiled-stage reveal no longer parses and re-serializes the
full stage payload (every sample row) just to show sheet/cell.

Cycle11 speed/monitor/CI lane: compiled stage counts are pinned
per template (26-76 stages, deferred verify-once share >50%,
full-calc stages at most one in three) so per-column stage
explosion fails in tests, not on real Excel; the write-tool
no-drop session check normalizes dialect tool names
(`functions.build_database`) so spooling never depends on caller
order; the harness-preflight CI gate's quadratic regex/scan
hot spots were cut (154.7 s -> 26.4 s locally, identical 97
checks and identical signature set), and the windows-smoke PR
path filter now covers `src/**` + `install.ps1` instead of only
csproj files.

Cycle12 speed/monitor/CI lane: typed validation batches across
sheets in 12-item `validation.batch` chunks instead of one stage
per entity (items already named their sheet; every item and its
no-errors check is kept, landing after the last create so lookup
sources exist); apply is per-item best effort with an aggregate
failure naming every failed `sheet!address`, and the safety
preview names each item's sheet instead of bare ranges. Chat
activity/provider posts from background threads queue at
Background dispatcher priority, below Input, so per-stage updates
cannot preempt pane clicks. CI-predict: windows-smoke PR paths
cover the embedded payload (`knowledge/**`, `skills/**`,
`OMNIX.sln`), and the acceptance-scripts reference gate plus the
test-harness inclusion ratchet — previously run by no workflow —
join the database-tests gates job.

Cycle13 speed/monitor/CI lane: header design (title,
header, totals style, summary styling) batches across
sheets in `ds-hdr-batch` format_range stages instead of
one stage per sheet (shop 42 -> 38 stages, fuel_station
73 -> 66; ranges items name their sheet, preview/apply
honour the per-item sheet and validate every item on
its own sheet before the first write, single-sheet
specs keep the original stage). The stage journal
detail now names exact `sheet!address` targets for
`ranges` and `cells` batches too, not only capability
`items`. Chat bubble streaming/result/citation/journal
posts, transcript theme re-render, model-probe
callbacks and update-download progress queue at
Background dispatcher priority, below Input (cycle12
covered activity/provider only). CI-predict: a test
now fails if any `build/check-*.py` gate is not wired
into database-tests, so an orphan gate cannot recur
silently; this cycle adds no workflow changes.

## Known limits (honest)

- `runtime-events.jsonl` still replaces a >65,536-char line with an
  oversize marker; the full prompt/response lives in the bug
  document and the build spool.
- Prompt is the gateway composition; provider adapters may
  budget-truncate it further before the wire.
- Export re-redaction trims rich-field leading/trailing whitespace
  (existing chat-text behavior); document and spool preserve it.
- Real Excel/Windows proof is still Ali's machine: COM readback
  particles compile only in the VSTO build.
