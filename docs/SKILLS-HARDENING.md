# OMNIX skills v0.1 hardening (version stays v0.1 until proven on real Office)

Adopted from Microsoft Copilot skills / Agent Skills standard / Anthropic / OpenAI (researched 2026-12-20):
- Standard pack: `skills/<id>/SKILL.md` + `references/*.md` (one level deep, text only).
- **No scripts ever** (stricter than Microsoft/Anthropic/OpenAI): deterministic execution stays in signed C#; loader ignores non-.md reference files.
- Deterministic routing first (host + fa/en triggers), semantic fallback second (concept synonyms + typo tolerance), code gate (`load_skill`) always.
- Weak-model budget: slice hard cap 2600 chars; forbidden checks never dropped; domain-relevant lines + reference lines compete for budget.
- Eval harness: fixed fa/en prompts (`SkillEvalTests`) score routing + slice contents per skill version.
- Chat/Plan/Edit modes and preview/undo already present (Microsoft pattern).

Not adopted: executable scripts, skill-declared tool pre-approval, sticky auto-trigger, silent skill updates, cloud-only storage, mega-skills.

Deepened: Word Afghan official letter (مکتوب رسمی) + minutes (صورت‌جلسه); PowerPoint educational deck; Afghan government registers reference.
