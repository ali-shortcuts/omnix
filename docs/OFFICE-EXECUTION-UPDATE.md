# Office execution and workspace update

## Changed

- Parse fenced and `<tool_call>omnix_tool ...</tool_call>` calls; malformed or multiple calls fail closed. The existing whitelist, cancellation, scope and write-confirmation boundaries remain enforced.
- Hide both streaming protocol markers. Report real tool start/result, without simulating ribbon clicks.
- Multiline input with up to 200px height and scrolling. Reject oversized drafts before clearing them; ignore Send while busy. Full current messages up to 65,536 characters are sent; this is not unlimited model context.
- UTF-8 TXT import within the same text limit, Copy all, and a selectable Transcript view (Ctrl+A/Ctrl+C). Individual bubbles remain separate selectable controls.
- Prioritize up to 20 recent turns within the existing request budget. A read-only conversation-search tool retrieves excerpts of earlier loaded turns for this document. Stored-history retention still applies.
- Custom Provider first; local providers last. Explicit Custom Model entry for every provider, existing editable model IDs preserved. General/privacy controls are collapsed separately; no global privacy protections removed.
- Save reports storage failure and returns to Chat only after successful persistence.
- Learn page with separate Excel/Word/PowerPoint selections and model-accessible reference search.

- Excel cell writes accept an explicit worksheet name in the active workbook. Formula writes use General format and verify HasFormula; successful table creation leaves the new sheet visible and wraps headers. These COM changes require real Excel validation beyond hosted tests.

## Reference provenance

The Excel index contains 521 distinct names from 514 nonempty linked entries in Microsoft's alphabetical index, retrieved 2026-09-21. Combined labels (such as FIND/FINDB) are separated; the index label typo BETA.INVn is normalized to BETA.INV. The count is a documentation snapshot, not a promise that every version supports every function. Only names and official links are embedded; no Microsoft descriptions are copied wholesale.

- https://support.microsoft.com/en-us/excel/excel-functions-alphabetical
- https://support.microsoft.com/en-us/word/use-a-formula-in-a-word-table

Word formulas are fields and are not the Excel function engine. PowerPoint is not a worksheet-function engine. The reference does not grant new Office write abilities.

## Limits and validation

This update does not implement universal ribbon automation or unrestricted full-document vision. Existing bounded structural reads and captures remain scoped to the active document; headers, comments, embedded objects and other unsupported areas must not be represented as fully visible. Existing write tools remain the supported execution surface. Agent Router credentials and every remote model cannot be validated without the user's configured service.

Windows build/runtime acceptance must pass before publishing an installer. GitHub-hosted checks do not substitute for installed Excel/Word/PowerPoint tests across Office versions. UI XML and whitespace checks are only preliminary validation, not runtime proof.


## Live workspace and provider-tool compatibility

- Chat bubbles now resolve/copy theme brushes into the FlowDocument itself so dark-mode
  text does not fall back to black when Office hosts WPF without a normal Application
  resource tree.
- The tool-call parser accepts the existing OMNIX fenced/XML protocol plus provider-native
  textual calls such as `<|tool_call_start|>[write_to_cell(...)]<|tool_call_end|>`.
  Parsing remains data-only: no reflection/eval is used, only one call is accepted, and
  the normal whitelist, scope guard and write confirmation still apply.
- Provider-native tool protocol markers are filtered from streaming UI output.
- Chat contains no thinking/activity box and no status line: only elapsed seconds while
  busy (Ali, v0.3). Live follow-along belongs on Excel itself (active sheet/cell and
  ribbon switching by the build engine); full activity stays in the internal monitor log.
  The installer is English only; the pane UI remains fa/en.
- Excel/Word/PowerPoint host adapters implement visible execution: OMNIX activates the relevant
  native Ribbon tab when possible and brings the real worksheet/range, Word range, or slide/shape
  into view before/after the actual operation. Object-model writes are never misrepresented as
  fake Ribbon-button clicks.
- The system prompt is rebuilt from live Office context before every provider/tool turn, so after
  a sheet/selection/slide change the model is explicitly reminded that it is operating through
  OMNIX inside the current Excel/Word/PowerPoint document.
- Learn now has a local English/Persian selector. This changes the reference presentation
  only; installer and provider/settings behavior are unchanged.


## Provider/model diagnostics

Settings has one simplified model flow for preset and Custom
(OpenAI/Anthropic/Gemini-compatible) providers alike:

- **Detect models** retrieves the provider-advertised catalog into the
  **Models** selector and lists every model below it with status
  **Unknown**; discovery alone is not proof that inference works. An
  endpoint that lists no models (404/405/501 or empty, common for custom
  servers) says so honestly — a typed exact model ID stays testable and
  selectable.
- **Test model(s)** is the only test action: it checks the
  connection/catalog, then sends exactly one tiny document-free OMNIX
  tool-calling probe to the selected model and every detected model
  (bounded concurrency, per-model timeout, Stop keeps finished rows;
  the disclosure under the button states one small request per model).
  A hard connection failure (401/402/429/network/timeout) marks every
  row without spending a request per model. Each model is then listed
  as **Working**, **Text only**, or **Not working** with a concise
  reason; the selection is never auto-switched — the user selects a
  working model.

