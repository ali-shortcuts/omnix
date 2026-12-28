---
name: form-design-word
id: form-design-word
description: Word form design (فورم ورد): Fields(label,input box,type,date,signature). Use for word form design work in word.
version: 1.0
host: word
title_en: Word form design
title_fa: فورم ورد
triggers: word form design, فورم درخواست چاپی, خانه‌های خالی فورم
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Fields(label,input box,type,date,signature); Instructions(top,required marks); Layout(table grid,print A4).
- Label+input aligned in table grid.
- required fields marked.
- checkbox options complete.
- print test fits page, handwriting space enough.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: fields too small to write.
- unlabelled boxes.
- signature/date missing where needed.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- فورم ورد: خانه‌های خالی فورم, فورم درخواست چاپی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «فورم درخواست چاپی با خانه‌های مشخص بساز» -> load_skill {form-design-word}, then execute_office_capability; verify and report in Dari.
- "Build a printable application form" -> load_skill {form-design-word}, then execute_office_capability; verify and report.
