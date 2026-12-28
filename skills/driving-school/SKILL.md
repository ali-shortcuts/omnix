---
name: driving-school
id: driving-school
description: Driving school (آموزش رانندگی): Student(name,تذکره,phone,fee,paid,balance). Use for driving school work in excel.
version: 1.0
host: excel
title_en: Driving school
title_fa: آموزش رانندگی
triggers: driving school, آموزش رانندگی شاگرد, جواز رانندگی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Student(name,تذکره,phone,fee,paid,balance); Lesson(student,instructor,vehicle,date,hours); Test(student,date,result); Vehicle(plate,status,service due).
- Hours accumulate per student toward required total from user.
- instructor+vehicle not double-booked.
- test result recorded as given, never promised pass.
- vehicle service due flagged.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: guaranteeing licence/pass.
- overlapping lessons same vehicle.
- balance reconciles.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- آموزش رانندگی: آموزش رانندگی شاگرد, تذکره, جواز رانندگی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «درس‌های رانندگی و ساعات هر شاگرد را بساز» -> load_skill {driving-school}, then build_database; verify and report in Dari.
- "Build driving lessons and hours per student" -> load_skill {driving-school}, then build_database; verify and report.
