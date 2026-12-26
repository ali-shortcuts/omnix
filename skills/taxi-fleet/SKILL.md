---
name: taxi-fleet
id: taxi-fleet
description: Taxi fleet (تکسی): Vehicle(plate,driver,status). Use for taxi fleet work in excel.
version: 1.0
host: excel
title_en: Taxi fleet
title_fa: تکسی
triggers: taxi fleet, تکسی روزانه حساب, راننده تکسی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Vehicle(plate,driver,status); DayLog(vehicle,date,km start,km end,income,fuel,expenses,net); Maintenance(vehicle,date,work,cost,next due).
- Net = income-fuel-expenses formula.
- km driven = end-start, negative flagged.
- driver share/rent rule explicit.
- maintenance due by km/date.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: typed net income.
- km rollback hidden.
- daily totals reconcile.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تکسی: تکسی روزانه حساب, راننده تکسی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «حساب روزانه تکسی‌ها و مصرف تیل را بساز» -> load_skill {taxi-fleet}, then build_database; verify and report in Dari.
- "Build daily taxi accounts and fuel use" -> load_skill {taxi-fleet}, then build_database; verify and report.
