---
name: computer-course
id: computer-course
description: Computer course (کورس کمپیوتر): Course(topic,level,teacher,schedule,fee). Use for computer course work in excel.
version: 1.0
host: excel
title_en: Computer course
title_fa: کورس کمپیوتر
triggers: computer course, کورس کمپیوتر شاگرد, آموزش آفیس
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Course(topic,level,teacher,schedule,fee); Student(name,phone,course,paid,balance); LabSeat(student,session,computer); Project(student,title,status,marks).
- Lab seat capacity checked per session.
- project marks separate from attendance.
- fee balance derived.
- completion requires project+attendance rule stated.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: more students than computers silently.
- certificate without completion rule.
- balances exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- کورس کمپیوتر: آموزش آفیس, کورس کمپیوتر شاگرد. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «کورس کمپیوتر و شاگردان و فیس را ثبت کن» -> load_skill {computer-course}, then build_database; verify and report in Dari.
- "Register computer course students and fees" -> load_skill {computer-course}, then build_database; verify and report.
