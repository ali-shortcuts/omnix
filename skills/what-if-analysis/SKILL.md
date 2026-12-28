---
name: what-if-analysis
id: what-if-analysis
description: What-if analysis (تحلیل سناریو): Inputs(price,qty,cost). Use for what-if analysis work in excel.
version: 1.0
host: excel
title_en: What-if analysis
title_fa: تحلیل سناریو
triggers: what if analysis, سناریوی قیمت و فروش, جدول حساسیت
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Inputs(price,qty,cost); Scenarios(base,optimistic,pessimistic); Output(profit per scenario).
- Only stated inputs vary, base case unchanged.
- data table references correct input cell.
- scenario labels explain assumptions.
- result compared with break-even.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: changing real data to test scenario.
- unlabelled assumptions.
- circular input reference.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تحلیل سناریو: جدول حساسیت, سناریوی قیمت و فروش. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «اگر قیمت بالا برود سود چقدر می‌شود» -> load_skill {what-if-analysis}, then insert_formula; verify and report in Dari.
- "What happens to profit if price rises" -> load_skill {what-if-analysis}, then insert_formula; verify and report.
