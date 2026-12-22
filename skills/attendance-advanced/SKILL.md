---
name: attendance-advanced
id: attendance-advanced
description: Attendance advanced (حاضری پیشرفته): Employee(name,بست,department). Use for attendance advanced work in excel.
version: 1.0
host: excel
title_en: Attendance advanced
title_fa: حاضری پیشرفته
triggers: attendance register, حاضری کارمندان, غیرحاضری و رخصتی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Employee(name,بست,department); Attendance(employee,date,حاضر/غیرحاضر/رخصتی/ماموریت); Leave(employee,type,start,end,days,balance); Summary(employee,month,present,absent,leave).
- One status per employee per day.
- رخصتی balance = entitlement - used, entitlement from user.
- ماموریت is not غیرحاضری.
- monthly summary counts by formula COUNTIFS.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: counting رخصتی as absence.
- duplicate day rows.
- summary matches daily rows.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- حاضری پیشرفته: بست, حاضر, حاضری کارمندان, رخصتی, غیرحاضر, غیرحاضری و رخصتی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «حاضری ماهانه و مانده رخصتی را بساز» -> load_skill {attendance-advanced}, then build_database; verify and report in Dari.
- "Build monthly attendance and leave balance" -> load_skill {attendance-advanced}, then build_database; verify and report.
