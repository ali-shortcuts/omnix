---
name: table-of-contents
id: table-of-contents
description: Table of contents (فهرست مطالب): Headings(level1-3 styles). Use for table of contents work in word.
version: 1.0
host: word
title_en: Table of contents
title_fa: فهرست مطالب
triggers: table of contents word, فهرست مطالب خودکار, سرفصل‌ها
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Headings(level1-3 styles); TOC(field,page numbers,leader dots); Update(after edits).
- TOC is a field from heading styles, not typed.
- update before print/PDF.
- heading levels consistent.
- Dari headings RTL with page number side correct.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: typed TOC with wrong pages.
- heading styled manually not style.
- stale TOC after edits.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- فهرست مطالب: سرفصل‌ها, فهرست مطالب خودکار. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «فهرست مطالب خودکار از سرفصل‌ها بساز» -> load_skill {table-of-contents}, then execute_office_capability; verify and report in Dari.
- "Build automatic contents from headings" -> load_skill {table-of-contents}, then execute_office_capability; verify and report.
