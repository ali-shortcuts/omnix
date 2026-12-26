---
name: lookup-mastery
id: lookup-mastery
description: Lookup mastery (جستجوی پیشرفته): Key(id/name exact). Use for lookup mastery work in excel.
version: 1.0
host: excel
title_en: Lookup mastery
title_fa: جستجوی پیشرفته
triggers: lookup xlookup index match, جستجوی نام از جدول, پیدا کردن قیمت جنس
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Key(id/name exact); Table(keys,values); Result(formula,not-found handling).
- Exact match (0/FALSE) for IDs.
- XLOOKUP only on Microsoft 365, INDEX+MATCH for older Office.
- duplicate keys reported before lookup.
- not-found shows clear message, not 0 price.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: approximate match on IDs.
- hiding missing key with blank price.
- lookup range missing last rows.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- جستجوی پیشرفته: جستجوی نام از جدول, پیدا کردن قیمت جنس. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «قیمت جنس را از جدول نرخ پیدا کن» -> load_skill {lookup-mastery}, then insert_formula; verify and report in Dari.
- "Look up item price from the rate table" -> load_skill {lookup-mastery}, then insert_formula; verify and report.
