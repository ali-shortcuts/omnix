---
name: labels-envelopes
id: labels-envelopes
description: Labels and envelopes (لیبل و پاکت): Label(name,address,phone). Use for labels and envelopes work in word.
version: 1.0
host: word
title_en: Labels and envelopes
title_fa: لیبل و پاکت
triggers: labels envelopes word, چاپ پاکت نامه, لیبل آدرس
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Label(name,address,phone); Sheet(label size,rows,columns); Envelope(sender,receiver,size).
- Label size matches physical sheet.
- preview first sheet.
- Dari address RTL, phone LTR digits.
- duplicates/missing addresses listed.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: printing full pack without test sheet.
- address cut off.
- wrong label size.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- لیبل و پاکت: لیبل آدرس, چاپ پاکت نامه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «لیبل آدرس مشتری‌ها برای چاپ بساز» -> load_skill {labels-envelopes}, then execute_office_capability; verify and report in Dari.
- "Build customer address labels for printing" -> load_skill {labels-envelopes}, then execute_office_capability; verify and report.
