---
name: construction-company
id: construction-company
description: Construction company (شرکت ساختمانی): Project(name,client,contract amount,start,due,status). Use for construction company work in excel.
version: 1.0
host: excel
title_en: Construction company
title_fa: شرکت ساختمانی
triggers: construction company, پروژه ساختمانی, مصارف ساختمان
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Project(name,client,contract amount,start,due,status); Cost(project,material/labour/machine,amount,date,document); Payment(client,project,date,amount); Progress(project,stage,percent,date).
- Spent vs contract amount variance shown.
- progress % from engineer/user, not guessed.
- payment cumulative vs contract.
- material stock per site.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: progress invented.
- cost without document reference.
- remaining contract = amount-paid.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- شرکت ساختمانی: مصارف ساختمان, پروژه ساختمانی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «پروژه ساختمانی، مصارف و پیشرفت را حساب کن» -> load_skill {construction-company}, then build_database; verify and report in Dari.
- "Calculate construction project costs and progress" -> load_skill {construction-company}, then build_database; verify and report.
