---
name: thesis-formatting
id: thesis-formatting
description: Thesis formatting (پایان‌نامه): Front(title,approval,abstract,TOC). Use for thesis formatting work in word.
version: 1.0
host: word
title_en: Thesis formatting
title_fa: پایان‌نامه
triggers: thesis formatting, پایان‌نامه قالب‌بندی, مونوگراف پوهنتون
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Front(title,approval,abstract,TOC); Body(chapters,headings,figures,tables); Back(references,appendix); Style(font,size,spacing,margins per institution).
- Institution rules from user, not invented.
- heading styles drive TOC.
- figure/table captions numbered.
- page numbers front vs body as required.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: inventing university rules.
- manual TOC page numbers.
- unnumbered figures.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- پایان‌نامه: مونوگراف پوهنتون, پایان‌نامه قالب‌بند. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «پایان‌نامه را طبق قالب پوهنتون تنظیم کن» -> load_skill {thesis-formatting}, then execute_office_capability; verify and report in Dari.
- "Format the thesis to university template" -> load_skill {thesis-formatting}, then execute_office_capability; verify and report.
