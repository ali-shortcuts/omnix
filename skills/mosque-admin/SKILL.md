---
name: mosque-admin
id: mosque-admin
description: Mosque administration (اداره مسجد): Donation(date,amount,purpose,donor optional). Use for mosque administration work in excel.
version: 1.0
host: excel
title_en: Mosque administration
title_fa: اداره مسجد
triggers: mosque admin, مسجد مصارف و کمک, امام و موذن
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Donation(date,amount,purpose,donor optional); Expense(category برق/آب/ترمیم,amount,date,document); Staff(role,name,monthly amount,paid); Asset(item,condition,location).
- Donation purpose respected.
- expenses documented.
- staff payment status per month.
- asset list checked periodically.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: spending restricted donation elsewhere.
- undocumented expense.
- balance per purpose exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- اداره مسجد: امام و موذن, برق, ترمیم, مسجد مصارف و کمک. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «کمک‌ها و مصارف مسجد را ثبت کن» -> load_skill {mosque-admin}, then build_database; verify and report in Dari.
- "Register mosque donations and expenses" -> load_skill {mosque-admin}, then build_database; verify and report.
