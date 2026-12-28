---
name: financial-deck
id: financial-deck
description: Financial deck (گزارش مالی ارائه): Summary(revenue,expense,profit,period,currency). Use for financial deck work in powerpoint.
version: 1.0
host: powerpoint
title_en: Financial deck
title_fa: گزارش مالی ارائه
triggers: financial deck, اسلاید گزارش مالی, فروش و مصارف نمودار
task_types: deck, edit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Summary(revenue,expense,profit,period,currency); Charts(trend,category); Notes(assumptions,one-offs).
- Numbers tie to source sheet, cited.
- AFN/USD separate.
- chart axis/unit clear.
- one-off items labelled.
- Tool: load_skill, then insert_slide; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: typed numbers differing from source.
- mixed currency chart.
- profit without period.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- گزارش مالی ارائه: اسلاید گزارش مالی, فروش و مصارف نمودار. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact powerpoint target before insert_slide; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «گزارش مالی ماهانه را اسلاید کن» -> load_skill {financial-deck}, then insert_slide; verify and report in Dari.
- "Turn monthly financials into slides" -> load_skill {financial-deck}, then insert_slide; verify and report.
