---
name: mail-merge
id: mail-merge
description: Mail merge (ادغام نامه): MainDoc(text,merge fields). Use for mail merge work in word.
version: 1.0
host: word
title_en: Mail merge
title_fa: ادغام نامه
triggers: mail merge, نامه برای همه مشتری‌ها, چاپ لیبل گروهی
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: MainDoc(text,merge fields); Source(names,addresses,amounts); Output(letters/envelopes/labels,count).
- Merge field names match source headers exactly.
- preview first+last record before printing all.
- missing address/amount listed, never blank-printed silently.
- Dari names RTL in field result.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: printing full batch without preview.
- inventing missing addresses.
- source totals changed by merge.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- ادغام نامه: نامه برای همه مشتری, چاپ لیبل گروهی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «برای همه مشتری‌ها نامه با نام و باقی‌مانده بساز» -> load_skill {mail-merge}, then execute_office_capability; verify and report in Dari.
- "Build letters for all customers with name and balance" -> load_skill {mail-merge}, then execute_office_capability; verify and report.
