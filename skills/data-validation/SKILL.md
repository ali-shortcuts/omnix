---
name: data-validation
id: data-validation
description: Data validation (اعتبارسنجی داده): Rule(range,type list/number/date,choices or min-max,error message). Use for data validation work in excel.
version: 1.0
host: excel
title_en: Data validation
title_fa: اعتبارسنجی داده
triggers: data validation, لیست انتخابی, محدود کردن ورودی
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Rule(range,type list/number/date,choices or min-max,error message); Lists(sheet,choice values).
- Choices come from a Lists range, not typed inside rule when long.
- status choices canonical Dari.
- invalid existing values reported, not silently cleared.
- phone/date stay text where leading zero matters.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: validation that rejects existing valid history.
- blank allowed only when stated.
- error message in user's language.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- اعتبارسنجی داده: لیست انتخابی, محدود کردن ورودی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «برای حالت فروش لیست انتخابی بساز» -> load_skill {data-validation}, then execute_office_capability; verify and report in Dari.
- "Build a dropdown list for sale status" -> load_skill {data-validation}, then execute_office_capability; verify and report.
