---
name: language-course
id: language-course
description: Language course (کورس زبان): Course(language,level,teacher,start,end,fee). Use for language course work in excel.
version: 1.0
host: excel
title_en: Language course
title_fa: کورس زبان
triggers: language course, کورس انگلیسی شاگرد, فیس کورس
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Course(language,level,teacher,start,end,fee); Student(name,phone,course,fee,paid,balance); Attendance(student,date,status); Test(student,date,score,total).
- Balance per student+course.
- level placement test recorded before enrolment claim.
- attendance % derived.
- certificate only when course completed+passed.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: certificate without completion.
- duplicate enrolment same course.
- fee totals reconcile.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- کورس زبان: فیس کورس, کورس انگلیسی شاگرد. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «شاگردان کورس زبان و فیس باقی را بساز» -> load_skill {language-course}, then build_database; verify and report in Dari.
- "Build language course students and fee balances" -> load_skill {language-course}, then build_database; verify and report.
