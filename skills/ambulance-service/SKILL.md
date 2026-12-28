---
name: ambulance-service
id: ambulance-service
description: Ambulance service (امبولانس): Vehicle(plate,status,driver). Use for ambulance service work in excel.
version: 1.0
host: excel
title_en: Ambulance service
title_fa: امبولانس
triggers: ambulance service, سفر امبولانس, انتقال مریض
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Vehicle(plate,status,driver); Trip(patient,from,to,date,time,km,fee,paid,balance); Fuel(vehicle,date,لیتر,cost); Maintenance(vehicle,date,work,cost,next due).
- Vehicle cannot be on two trips at once.
- fee rule (per km/fixed) stated.
- emergency trip never delayed by paperwork fields.
- maintenance due flagged.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: double-assigning vehicle.
- inventing medical condition.
- trip balance exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- امبولانس: انتقال مریض, سفر امبولانس, لیتر. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «سفرهای امبولانس و مصارف موتر را بساز» -> load_skill {ambulance-service}, then build_database; verify and report in Dari.
- "Build ambulance trips and vehicle costs" -> load_skill {ambulance-service}, then build_database; verify and report.
