---
name: sparklines
id: sparklines
description: Sparklines (نمودار کوچک): Data(monthly series per row). Use for sparklines work in excel.
version: 1.0
host: excel
title_en: Sparklines
title_fa: نمودار کوچک
triggers: sparklines excel, روند فروش در یک خانه, نمودار مینی
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Data(monthly series per row); Sparkline(type line/column,range,cell); Axis(min/max shared or per row).
- Same axis scale when comparing rows.
- missing month shown as gap/zero deliberately.
- label column names the series.
- check capability before promising.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: per-row axis making small look big unlabelled.
- sparkline over text values.
- no period labels.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- نمودار کوچک: روند فروش در یک خان, نمودار مینی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «روند فروش هر جنس را در یک خانه نشان بده» -> load_skill {sparklines}, then execute_office_capability; verify and report in Dari.
- "Show each item's sales trend in one cell" -> load_skill {sparklines}, then execute_office_capability; verify and report.
