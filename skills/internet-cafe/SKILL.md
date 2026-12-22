---
name: internet-cafe
id: internet-cafe
description: Internet cafe (انترنت کلب): Station(number,type PC/console,status). Use for internet cafe work in excel.
version: 1.0
host: excel
title_en: Internet cafe
title_fa: انترنت کلب
triggers: internet cafe, انترنت کلب ساعت, گیم نت
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Station(number,type PC/console,status); Session(station,customer,start,end,minutes,rate,total,paid); Membership(customer,balance minutes/amount).
- Minutes derived from start/end, minimum charge rule stated.
- station cannot have two open sessions.
- membership balance decreases by use.
- daily total by station.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: overlapping sessions one station.
- negative membership balance.
- open sessions listed.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- انترنت کلب: انترنت کلب ساعت, گیم نت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «نشست‌های انترنت کلب و حساب هر کمپیوتر را بساز» -> load_skill {internet-cafe}, then build_database; verify and report in Dari.
- "Build internet cafe sessions per computer" -> load_skill {internet-cafe}, then build_database; verify and report.
