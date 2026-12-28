---
name: library
id: library
description: Library (کتابخانه): Book(title,author,subject,copies,shelf). Use for library work in excel.
version: 1.0
host: excel
title_en: Library
title_fa: کتابخانه
triggers: library books, امانت کتاب, کتابخانه ثبت, برگشت کتاب
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Book(title,author,subject,copies,shelf); Member(name,phone,membership date); Loan(book,member,loan date,due date,return date,status); Fine(member,days late,amount).
- Available copies = copies - active loans.
- overdue = due date passed and not returned.
- a returned loan is closed, never deleted.
- fine rule must come from the user, not invented.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: lending more copies than owned.
- overdue list exact by due date.
- member phone kept as text.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- کتابخانه: امانت کتاب, برگشت کتاب, کتابخانه ثبت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «کتاب‌های امانت داده شده و دیرشده را پیدا کن» -> load_skill {library}, then build_database; verify and report in Dari.
- "Find loaned and overdue books" -> load_skill {library}, then build_database; verify and report.
