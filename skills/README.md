# OMNIX skills

Native skill packs for the OMNIX agent. Each skill is one folder with a
`SKILL.md`: frontmatter metadata, then `## Instructions`, `## Checks` and
`## Examples`. The format follows the open Agent Skills convention
(folder + `SKILL.md`, `name`/`description` frontmatter, progressive
disclosure) with OMNIX fields added (`host`, `triggers`, `task_types`,
`title_fa`, `priority`); see `docs/SKILLS-RESEARCH.md`.

Bundled packs are embedded into OMNIX.Core at build time (csproj
`EmbeddedResource`, logical name `OMNIX.Skills.<id>.md`, same pattern as
`Agent/Playbooks`). At runtime only the 1-2 skills matching the host and
request are injected into the prompt, capped in length — the rest cost
nothing.

Skills run in the **background for the model only**: the model must call
the read-only `load_skill` tool before a gated build (enforced by the
skill gate in `ToolExecutor`, with bounded auto-load recovery for weak
models), and `load_skill` is deliberately not shown in the user-facing
execution status/history or as UI clutter. Each pack's slice (≤2600
chars, examples reserved first) carries a strict checklist, worked
examples and an explicit forbidden list. Diagnostics log only the skill
id + version, never user data.

## Bundled skills

| id | host | use |
|---|---|---|
| excel-database | excel | multi-sheet record systems via build_database |
| excel-formulas | excel | formulas, totals, lookups, explanations |
| word-document | word | letters, reports, contracts, notes |
| powerpoint-deck | powerpoint | slides and briefings |
| afghan-business | any | AFN, Jalali, gold, shop/invoice/stock defaults |

Plus 160 domain/technique packs (Afghan shops/services, Excel techniques,
Word document types, PowerPoint deck types), each folder beside this file:
165 bundled packs total. Generated from curated distinct specs by
`tools/generate_skills_knowledge.py` (rerun after editing specs; the 5
core packs above are hand-authored).

## Adding or overriding a skill (user)

Drop a pack into `%AppData%\OMNIX\skills\`, either as
`<id>\SKILL.md` or as a single `<anything>.md` file. A user pack with the
same `id` as a bundled one replaces it; a new `id` extends the set.
Malformed packs are skipped and logged, never crash Office. The user
folder is re-scanned per request: a dropped/edited pack takes effect on
the next request, no restart.

Rules for a valid pack: kebab-case `id` (<=64 chars), `version` as
`major.minor.patch`, `host` one of `excel|word|powerpoint|any`,
non-empty `triggers`, and non-empty Instructions and Checks sections.
Instructions are written for the model in English; `title_fa`/`title_en`
are the user-facing labels. Keep instructions short and checks concrete:
checks are the acceptance criteria the agent verifies before reporting
done.
