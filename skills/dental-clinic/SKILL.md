---
name: dental-clinic
id: dental-clinic
description: Dental clinic (کلینیک دندان): Patient(name,ولد,age,phone). Use for dental clinic work in excel.
version: 1.0
host: excel
title_en: Dental clinic
title_fa: کلینیک دندان
triggers: dental clinic, دندان داکتر مریض, تداوی دندان
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Patient(name,ولد,age,phone); Treatment(patient,tooth,procedure,sessions,total fee,paid,balance); Appointment(patient,date,time,doctor,status); Material(item,stock,expiry).
- Tooth number/position recorded per procedure.
- multi-session treatment balance tracks completed sessions.
- cancelled appointment frees slot.
- material expiry flagged.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: diagnosis/treatment invented by model.
- balance = fee-paid.
- today's appointments sorted.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- کلینیک دندان: تداوی دندان, دندان داکتر مریض, ولد. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «مریضان دندان و جلسات تداوی را ثبت کن» -> load_skill {dental-clinic}, then build_database; verify and report in Dari.
- "Register dental patients and treatment sessions" -> load_skill {dental-clinic}, then build_database; verify and report.
