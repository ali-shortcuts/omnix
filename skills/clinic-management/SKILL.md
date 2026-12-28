---
name: clinic-management
id: clinic-management
description: Clinic management (مدیریت کلینیک): Patient(name,ولد,age,phone,تذکره). Use for clinic management work in excel.
version: 1.0
host: excel
title_en: Clinic management
title_fa: مدیریت کلینیک
triggers: clinic patients, مریضان کلینیک, نوبت مریض, نسخه داکتر
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Patient(name,ولد,age,phone,تذکره); Visit(patient,date,doctor,complaint,diagnosis,fee,paid,balance); Appointment(patient,date,time,status); Prescription(visit,medicine,dose,days).
- Visit fee balance is derived.
- cancelled appointment frees the slot but stays as history.
- never record a diagnosis the doctor did not give.
- patient identity needs ولد when names repeat.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: medical advice or invented diagnosis.
- today's appointments sorted by time.
- unpaid balances list matches visit rows.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- مدیریت کلینیک: تذکره, مریضان کلینیک, نسخه داکتر, نوبت مریض, ولد. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «مریضان و نوبت‌های کلینیک را ثبت کن» -> load_skill {clinic-management}, then build_database; verify and report in Dari.
- "Register clinic patients and appointments" -> load_skill {clinic-management}, then build_database; verify and report.
