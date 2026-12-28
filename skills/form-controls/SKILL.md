---
name: form-controls
id: form-controls
description: Form controls (کنترول فورم): Control(checkbox/dropdown/option,linked cell). Use for form controls work in excel.
version: 1.0
host: excel
title_en: Form controls
title_fa: کنترول فورم
triggers: form controls excel, چک‌باکس و لیست کشویی, دکمه انتخاب
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Control(checkbox/dropdown/option,linked cell); List(choices); Result(formula reading linked cell).
- Linked cell documented and labelled.
- dropdown index vs value distinguished.
- controls do not cover data.
- check capability, no VBA/macros promised.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: macro/VBA promise.
- unlabelled linked cell changing totals.
- control hiding data.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- کنترول فورم: دکمه انتخاب, چک‌باکس و لیست کشوی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «چک‌باکس پرداخت‌شده برای هر فروش بساز» -> load_skill {form-controls}, then execute_office_capability; verify and report in Dari.
- "Build a paid checkbox for each sale" -> load_skill {form-controls}, then execute_office_capability; verify and report.
