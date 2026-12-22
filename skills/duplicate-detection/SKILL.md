---
name: duplicate-detection
id: duplicate-detection
description: Duplicate detection (تشخیص تکراری): Key(name+ولد,تذکره,phone,IMEI). Use for duplicate detection work in excel.
version: 1.0
host: excel
title_en: Duplicate detection
title_fa: تشخیص تکراری
triggers: duplicate detection, رکورد تکراری مشتری, تکراری تذکره
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Key(name+ولد,تذکره,phone,IMEI); Groups(duplicate sets,count); Decision(keep,merge,mark).
- Duplicate judged on stated key, same name alone is not duplicate.
- preview groups before deleting.
- merged record keeps payments/history links.
- count before/after reported.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: deleting same-name different-person rows.
- merge losing قرض history.
- no preview.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تشخیص تکراری: تذکره, تکراری تذکره, رکورد تکراری مشتری, ولد. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «مشتری‌های تکراری با تذکره یکسان را پیدا کن» -> load_skill {duplicate-detection}, then execute_office_capability; verify and report in Dari.
- "Find duplicate customers with same tazkira" -> load_skill {duplicate-detection}, then execute_office_capability; verify and report.
