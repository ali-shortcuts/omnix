---
name: headers-footers
id: headers-footers
description: Headers and footers (سرصفحه و پاصفحه): Header(organization,document title). Use for headers and footers work in word.
version: 1.0
host: word
title_en: Headers and footers
title_fa: سرصفحه و پاصفحه
triggers: headers footers word, شماره صفحه سند, سرصفحه سازمان
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Header(organization,document title); Footer(page number,total,date); Sections(first page different,odd/even).
- Page number field, not typed.
- first-page cover without header when chosen.
- section breaks checked so header change does not leak.
- Dari footer RTL.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: typed page numbers.
- header on cover unintentionally.
- total pages field stale.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- سرصفحه و پاصفحه: سرصفحه سازمان, شماره صفحه سند. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «سرصفحه و شماره صفحه به سند اضافه کن» -> load_skill {headers-footers}, then execute_office_capability; verify and report in Dari.
- "Add header and page numbers" -> load_skill {headers-footers}, then execute_office_capability; verify and report.
