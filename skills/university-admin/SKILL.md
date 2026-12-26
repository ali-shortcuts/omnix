---
name: university-admin
id: university-admin
description: University admin (اداره پوهنتون): Student(name,ولد,faculty,department,semester,id). Use for university admin work in excel.
version: 1.0
host: excel
title_en: University admin
title_fa: اداره پوهنتون
triggers: university admin, پوهنتون محصل, سمستر و نمره
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Student(name,ولد,faculty,department,semester,id); Course(code,title,credits,teacher,semester); Grade(student,course,marks,total,grade); Fee(student,semester,amount,paid,balance).
- Credit-weighted average = sum(marks%*credits)/sum(credits).
- grade scale from institution, not invented.
- student id unique.
- fee balance per semester.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: inventing grade scale.
- duplicate student id.
- GPA formula verified on sample.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- اداره پوهنتون: سمستر و نمره, ولد, پوهنتون محصل. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «محصلان، نمره‌ها و فیس سمستر را بساز» -> load_skill {university-admin}, then build_database; verify and report in Dari.
- "Build students, grades and semester fees" -> load_skill {university-admin}, then build_database; verify and report.
