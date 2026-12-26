---
name: sumifs-reporting
id: sumifs-reporting
description: SUMIFS reporting (جمع شرطی): Data(amount,status,date,branch). Use for sumifs reporting work in excel.
version: 1.0
host: excel
title_en: SUMIFS reporting
title_fa: جمع شرطی
triggers: sumifs report, جمع فروش شرطی, مجموع بر اساس حالت
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Data(amount,status,date,branch); Criteria(status=فروخته‌شده,month,branch); Report(group,total formula).
- Sum and criteria ranges same size/rows.
- cancelled/returned excluded by status criteria.
- AFN/USD separate reports.
- report total cross-checked with source SUM.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: criteria label not matching sheet status text.
- summing قرض as cash.
- ranges offset by one row.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- جمع شرطی: جمع فروش شرطی, فروخته‌شده, مجموع بر اساس حالت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «جمع فروش هر شعبه در این ماه را حساب کن» -> load_skill {sumifs-reporting}, then insert_formula; verify and report in Dari.
- "Sum sales per branch this month" -> load_skill {sumifs-reporting}, then insert_formula; verify and report.
