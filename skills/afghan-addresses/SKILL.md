---
name: afghan-addresses
id: afghan-addresses
description: Afghan addresses (آدرس افغانستان): Address(province ولایت,district ولسوالی,area ناحیه,street,house). Use for afghan addresses work in any.
version: 1.0
host: any
title_en: Afghan addresses
title_fa: آدرس افغانستان
triggers: afghan addresses, ولایت و ولسوالی, آدرس مشتری افغانستان
task_types: audit, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Address(province ولایت,district ولسوالی,area ناحیه,street,house); Province(34 provinces list).
- Province from the 34-province list, district belongs to that province.
- Kabul ناحیه stated when known.
- address kept as user wrote it plus structured fields.
- phone 07xx as text.
- Tool: load_skill, then read_document; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: inventing district/province pairing.
- dropping ناحیه.
- reformatting phone losing leading zero.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- آدرس افغانستان: آدرس مشتری افغانستا, ناحیه, ولایت, ولایت و ولسوالی, ولسوالی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact any target before read_document; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «آدرس‌ها را بر اساس ولایت و ولسوالی مرتب کن» -> load_skill {afghan-addresses}, then read_document; verify and report in Dari.
- "Organize addresses by province and district" -> load_skill {afghan-addresses}, then read_document; verify and report.
