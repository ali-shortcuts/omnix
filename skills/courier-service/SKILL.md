---
name: courier-service
id: courier-service
description: Courier service (رساندن بسته): Parcel(tracking no,sender,receiver,phone,from,to,weight,fee,paid,status). Use for courier service work in excel.
version: 1.0
host: excel
title_en: Courier service
title_fa: رساندن بسته
triggers: courier service, بسته رسانی, پست و پارسل
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Parcel(tracking no,sender,receiver,phone,from,to,weight,fee,paid,status); Delivery(parcel,date,received by,signature); Return(parcel,reason,date).
- Tracking number unique.
- status chain received->in transit->delivered/returned.
- receiver identity recorded.
- fee by weight/route rule stated.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: duplicate tracking number.
- delivered without receiver.
- undelivered list exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- رساندن بسته: بسته رسانی, پست و پارسل. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «بسته‌های رسانده‌نشده و وضعیت هر بسته را نشان بده» -> load_skill {courier-service}, then build_database; verify and report in Dari.
- "Show undelivered parcels and each status" -> load_skill {courier-service}, then build_database; verify and report.
