---
name: workbook-protection
id: workbook-protection
description: Workbook protection (حفاظت فایل): Sheet(locked formula cells,unlocked inputs). Use for workbook protection work in excel.
version: 1.0
host: excel
title_en: Workbook protection
title_fa: حفاظت فایل
triggers: workbook protection, قفل خانه فرمول, حفاظت شیت
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Sheet(locked formula cells,unlocked inputs); Password(user sets it); Structure(sheets add/delete blocked).
- Inputs unlocked before protecting.
- password set by user, never invented/stored by model.
- protection is accident-prevention, not security claim.
- unprotect path explained.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: model choosing/storing password.
- locking input cells.
- claiming encryption security.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- حفاظت فایل: حفاظت شیت, قفل خانه فرمول. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «خانه‌های فرمول را قفل و ورودی‌ها را آزاد کن» -> load_skill {workbook-protection}, then execute_office_capability; verify and report in Dari.
- "Lock formula cells and leave inputs open" -> load_skill {workbook-protection}, then execute_office_capability; verify and report.
