---
name: formula-audit
id: formula-audit
description: Formula audit (بررسی فرمول): Finding(cell,formula,issue,severity). Use for formula audit work in excel.
version: 1.0
host: excel
title_en: Formula audit
title_fa: بررسی فرمول
triggers: formula audit, بررسی خطای فرمول, ردیابی فرمول
task_types: audit, fix
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Finding(cell,formula,issue,severity); Precedents(cell,ranges); Fix(old formula,new formula,verified value).
- Trace precedents before changing.
- hardcoded number inside formula flagged.
- inconsistent formula in a column compared with neighbours.
- fix verified by recalculated value.
- Tool: load_skill, then search_document; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: wrapping everything in IFERROR to hide errors.
- changing formula without naming affected cells.
- circular reference left unexplained.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- بررسی فرمول: بررسی خطای فرمول, ردیابی فرمول. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before search_document; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «فرمول‌های اشتباه و عددهای ثابت داخل فرمول را پیدا کن» -> load_skill {formula-audit}, then search_document; verify and report in Dari.
- "Find wrong formulas and hard-coded numbers" -> load_skill {formula-audit}, then search_document; verify and report.
