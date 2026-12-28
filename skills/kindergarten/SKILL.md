---
name: kindergarten
id: kindergarten
description: Kindergarten (کودکستان): Child(name,age,guardian,phone,emergency contact). Use for kindergarten work in excel.
version: 1.0
host: excel
title_en: Kindergarten
title_fa: کودکستان
triggers: kindergarten, کودکستان اطفال, فیس کودکستان
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Child(name,age,guardian,phone,emergency contact); Fee(child,month,amount,paid,balance); Attendance(child,date,present/absent,picked up by); Health(child,allergy,vaccine note).
- Pickup person recorded, child released only to listed guardian.
- allergy note visible to staff list.
- fee balance per month.
- age from birth date given, not guessed.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: releasing child to unlisted person in records.
- inventing health info.
- balances exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- کودکستان: فیس کودکستان, کودکستان اطفال. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «اطفال کودکستان و فیس و حاضری را بساز» -> load_skill {kindergarten}, then build_database; verify and report in Dari.
- "Build kindergarten children, fees and attendance" -> load_skill {kindergarten}, then build_database; verify and report.
