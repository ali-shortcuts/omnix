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
  real cell value/formula/heading text. VerifyAll re-runs all
  checks after every stage, so identical repeats dedupe and any
  changed actual always emits — that repeat flood is what dropped
  events before.

## No dropping during a database build

A build session (`BugMonitor.BeginBuildSession`, opened by the
gateway for a predicted database-build request and nested by
`build_database` itself) makes recording no-drop:

- Every accepted event is appended **live** to
  `omnix-monitor-spool.jsonl` before deferral/dedupe/trim, with no
  rotation and no cap. The spool is included whole in the sendable
  report (`monitorSpool`).
- Caps raised for the session: events/breadcrumbs/deferred
  5,000/3,000/1,024 → 50,000; pending batches 1,000 → 10,000;
  document 16 MB → 24 MB (under the 32 MB read cap); shadow queue
  and doc 5,000 → 50,000; dual/shadow journal rotation off.
- Spool failures are counted (`spoolFailuresSession` in the
  export), never silent.

Outside a build session the historical caps still apply to the
document/breadcrumbs (disk and Office memory are finite); the
spool guarantee is scoped to builds, as ordered.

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
