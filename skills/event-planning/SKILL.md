---
name: event-planning
id: event-planning
description: Event planning (برنامه و محفل): Event(name,date,venue,expected guests,budget). Use for event planning work in excel.
version: 1.0
host: excel
title_en: Event planning
title_fa: برنامه و محفل
triggers: event planning, محفل برنامه‌ریزی, مهمانان محفل
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Event(name,date,venue,expected guests,budget); Guest(name,phone,invited,confirmed,attended); Vendor(service,price,advance,balance); Task(item,owner,due,done).
- Confirmed vs expected guest count drives catering qty.
- vendor balance derived.
- task overdue flagged.
- budget spent vs planned variance.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: vendor paid beyond contract silently.
- guest count guessed for catering.
- balances exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- برنامه و محفل: محفل برنامه‌ریزی, مهمانان محفل. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «مهمانان، فروشنده‌ها و بودجه محفل را بساز» -> load_skill {event-planning}, then build_database; verify and report in Dari.
- "Build event guests, vendors and budget" -> load_skill {event-planning}, then build_database; verify and report.
