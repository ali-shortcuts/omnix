# Agent skills + computer-use research (checked 2026-12-19)

What published agent "skills" for spreadsheet/document/presentation work look
like, what computer-use agents actually do today, and what OMNIX took from
each. All skill text in `skills/` is OMNIX's own writing; external skills are
cited as inspiration only, nothing is copied wholesale.

## 1. Published agent skills

### The format (Anthropic → open standard → OpenAI/Codex)

Anthropic introduced Agent Skills in October 2025 and published the format as
an open standard in December 2025. A skill is a **folder** whose required file
is `SKILL.md`: YAML frontmatter (`name`, `description`) followed by Markdown
instructions, plus optional `scripts/`, `references/` and `assets/`. The core
idea is **progressive disclosure** in three levels: (1) only each skill's
name+description sits in context at startup (~100 tokens/skill), (2) the
`SKILL.md` body loads when a task matches the description (keep under ~5k
tokens / 500 lines), (3) bundled files load or run only when the instructions
point to them — scripts cost only their output. The `description` is therefore
the router: it must say what the skill does *and* when to use it, front-loaded
with the words a user would type. Spec constraints: `name` 1–64 chars,
lowercase/hyphens, matches the folder; `description` ≤1024 chars; optional
`license`, `compatibility`, `metadata`, experimental `allowed-tools`.

OpenAI's Codex adopted the same open format: repo skills in `.agents/skills`,
user skills in `$HOME/.agents/skills`, admin skills in `/etc/codex/skills`,
bundled skills such as `skill-creator`; invocation is explicit (`$name`,
`/skills`) or implicit by description match; the initial skill list is budgeted
at 2% of the context window (8000 chars fallback). Guidance is identical in
spirit: one job per skill, description as router, long procedures in skills
instead of always-loaded instruction files.

Community collections (VoltAgent's awesome-agent-skills and forks/mirrors,
JackyST0's directory) index 100–1000+ skills from Anthropic, OpenAI, Google,
Microsoft, Vercel, community authors, etc., all in the same folder format —
evidence the format, not any one vendor's runtime, is the portable unit.
Collections also warn skills are curated, not audited: a skill is prompt +
possibly code, so untrusted skills are an injection/supply-chain risk.

### Techniques the document skills encode

Anthropic's pre-built document skills (`xlsx`, `docx`, `pptx`, `pdf` in
anthropics/skills) and OpenAI's curated `spreadsheet` skill converge on the
same checks, which OMNIX adapted to live Office instead of files:

- **Formulas, never hardcoded results** — derived cells must recalculate when
  inputs change; constants/rates belong in labelled input cells referenced by
  formulas, not magic numbers inside them.
- **Recalculate and verify before delivery** — Anthropic's xlsx skill runs a
  LibreOffice recalc script and refuses to ship with formula errors; both
  skills stress that a clean recalc only proves formulas *evaluate*, not that
  ranges are *right* — spot-check 2–3 results against hand calculation.
- **Prefer boring, widely supported functions** (SUMIFS, INDEX/MATCH, IFERROR)
  over dynamic-array/newer functions (XLOOKUP, FILTER) that break in older
  Excel or other engines; guard #DIV/0!/#REF!/#VALUE!/#NAME?.
- **Preserve existing formatting/formulas when editing**; inspect before
  modifying; document assumptions where the reader will see them.
- **Visual QA is mandatory for decks** — Anthropic's pptx skill renders slides
  to images and inspects for overflow/overlap/cramped text, checks for
  leftover placeholder text, validates the package, and treats the first
  render as guilty until proven innocent. Design rules: one message per
  slide, varied layouts, big readable type, no text walls.
- **Scripts for fragile/repeatable steps** (recalc, thumbnail grids,
  validators) instead of hoping the model improvises them — the deterministic
  part lives in code, the judgement part in instructions.

### What OMNIX took, and what it changed

