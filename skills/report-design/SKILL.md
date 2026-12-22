---
name: report-design
id: report-design
description: Report design (طرح گزارش): Title(report name,period,prepared by,date). Use for report design work in excel.
version: 1.0
host: excel
title_en: Report design
title_fa: طرح گزارش
triggers: report design excel, گزارش ماهانه جدول, خلاصه گزارش
task_types: table, print
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Title(report name,period,prepared by,date); Table(group,measure,current,previous,change,change %); Notes(source,assumptions,exceptions).
- Change % = (current-previous)/previous with zero handled explicitly.
- totals above detail only when labelled.
- source sheet/range cited under table.
- print titles repeat.
- Tool: load_skill, then create_data_table; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: hard-typed totals copied from detail.
- percent stored as fraction.
- period and currency in title.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- طرح گزارش: خلاصه گزارش, گزارش ماهانه جدول. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before create_data_table; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «گزارش ماهانه با مقایسه ماه قبل بساز» -> load_skill {report-design}, then create_data_table; verify and report in Dari.
- "Build a monthly report compared with last month" -> load_skill {report-design}, then create_data_table; verify and report.
