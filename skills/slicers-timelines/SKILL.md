---
name: slicers-timelines
id: slicers-timelines
description: Slicers and timelines (فیلتر دکمه‌ای): Pivot/Table(source). Use for slicers and timelines work in excel.
version: 1.0
host: excel
title_en: Slicers and timelines
title_fa: فیلتر دکمه‌ای
triggers: slicers timelines, فیلتر شعبه و ماه, دکمه انتخاب جدول
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Pivot/Table(source); Slicer(field,buttons); Timeline(date field,month level).
- Slicer connected to intended pivot/table only.
- clear-filter state visible.
- timeline needs real Excel dates, not Jalali text.
- print shows selected filter.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: slicer filtering wrong report.
- hidden filter changing totals unlabelled.
- timeline on text dates.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- فیلتر دکمه‌ای: دکمه انتخاب جدول, فیلتر شعبه و ماه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «برای شعبه و ماه فیلتر دکمه‌ای بساز» -> load_skill {slicers-timelines}, then execute_office_capability; verify and report in Dari.
- "Build button filters for branch and month" -> load_skill {slicers-timelines}, then execute_office_capability; verify and report.
