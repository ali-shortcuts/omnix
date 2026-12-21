# Cross-app handoff, read-only citations, skill picker (v0.1)

Three user-controlled additions in the chat pane toolbar (skill picker +
Share/Receive context), all opt-in and bounded. Real Windows/Office
behaviour is unproven until tested on a real machine.

## Cross-app context handoff

Share context in one Office app (e.g. Excel), then Receive context in
another (e.g. Word) to attach that snapshot to your next message.

- **Opt-in both sides.** Sharing shows the exact preview first and stores
  nothing on Cancel. Receiving shows the same preview; Attach uses it for
  one message only, Discard deletes it, Cancel leaves it until expiry.
  Nothing is read from or sent to another app automatically, and sharing
  itself sends nothing to any provider (the normal privacy gate still
  governs the message it is attached to).
- **Privacy.** Document name only (never a file path); selection/values/
  headings/notes preview, hard-capped at 4,000 chars, secrets/paths/URLs
  redacted; formulas and named ranges are excluded. One packet at a time,
  30-minute expiry, one-shot consume, different-host only (a packet cannot
  re-enter its source app). At rest it is DPAPI-protected for the current
  Windows user under `%LOCALAPPDATA%\OMNIX\handoff\packet.dat`; if DPAPI
  is unavailable on Windows, sharing fails rather than writing plaintext.
- **Model side.** The attached block is fenced as untrusted data with a
  read-only source citation (host/document/container/address); it grants
  no write access to the source document. It is cleared after one send,
  on document switch, and on New/Clear chat.

## Read-only citations

`read_document_section` results now carry deterministic source chips
(Excel sheet/range, Word `¶n`, PowerPoint slide/shape) derived from the
validated tool arguments, so Ask-mode answers are traceable. Chip clicks
navigate in all three hosts through the existing inspect/read reveal
paths only — never a write tool, in any Ask/Plan/Edit mode. Targets are
validated before any COM call: Excel addresses must be unqualified A1
(qualified `[Book]Sheet!A1` is refused), paragraph/slide indexes are
bounded, and a named PowerPoint shape navigates to its slide.

## Skill picker

The Skill combo defaults to **Auto** (existing deterministic routing).
Picking a skill pins exactly that host-compatible pack for the pane
(including Ask/read-only requests) until changed back to Auto, the
document switches, or the pane closes; it is never persisted. Unknown or
other-host pins fall back to Auto. Pinning only loads know-how: the
`load_skill` gate, Ask/Plan/Edit mode, and write confirmation are
unchanged.
