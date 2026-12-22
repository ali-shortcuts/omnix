---
name: power-query-cleaning
id: power-query-cleaning
description: Power Query cleaning (پاک‌سازی با پاور کوئری): Source(files/tables). Use for power query cleaning work in excel.
version: 1.0
host: excel
title_en: Power Query cleaning
title_fa: پاک‌سازی با پاور کوئری
triggers: power query, وارد کردن داده و پاک‌سازی, یکجا کردن فایل‌ها
task_types: audit, plan
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Source(files/tables); Steps(type,trim,split,merge); Output(table,refresh note).
- Check OMNIX capability first, never promise Query steps the tool cannot run.
- types set explicitly (phone text, amount number).
- refresh path documented.
- source files untouched.
- Tool: load_skill, then list_office_capabilities; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: claiming Power Query ran when only described.
- type guessing losing leading zeros.
- overwriting source.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- پاک‌سازی با پاور کوئری: وارد کردن داده و پا, ک‌سازی, یکجا کردن فایل‌ها. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before list_office_capabilities; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «چند فایل فروش را یکجا و پاک کن» -> load_skill {power-query-cleaning}, then list_office_capabilities; verify and report in Dari.
- "Combine and clean several sales files" -> load_skill {power-query-cleaning}, then list_office_capabilities; verify and report.
