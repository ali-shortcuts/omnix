---
name: backup-recovery
id: backup-recovery
description: Backup and recovery (پشتیبان و بازیابی): Backup(file,date,location,version). Use for backup and recovery work in any.
version: 1.0
host: any
title_en: Backup and recovery
title_fa: پشتیبان و بازیابی
triggers: backup recovery, نسخه پشتیبان فایل, بازیابی سند خراب
task_types: audit, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Backup(file,date,location,version); Restore(source,checked date); Log(action,result).
- Backup before bulk edits, named with date.
- restore tested by opening copy, never overwrite only original.
- version kept until user confirms.
- no upload/sharing without explicit user action.
- Tool: load_skill, then read_document; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: overwriting the only copy.
- claiming backup exists unverified.
- sending file anywhere unasked.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- پشتیبان و بازیابی: بازیابی سند خراب, نسخه پشتیبان فایل. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact any target before read_document; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «قبل از تغییر بزرگ نسخه پشتیبان بگیر» -> load_skill {backup-recovery}, then read_document; verify and report in Dari.
- "Back up before a big change" -> load_skill {backup-recovery}, then read_document; verify and report.