OMNIX skills (`skills/<id>/SKILL.md`) keep the folder + frontmatter shape and
add fields the open spec leaves to `metadata`: `id`, `version`, `host`
(excel/word/powerpoint/any), `triggers` (fa+en keywords), `task_types`,
`title_en`/`title_fa`, `priority`, and fixed `## Instructions` / `## Checks` /
`## Examples` sections. Differences from the vendor runtimes, deliberate:

- **Selection is deterministic code, not model routing.** OMNIX runs on
  free/weak models; spending a call (or trusting a small model) to pick a
  skill is exactly where it fails. Host + keyword/task-type scoring picks
  1–2 packs; unselected packs cost zero tokens (stricter than level-1
  metadata for every skill).
- **Checks are acceptance criteria**, rendered with the instructions, matching
  OMNIX's existing postcondition/self-verification loop.
- **No scripts in packs.** The deterministic machinery already exists as
  OMNIX tools (build_database compiler, formula catalog, postconditions);
  packs steer the model to those tools instead of shipping code. This also
  removes the untrusted-code risk community collections warn about: a user
  pack is text only, size-capped, parsed tolerantly, skipped if malformed.
- **fa/en native**: instructions to the model in English, triggers and
  user-facing titles in Persian and English, Afghan defaults (AFN, Jalali,
  provinces, gold karat/gram) in their own pack.

Bundled packs are embedded into OMNIX.Core (`EmbeddedResource`, logical name
`OMNIX.Skills.<id>.md` — same pattern as `Agent/Playbooks`); users extend or
override via `%AppData%\OMNIX\skills` (`<id>\SKILL.md` or loose `*.md`;
user pack wins over bundled, higher version wins within a source). Rendered
prompt section is hard-capped (2600 chars ≈ 650 tokens; examples dropped
first).

**Wiring (coordinator, AiGateway):** in `AiGateway.cs` next to the existing
`OfficePlaybooks.Load(...)` append (~line 208):

```csharp
string skillsSection = Agent.Skills.SkillsPromptSection(hostAdapter.Host.ToString(),
    toolExecutor.Execution.OriginalRequest,
    ContainsPersian(toolExecutor.Execution.OriginalRequest));
if (skillsSection.Length > 0) liveSystemPrompt += "\n" + skillsSection;
```

Optional once at startup: `Agent.Skills.SetLog(Logger.Gateway);` so skipped/
overridden user packs land in the gateway log. Note this hook covers
execution requests; explain-only chat turns get no skill section in v1.

## 2. Computer-use agents (context)

Verified state of the named systems, 2026-12-19:

- **Anthropic computer use** — real API tool since Oct 2024 (Claude 3.5
  Sonnet beta); current docs describe a `computer_toolset_20260801` toolset
  (screenshot, clicks, type, key, scroll, zoom…) executed by the caller's
  app in an environment the caller controls, plus computer use in the Claude
  desktop app. Pure screenshot→mouse/keyboard loop; docs warn about prompt
  injection from on-screen content.
- **OpenAI computer-using agent (CUA)** — Jan 2025 research preview powering
  Operator: GPT-4o vision + RL, raw pixels in, virtual mouse/keyboard out,
  perception→reasoning→action loop. Reported OSWorld 38.1% (human 72.4%),
  WebArena 58.1%. Later generations added text/code channels (terminal,
  connectors, direct file editing) where pixels are lossy.
- **DeepSeek harness / Windows agent** — real and very recent. DeepSeek's own
  docs (checked 2026-12-19): DeepSeek-V4.1-Flash-1214 (2026-12-14) is trained
  for computer use; DeepSeek Harness (DSH) ships a built-in Computer Use
  plugin (on by default from DSH 0.3.0-rc.3), macOS 14+ / Windows 11 x64 (no
  WSL, no Windows 10), per-app approval, UAC/lock screen blocks the agent;
  also usable via Codex or an MCP server for Claude Code/Cursor. Still the
  screenshot+click model, with consent gating.
- **UI-TARS (ByteDance Seed)** — open native GUI-agent models (Jan 2025;
  1.5 Apr 2025; UI-TARS-2 Sep 2025): screenshots only, unified action space,
  grounding + System-2 reasoning in one model. Vendor-reported OSWorld
  24.6 (50 steps) originally, 47.5 for UI-TARS-2; no independent replication
  in the record. Even purpose-trained, most multi-step desktop tasks fail.
