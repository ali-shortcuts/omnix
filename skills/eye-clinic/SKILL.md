---
name: eye-clinic
id: eye-clinic
description: Eye clinic (کلینیک چشم): Patient(name,age,phone). Use for eye clinic work in excel.
version: 1.0
host: excel
title_en: Eye clinic
title_fa: کلینیک چشم
triggers: eye clinic, چشم داکتر, نمره عینک, معاینه چشم
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Patient(name,age,phone); Exam(patient,date,right eye,left eye,diagnosis by doctor); Glasses(patient,lens power,frame,price,advance,balance,ready date).
- Right/left eye values never swapped.
- lens power copied exactly as prescribed.
- glasses ready list by date.
- balance derived.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: changing prescription values.
- swapping eyes.
- ready glasses list exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- کلینیک چشم: معاینه چشم, نمره عینک, چشم داکتر. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «معاینه چشم و سفارش عینک را بساز» -> load_skill {eye-clinic}, then build_database; verify and report in Dari.
- "Build eye exams and glasses orders" -> load_skill {eye-clinic}, then build_database; verify and report.
