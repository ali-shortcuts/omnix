---
name: work-tracker
id: work-tracker
description: Work tracker (پیگیری کارها): Task(title,owner,due,priority,status). Use for work tracker work in any.
version: 1.0
host: any
title_en: Work tracker
title_fa: پیگیری کارها
triggers: work tracker, لیست کارها و مسئول, پیگیری وظایف
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Task(title,owner,due,priority,status); Dependency(blocked by); Review(overdue,done this week).
- Every task owner+due date.
- status choices fixed.
- overdue sorted by due.
- done tasks keep completion date.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: task without owner.
- deleting unfinished task.
- status free-text chaos.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- پیگیری کارها: لیست کارها و مسئول, پیگیری وظایف. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact any target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «کارها، مسئول‌ها و سررسیدها را پیگیری کن» -> load_skill {work-tracker}, then build_database; verify and report in Dari.
- "Track tasks, owners and due dates" -> load_skill {work-tracker}, then build_database; verify and report.
