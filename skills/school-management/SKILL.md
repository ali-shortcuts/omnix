---
name: school-management
id: school-management
description: School management (مدیریت مکتب): Student(name,ولد,class,guardian,phone). Use for school management work in excel.
version: 1.0
host: excel
title_en: School management
title_fa: مدیریت مکتب
triggers: school management, شاگردان مکتب, فیس مکتب, حاضری شاگرد
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Student(name,ولد,class,guardian,phone); Fee(student,month,amount,paid,balance=amount-paid); Attendance(student,date,present/absent/رخصتی); ExamResult(student,subject,marks,total,percent=marks/total).
- Balance is a formula, never typed.
- absent is not رخصتی (approved leave).
- fee month is Jalali (حمل..حوت).
- percent stores a fraction, displays %.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: inventing marks or guardian phones.
- fee totals reconcile paid+balance=amount.
- class list has no duplicate student+ولد.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- مدیریت مکتب: حاضری شاگرد, رخصتی, شاگردان مکتب, فیس مکتب, ولد. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «برای مکتبم سیستم فیس و حاضری بساز» -> load_skill {school-management}, then build_database; verify and report in Dari.
- "Build a fee and attendance system for my school" -> load_skill {school-management}, then build_database; verify and report.
