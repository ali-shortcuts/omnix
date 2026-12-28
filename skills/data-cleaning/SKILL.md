---
name: data-cleaning
id: data-cleaning
description: Data cleaning (پاک‌سازی داده): Issue(type,count,example cells). Use for data cleaning work in excel.
version: 1.0
host: excel
title_en: Data cleaning
title_fa: پاک‌سازی داده
triggers: data cleaning, پاک کردن داده تکراری, اصلاح متن و عدد
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Issue(type,count,example cells); Fix(action,range,before,after); Log(date,action,rows affected).
- Work on a copy or preview first.
- text-numbers converted only where column is numeric.
- duplicates judged on key columns named by user.
- every bulk change logged with count.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: deleting rows without preview/count.
- trimming names that differ by ولد.
- formulas untouched by text fixes.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- پاک‌سازی داده: اصلاح متن و عدد, پاک کردن داده تکرار. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «داده‌های تکراری و عددهای متنی را پاک کن» -> load_skill {data-cleaning}, then execute_office_capability; verify and report in Dari.
- "Clean duplicate data and text-numbers" -> load_skill {data-cleaning}, then execute_office_capability; verify and report.
