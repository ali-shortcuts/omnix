---
name: government-registry
id: government-registry
description: Government registry (ثبت دولتی): Incoming(نمبر وارده,date,from,subject,branch,attachments,status). Use for government registry work in excel.
version: 1.0
host: excel
title_en: Government registry
title_fa: ثبت دولتی
triggers: government registry, وارده صادره, دوسیه و آرشیف, ثبت مکتوب
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Incoming(نمبر وارده,date,from,subject,branch,attachments,status); Outgoing(نمبر صادره,date,to,subject,reference); ArchiveFile(دوسیه نمبر,title,year,location,pages); Approval(request,requester,date,decision).
- وارده and صادره numbers sequential and unique per year.
- every مکتوب has subject+branch.
- archive location recorded before file is marked archived.
- اجراات status tracked, not free text only.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: reusing a وارده/صادره number.
- deleting a registered letter.
- pending اجراات list exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- ثبت دولتی: ثبت مکتوب, دوسیه نمبر, دوسیه و آرشیف, نمبر صادره, نمبر وارده, وارده صادره. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «وارده و صادره مکتوب‌ها و دوسیه‌ها را ثبت کن» -> load_skill {government-registry}, then build_database; verify and report in Dari.
- "Register incoming/outgoing letters and files" -> load_skill {government-registry}, then build_database; verify and report.
