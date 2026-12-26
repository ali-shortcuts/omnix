---
name: chart-storytelling
id: chart-storytelling
description: Chart storytelling (نمودار و داستان داده): Message(one sentence takeaway). Use for chart storytelling work in excel.
version: 1.0
host: excel
title_en: Chart storytelling
title_fa: نمودار و داستان داده
triggers: chart storytelling, نمودار فروش ماهانه, چارت مقایسه
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Message(one sentence takeaway); Data(categories,series,unit); Chart(type,title,axis labels,data labels).
- Chart type matches message (trend=line, compare=column, share=bar not pie when many slices).
- axis starts at zero for columns.
- title states finding+unit+period.
- source range cited.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: 3D/distorted charts.
- dual axis hiding scale.
- series without names.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- نمودار و داستان داده: نمودار فروش ماهانه, چارت مقایسه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «نمودار فروش ماهانه با عنوان روشن بساز» -> load_skill {chart-storytelling}, then execute_office_capability; verify and report in Dari.
- "Build a monthly sales chart with a clear title" -> load_skill {chart-storytelling}, then execute_office_capability; verify and report.
