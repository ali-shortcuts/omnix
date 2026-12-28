---
name: correspondence-advanced
id: correspondence-advanced
description: Correspondence advanced (مکاتبات پیشرفته): Letter(direction,number,date,party,subject,branch,attachments,status). Use for correspondence advanced work in excel.
version: 1.0
host: excel
title_en: Correspondence advanced
title_fa: مکاتبات پیشرفته
triggers: correspondence register, مکاتبات اداری, مرسل‌الیه و موضوع
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Letter(direction,number,date,party,subject,branch,attachments,status); FollowUp(letter,due date,action,owner,done); Archive(letter,file no,location).
- Direction وارده/صادره explicit.
- follow-up overdue flagged by due date.
- attachments count recorded.
- reply letter links to original number.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: letter without subject.
- closing follow-up without action note.
- unanswered وارده list exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- مکاتبات پیشرفته: مرسل‌الیه و موضوع, مکاتبات اداری. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «مکتوب‌های بی‌جواب و پیگیری‌ها را پیدا کن» -> load_skill {correspondence-advanced}, then build_database; verify and report in Dari.
- "Find unanswered letters and follow-ups" -> load_skill {correspondence-advanced}, then build_database; verify and report.
