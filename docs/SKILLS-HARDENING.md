# OMNIX skills v0.1 hardening (version stays v0.1 until proven on real Office)

Researched 2026-12-20, deepened 2026-12-22 from many sources: the open
Agent Skills standard (agentskills.io, Anthropic-origin, adopted by
OpenAI Codex, GitHub Copilot, Microsoft Agent Framework and others),
Anthropic's document skills (xlsx/docx/pptx), Microsoft Office add-ins /
Copilot agents and built-in Ribbon tab/control IDs, GitHub Office-agent
projects (office-live-mcp, gmaynez/ribbon), and self-evolving-agent
research (Reflexion, Voyager skill libraries, evaluation-gated
promotion). Sources at the end.

## Standard pack structure (all five packs, identical section order)

`skills/<id>/SKILL.md` + optional `references/*.md` (one level deep,
text only). Frontmatter: `name` (= folder, kebab-case), `description`
(what + when to use + trigger phrases — the description is the whole
trigger), OMNIX fields `id`, `version` (two numbers), `host`,
`title_en`, `title_fa`, `triggers`, `task_types`, `language`,
`priority`. Body sections, in order:

1. `## Instructions` — numbered workflow. Line 1 is always the
   conversation rule, line 2 the access rule (slice scoring bonus).
2. `## Access map` — where to read / search / call, and why (below).
3. `## Conversation rules` — exact question, no reintroduction, clean
   script, honest scope.
4. `## Learn / self-improve` — routing exclusions + safe learning.
5. `## Dari dictionary` — deep Afghan Dari, keyword-dense cluster
   lines (identity, money, stock, fuel/gold/grocery, school/clinic,
   government/payroll, correspondence/registers, everyday, input
   variants, Jalali dates). Host packs carry focused subsets;
   afghan-business carries the full dictionary.
6. `## Checks` — acceptance criteria; FORBIDDEN/NEVER lines are never
   dropped by slicing, so conversation/access/forbidden-term rules
   live there as the guarantee.
7. `## Examples` — short worked examples, reserved first in the slice.
8. `## Action / click map` — exact write surface and never-write zones.
   (excel-database adds `## Design` before the click map.)

Parser contract (`SkillPackParser`): extra sections are appended to
Instructions, so every authored section reaches `load_skill`; Checks
and Examples are parsed separately. No scripts ever (stricter than
Microsoft/Anthropic/OpenAI): deterministic execution stays in signed
C#; the loader ignores non-.md reference files. No skill-declared tool
pre-approval, no sticky auto-trigger, no silent skill updates, no
cloud-only storage, no mega-skills, no arbitrary-code escape hatch
(the `execute_officejs`-style hatch some GitHub Office agents ship is
explicitly rejected; only catalogued capabilities exist).

## Progressive disclosure, OMNIX style

- Level 1 discovery: pack ids/descriptions in the system prompt;
  unselected skills cost nothing.
- Level 2 activation: deterministic routing first (host + fa/en
  triggers, concept synonyms, typo tolerance), `load_skill` code gate
  always; the model receives a slice hard-capped at 2600 chars
  (examples + forbidden checks reserved first, instruction lines
  domain-scored by query keywords, reference lines compete for the
  leftover). Authoring consequence: keep instruction lines short
  (long lines are slice poison — they eat the budget and crowd out
  the conversation/access rules), keyword-dense, and put
  must-always-surface rules in Checks.
- Level 3 references: `references/*.md` one level deep, surfaced
  just-in-time by keyword; each pack names its reference pointer in
  its routing line (government registers, official letter, minutes,
  educational deck).

## Governed access: all info, where to read/search/call and why

The model has full governed access to OMNIX and the document; every
pack's Access map teaches the same map, host-adapted:

- Tools/settings: `list_omnix_tools` (every whitelisted tool +
  read/write governance), `read_omnix_settings` (provider/model/
  pending, language, agentMode, speed, theme, privacy, teachingMode,
  visionOverride, businessLocale, pinned skill, providers with
  `apiKeyConfigured` only, skills, tools), `update_omnix_settings`
  (allowlisted fields only, provider/model applies next request,
  always user-confirmed even in Edit, blocked in Ask). API keys and
  secrets are never exposed, asked for, or changed by the model.
  Never claim a tool/setting/access is missing without checking.
- Document read: `read_document_map` (containers/stories/slides,
  follow offsets) before naming anything; `read_document_section`
  for the exact cells/formulas/objects/story/slide/shape;
  `read_selection` for "this"; bounded whole-file extract tools.
  A partial read is never the whole file; state the scope seen.
- Search: `search_document` (literal, bounded) for a named
  person/value/formula/clause before guessing; `search_conversation`
  for earlier decisions; `search_office_reference` is educational
  only, not execution power.
