---
name: break-even
id: break-even
description: Break-even analysis (نقطه سر به سر): Fixed(rent,payroll,monthly). Use for break-even analysis work in excel.
version: 1.0
host: excel
title_en: Break-even analysis
title_fa: نقطه سر به سر
triggers: break even point, نقطه سر به سر فروش, هزینه ثابت و متغیر
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Fixed(rent,payroll,monthly); Variable(cost per unit); Price(sell per unit); BreakEven(units=fixed/(price-variable)).
- Contribution = price-variable must be positive.
- units rounded up.
- sensitivity when price/cost changes.
- period stated (monthly).
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: break-even with negative contribution.
- fixed costs missing rent/payroll.
- units not rounded up.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- نقطه سر به سر: نقطه سر به سر فروش, هزینه ثابت و متغیر. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «چند دانه بفروشم تا سر به سر شوم» -> load_skill {break-even}, then insert_formula; verify and report in Dari.
- "How many units to break even" -> load_skill {break-even}, then insert_formula; verify and report.
