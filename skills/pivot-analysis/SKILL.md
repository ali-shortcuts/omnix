---
name: pivot-analysis
id: pivot-analysis
description: Pivot analysis (تحلیل پیوت): Source(range,headers). Use for pivot analysis work in excel.
version: 1.0
host: excel
title_en: Pivot analysis
title_fa: تحلیل پیوت
triggers: pivot table, جدول پیوت, خلاصه پیوت
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Source(range,headers); Pivot(rows,columns,values,sum/count/average); Filter(field,value).
- Source has one header row, no blank rows.
- value field aggregation named (sum of amount, not count).
- refresh after source change.
- grand total checked against source SUM.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: pivot on merged-header data.
- count presented as money total.
- stale pivot after edits.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تحلیل پیوت: جدول پیوت, خلاصه پیوت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «از فروش‌ها جدول پیوت ماهانه بساز» -> load_skill {pivot-analysis}, then execute_office_capability; verify and report in Dari.
- "Build a monthly pivot table from sales" -> load_skill {pivot-analysis}, then execute_office_capability; verify and report.
