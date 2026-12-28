---
name: table-styles
id: table-styles
description: Table styles (سبک جدول): Table(range,headers,style,total row). Use for table styles work in excel.
version: 1.0
host: excel
title_en: Table styles
title_fa: سبک جدول
triggers: excel table style, جدول رسمی اکسل, ردیف مجموع جدول
task_types: table, print
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Table(range,headers,style,total row); Columns(formula columns,structured refs).
- One header row, unique headers.
- total row uses SUBTOTAL so filters work.
- structured references adapt when rows added.
- banded rows keep Dari text readable.
- Tool: load_skill, then create_data_table; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: merged cells inside table.
- total row summing filtered-out rows unlabelled.
- duplicate header names.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- سبک جدول: جدول رسمی اکسل, ردیف مجموع جدول. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before create_data_table; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «این داده را جدول رسمی با ردیف مجموع کن» -> load_skill {table-styles}, then create_data_table; verify and report in Dari.
- "Make this data a formal table with total row" -> load_skill {table-styles}, then create_data_table; verify and report.
