---
name: laundry-service
id: laundry-service
description: Laundry service (لباسشویی): Order(customer,items count,type,weight کیلو,rate,total,advance,balance,received,due,status). Use for laundry service work in excel.
version: 1.0
host: excel
title_en: Laundry service
title_fa: لباسشویی
triggers: laundry service, خشکشویی لباس, شستن قالین و لباس
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Order(customer,items count,type,weight کیلو,rate,total,advance,balance,received,due,status); DamageNote(order,item,condition before).
- Count/weight recorded at intake with condition note.
- ready orders listed, uncollected aged.
- total = qty/weight*rate.
- lost-item claim recorded, not hidden.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: returning fewer items than intake without note.
- balance reconciles.
- overdue orders flagged.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- لباسشویی: خشکشویی لباس, شستن قالین و لباس, کیلو. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «سفارش‌های لباسشویی آماده و دیرشده را بساز» -> load_skill {laundry-service}, then build_database; verify and report in Dari.
- "Build laundry orders ready and overdue" -> load_skill {laundry-service}, then build_database; verify and report.
