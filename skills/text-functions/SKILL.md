---
name: text-functions
id: text-functions
description: Text functions (توابع متن): Source(full name,phone,code). Use for text functions work in excel.
version: 1.0
host: excel
title_en: Text functions
title_fa: توابع متن
triggers: text functions excel, جدا کردن نام و تخلص, ترکیب متن خانه
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Source(full name,phone,code); Result(first,last,cleaned,combined); Rule(delimiter,trim).
- TRIM/CLEAN before splitting.
- Dari names may have compound parts, split rule confirmed on samples.
- phone stays text.
- TEXTJOIN only on newer Excel, CONCAT/& fallback.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: splitting ولد into surname wrongly.
- converting phone to number.
- overwriting source column.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- توابع متن: ترکیب متن خانه, جدا کردن نام و تخلص. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «نام و تخلص را از یک ستون جدا کن» -> load_skill {text-functions}, then insert_formula; verify and report in Dari.
- "Split first and last name from one column" -> load_skill {text-functions}, then insert_formula; verify and report.
