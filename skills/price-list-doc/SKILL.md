---
name: price-list-doc
id: price-list-doc
description: Price list document (نرخ‌نامه): Header(shop,date,valid until). Use for price list document work in word.
version: 1.0
host: word
title_en: Price list document
title_fa: نرخ‌نامه
triggers: price list document, نرخ‌نامه اجناس, لیست قیمت چاپی
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Header(shop,date,valid until); Table(item,unit,price,currency); Footer(terms,contact).
- Valid-until date shown.
- unit per item.
- AFN/USD columns separate.
- table header repeats on each page.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: expired نرخ‌نامه presented current.
- unit missing.
- mixed currency one column.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- نرخ‌نامه: لیست قیمت چاپی, نرخ‌نامه اجناس. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «نرخ‌نامه اجناس با تاریخ اعتبار بساز» -> load_skill {price-list-doc}, then execute_office_capability; verify and report in Dari.
- "Build a price list with validity date" -> load_skill {price-list-doc}, then execute_office_capability; verify and report.
