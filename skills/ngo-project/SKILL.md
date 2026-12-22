---
name: ngo-project
id: ngo-project
description: NGO project (پروژه موسسه): Project(name,donor,area,start,end,budget). Use for ngo project work in excel.
version: 1.0
host: excel
title_en: NGO project
title_fa: پروژه موسسه
triggers: ngo project, پروژه موسسه گزارش, مستفیدین پروژه
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Project(name,donor,area,start,end,budget); Beneficiary(name,ولد,village,household size,service received,date); Activity(project,type,date,participants,output); Expense(project,line,amount,document).
- Beneficiary counted once per service, duplicates checked by name+ولد+village.
- expense vs budget line remaining.
- output vs target variance.
- personal data minimal and never shared.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: double-counting beneficiaries.
- expense without document.
- sharing beneficiary list unasked.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- پروژه موسسه: مستفیدین پروژه, ولد, پروژه موسسه گزارش. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «مستفیدین و مصارف پروژه موسسه را بساز» -> load_skill {ngo-project}, then build_database; verify and report in Dari.
- "Build NGO beneficiaries and project expenses" -> load_skill {ngo-project}, then build_database; verify and report.
