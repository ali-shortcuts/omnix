---
name: goal-seek-solver
id: goal-seek-solver
description: Goal Seek and Solver (هدف و حل‌کننده): Target(cell,value). Use for goal seek and solver work in excel.
version: 1.0
host: excel
title_en: Goal Seek and Solver
title_fa: هدف و حل‌کننده
triggers: goal seek solver, رسیدن به سود هدف, کمترین هزینه
task_types: audit, plan
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Target(cell,value); Changing(input cell); Constraints(min/max,integer).
- Check capability availability first.
- one changing cell for Goal Seek, constraints listed for Solver.
- solution verified by substituting back.
- unrealistic input flagged.
- Tool: load_skill, then list_office_capabilities; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: promising Solver result without running it.
- solution violating stated constraints.
- overwriting original input without copy.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- هدف و حل‌کننده: رسیدن به سود هدف, کمترین هزینه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before list_office_capabilities; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «برای سود هدف قیمت فروش چقدر باشد» -> load_skill {goal-seek-solver}, then list_office_capabilities; verify and report in Dari.
- "What sale price reaches the profit target" -> load_skill {goal-seek-solver}, then list_office_capabilities; verify and report.