## Broad Office capability engine

OMNIX now exposes a queryable, host-specific Object Model capability catalog through
`list_office_capabilities` and a single validated mutation boundary
`execute_office_capability`. The catalog now contains **323 implemented operations**:
**161 Excel**, **83 Word**, and **79 PowerPoint** (including picture insertion in all
three hosts, Excel pivot tables/sparklines/paper setup, Word/PowerPoint native charts,
Word style creation, and PowerPoint sections/transitions; see
`docs/CAPABILITY-COVERAGE.md`), in addition to the existing bounded read,
Vision, table-building, formula, formatting, notes, and slide tools.

The capability engine covers major professional surfaces including worksheet/range/data validation, conditional formatting, workbook/worksheet protection, calculation, outline/grouping,
filters, sorting, names, tables, charts and page layout in Excel; editing, font/paragraph styles,
lists, tables, headers/footers, bookmarks, comments, review/revisions, references and page layout
in Word; and slides, shapes, text, tables, arrange/z-order, links, notes, animation and transitions
in PowerPoint.

This is deliberately **not** an unrestricted Office escape hatch. Arbitrary `ExecuteMso`, VBA/macro
execution, Trust Center/security changes, shell/registry access, and arbitrary file-system access
remain unavailable. Every catalogued mutation still goes through document-scope validation,
preview, explicit user confirmation, real Office Object Model execution, and visible target reveal.


## Native provider tool runtime

OMNIX no longer relies only on models reproducing a textual `omnix_tool` block correctly.

- OpenAI-compatible providers, Anthropic-compatible custom endpoints and Ollama receive
  per-tool typed `tools` schemas (one function per whitelisted tool, `Tools/ToolSchemas.cs`;
  parallel calls disabled where the dialect supports it). The legacy single `omnix_tool`
  wrapper is still decoded for compatibility.
- Gemini keeps the single `omnix_tool` wrapper declaration: its schema dialect has no
  "any" type, so typed cell values would be forced to strings; the wrapper's `args_json`
  preserves JSON types exactly. Native `functionCall` responses are parsed.
- If a compatible endpoint explicitly rejects the native tool-schema fields with a request-shape
  error, OMNIX retries that provider turn once using the legacy textual protocol. The whitelist,
  document scope and write confirmation boundaries do not change.
- Native/text tool names are conservatively normalized only when they resolve to an existing hard
  whitelist entry. Multiple parallel calls, malformed argument objects and invented tools fail
  closed and receive bounded repair turns.
- Explicit create/edit requests run an authoritative Office preflight. A model may not finish a
  mutation request as prose-only output before attempting a real write. If bounded repair fails,
  OMNIX reports a runtime failure instead of fabricating a table, VBA macro or success claim.
- Gateway diagnostics record response kind, sanitized tool name, whitelist/write classification and
  success/failure counts. Tool arguments, API keys and Office document content are not logged.
- A successful write is no longer sufficient for a success answer. The latest Office mutation is marked
  unverified until a subsequent real Office read tool reads back document state. If a provider tries to
  finish before read-back, the Gateway issues bounded verification-repair turns; repeated failure returns
  an explicit incomplete/runtime result instead of claiming that the workbook/document/presentation is done.
- Legacy textual fallback tool names may include common provider namespaces (for example
  `omnix.write_to_cell`); normalization is accepted only when it resolves to an existing hard-whitelisted
  canonical tool. This improves compatibility without expanding the executable surface.

## Runtime diagnostic journal

OMNIX now records a dedicated privacy-preserving execution trail for troubleshooting real provider/tool failures:

- `%LOCALAPPDATA%\OMNIX\logs\runtime-journey.log` is a concise human-readable timeline.
- `%LOCALAPPDATA%\OMNIX\logs\runtime-events.jsonl` is a structured event stream for reconstruction.
- Each request receives a short correlation/trace id. Provider rounds, native/text tool parsing,
  whitelist decisions, protocol/mutation/verification repair turns, tool dispatch, preview,
  confirmation, Office apply, visible target reveal, read-back verification, latency and final
  completion/abort status are correlated through that id.
- The structured log records tool/capability identifiers and status metadata only. It does **not**
  log prompts, chat/history text, Office cell/document content, tool argument payloads, API keys,
  custom Base URLs, provider response bodies, or stack traces.
- `OMNIX-Diagnose.bat` surfaces the tail of both logs so a failure report can be sent without
  copying settings or chat-history files.

The runtime journal is diagnostic evidence, not a second execution engine: it cannot authorize a
tool, bypass confirmation, or expand the whitelist.

## Capability expansion in this revision

The catalog adds ten practical Object Model operations while preserving the same confirmed mutation
boundary: Excel worksheet delete/copy, bounded full range clear, chart type/source changes; Word
selection highlight/clear-formatting and hyperlink removal; PowerPoint master-background control
and text-frame margins.
