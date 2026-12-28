---
name: auto-parts
id: auto-parts
description: Auto parts (پرزه فروشی موتر): Part(name,vehicle model,year,part no,buy,sell,stock). Use for auto parts work in excel.
version: 1.0
host: excel
title_en: Auto parts
title_fa: پرزه فروشی موتر
triggers: auto parts, پرزه موتر فروشی, پرزه کرولا
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Part(name,vehicle model,year,part no,buy,sell,stock); Sale(customer,part,qty,rate,total,paid,balance); Return(sale,reason,condition,refund).
- Fitment model+year recorded, wrong-part return reason tracked.
- part number distinguishes variants.
- stock derived.
- used vs new part labelled.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: selling used part as new.
- fitment guessed.
- balance exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- پرزه فروشی موتر: پرزه موتر فروشی, پرزه کرولا. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «پرزه‌های موتر بر اساس مودل را نشان بده» -> load_skill {auto-parts}, then build_database; verify and report in Dari.
- "Show auto parts by vehicle model" -> load_skill {auto-parts}, then build_database; verify and report.