- **OSWorld** — the standard benchmark (369 real desktop tasks, execution-
  based checking): humans 72.36%, best model 12.24% at launch (2024),
  screenshot-only ~5–6%; grounding (clicking the wrong pixel) was the
  dominant failure. Scores have climbed steeply since (verified leaderboard
  in the high-70s/80s by 2026, OSWorld 2.0 long-horizon tasks reset the
  frontier to ~21%), but every point of progress came with more steps, more
  tokens, and/or added structured channels.
- **Microsoft UFO / UFO²** — research Windows AgentOS that explicitly inverts
  the screenshot-CUA model: deep OS integration (UI Automation trees, Win32,
  WinCOM for Office), hybrid GUI–API action layer (native APIs preferred,
  clicks as fallback), UIA+vision control detection, speculative multi-action
  execution (51% fewer LLM calls claimed), ~10% higher task completion than
  the best CUA of its time across 20+ Windows apps.

### Conclusion: the coordinator's hybrid decision holds

Inside Office, screenshot+mouse is the *weakest* available interface:
grounding errors dominate CUA failures, every step costs a screenshot and a
model round-trip, typed values/formulas can't be read back exactly from
pixels, and RTL Persian text is precisely what OCR handles worst. OMNIX
already sits inside the process with the COM object model — exact cell/
paragraph/shape addressing, typed values and formulas, deterministic
compilation, and postcondition read-back. The evidence above supports the
hybrid: **COM actions for execution (exact, fast, verifiable) + visual
capture only as a verification loop** (layout, overflow, "does it look
right"), which is also the direction OpenAI (added code/text channels),
DeepSeek (consent + harness around the pixel loop) and Microsoft UFO²
(API-first, GUI fallback) all converged on. Pixel-driving should remain a
last-resort fallback for surfaces COM cannot reach, never the primary path
for building databases, documents or decks.

## Sources

Skills:
- Anthropic, "Equipping agents for the real world with Agent Skills" (2025-10-16, open-standard update 2025-12-18), mirror: https://github.com/byteflare-co/anthropic-engineering-ja/blob/HEAD/articles/en/23_equipping-agents-for-the-real-world-with-agent-skills.md
- Agent Skills specification (agentskills.io/specification), mirror: https://github.com/justinhubbard37/agentskills-docs/blob/HEAD/specification.md
- Hugging Face, "The SKILL.md Format": https://huggingface.co/learn/context-course/unit1/skill-format
- Anthropic xlsx skill (anthropics/skills), summary/mirror: https://www.agskills.dev/anthropics/skills/xlsx
- Anthropic pptx skill (anthropics/skills), summary/mirror: https://cache.directory/skills/anthropic-pptx/
- OpenAI spreadsheet skill (openai/skills): https://www.officialskills.sh/openai/skills/spreadsheet
- Codex skills explained (OpenAI docs summary, checked 2026-11-23): https://skillalmanac.com/learn/codex-skills-explained
- Community collections: https://github.com/JackyST0/awesome-agent-skills and VoltAgent awesome-agent-skills via https://stackora.store/en/p/awesome-agent-skills

Computer use:
- Anthropic computer use tool docs: https://platform.claude.com/docs/en/agents-and-tools/tool-use/computer-use-tool
- OpenAI, "Computer-Using Agent": https://openai.com/index/computer-using-agent/
- DeepSeek computer use guide (official): https://api-docs.deepseek.com/guides/computer_use/
- DeepSeek V4.1-Flash-1214 announcement (official): https://api-docs.deepseek.com/news/news261214/
- UI-TARS (ByteDance Seed): https://seed.bytedance.com/en/public_papers/ui-tars-pioneering-automated-gui-interaction-with-native-agents
- OSWorld paper: https://arxiv.org/html/2404.07972v2
- UFO² paper: https://arxiv.org/html/2504.14603
- UFO² overview (microsoft/UFO): https://github.com/microsoft/UFO/blob/main/documents/docs/ufo2/overview.md