- Office map: `list_office_capabilities` discovers exact implemented
  capability ids/args per host; `show_office_tool` activates the
  exact native Ribbon tab and returns the control's wired execution
  path — never simulated clicks; not-implemented controls have no
  path and the model must say so. `read_office_access` measures
  read-only/protection state. Task-oriented tools, not a COM mirror;
  context first (active document/container/selection), bounded reads,
  structured state over screenshots.
- Writes: Ask = read-only + describe; Plan = preview + confirmation
  (no second chat confirmation); Edit = apply + read back.
  Destructive/protection/revision decisions confirm even in Edit.
  One tool call per round; never claim success without its result;
  verify by read-back (verify → fix → re-verify; zero formula errors;
  a clean evaluation does not prove the range is right — spot-check
  values by hand).

## Conversation rules (every pack, line 1 + Checks)

Answer the exact question asked, directly and completely, in the
user's language (simple Afghan Dari for Dari); never reintroduce,
greet or brand mid-chat; never garbled/mixed script, third language,
or internal jargon; exact locations only from live location/read
tools; copy user numbers/names/dates exactly; missing rate/name =
one focused question or labelled placeholder; report
done/verified vs undone/unproven separately.

## Learn successful patterns, self-improve safely

Adopted pattern (Reflexion/Voyager/evaluation-gated promotion,
mapped onto OMNIX's existing learning code):

- Learn only from verified success: after read-back/postcondition
  verification, OMNIX code records an anonymized, structure-only
  recipe locally (entity/field shape + outcome; no names, amounts or
  rows), unless the user paused learning. The model never writes
  memory, skills or settings itself.
- Reuse what verified: LEARNING hints and proven template/compose
  shapes outrank improvisation on retry; reuse structure, never
  another document's data; current request + fresh read-back outrank
  any remembered pattern (decay by evidence).
- Reflect in-task: root cause from the exact tool result, fix
  exactly that, re-verify; bounded retries; never repeat an
  identical failed call or widen scope to escape an error.
- Promotion gate: the model may propose a lesson, standing
  instruction or user skill pack (`%AppData%\OMNIX\skills`, same id
  overrides bundled) in chat; only the user applies it. No silent
  self-modification of skills, settings, permissions or guardrails —
  ever. Candidate changes need the fixed-prompt eval
  (`SkillEvalTests`) plus user approval before they ship.
- Privacy: no upload/share by the model; recipe export/share and
  knowledge-pack update only from explicit user About clicks
  (checksum-verified, never downgrade); paused learning records and
  advises nothing.

## Verification

- `SkillEvalTests`: fixed fa/en prompts score routing + slice
  must-contain + cap per pack, forbidden rules survive slicing,
  references bundled/text-only, typo routing, risk tiers.
- Slice authoring is verified against the renderer: examples/checks
  reserved, conversation/access/settings/learn lines surface on
  their queries, domain dictionary lines surface on domain queries,
  every slice within 2600 chars.
- Real Windows/Office behaviour and weak-model compliance in the
  wild remain unproven until the real-machine test; v0.1 stays.

## Sources

- Agent Skills standard and best practices:
  https://www.skillopedia.ai/skills/effective-agent-skills
  https://github.com/devskale/skale-skills/blob/HEAD/docs/agent-skills-best-practices.md
  https://agentaccess.dk/what-are-agent-skills
- Anthropic document skills (xlsx/docx/pptx patterns: formulas not
  hardcoded results, recalculation/zero-error rule, visual QA):
  https://cache.directory/skills/anthropic-xlsx/
  https://agentskills.codes/blog/best-ai-skills-for-slides-docs-and-spreadsheets-2026
  https://bestaifor.me/blog/anthropic-document-skills-docx-xlsx-pptx-pdf-compared-2026
- Microsoft Office add-ins, Copilot agents, Ribbon IDs:
  https://learn.microsoft.com/en-us/office/dev/add-ins/develop/built-in-ui-ids
  https://learn.microsoft.com/en-us/openspecs/office_standards/ms-customui/18fbbd72-e04f-4814-8f9a-45b2c4cc8393
- GitHub Office-agent projects (task-oriented tools, live document,
  structured state; escape hatches rejected):
  http://github.com:443/benjaminfrombe/office-live-mcp
  https://www.skillget.dev/listings/gmaynez-ribbon?lang=en
- Self-evolving agents, evaluation-gated promotion:
  https://lyte-code.pages.dev/applied-ai/ai-c6-01-self-evolving-agents/
  https://pratikdhanave.com/blog/posts/self-evolving-agents-08-building-one.html
  https://androidexperto.com/how-to-build-a-self-improving-ai-agent-with-reflection-and-feedback-loops/
  https://lazycoder.net/ai-build-and-learn/self-improving-agents
