---
name: phone-directory
id: phone-directory
description: Phone directory (دفتر تلفن): Contact(name,ولد/organization,phone,alternate,address,category). Use for phone directory work in any.
version: 1.0
host: any
title_en: Phone directory
title_fa: دفتر تلفن
triggers: phone directory, لیست شماره تماس, دفترچه تلفن مشتری
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Contact(name,ولد/organization,phone,alternate,address,category); Check(duplicate phone,missing name).
- Phone as text keeping 07xx.
- duplicate numbers flagged (shared family phone noted).
- category for filtering.
- privacy: never share list unasked.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: phone as number losing zero.
- sharing directory.
- duplicate contact merged losing alternate.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- دفتر تلفن: دفترچه تلفن مشتری, لیست شماره تماس, ولد. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact any target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «دفتر تلفن مشتری‌ها را مرتب کن» -> load_skill {phone-directory}, then build_database; verify and report in Dari.
- "Organize the customer phone directory" -> load_skill {phone-directory}, then build_database; verify and report.
