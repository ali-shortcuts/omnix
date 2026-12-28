---
name: invoice-design
id: invoice-design
description: Invoice design (طرح بل): Header(shop name,phone,address,بل نمبر,date,customer). Use for invoice design work in excel.
version: 1.0
host: excel
title_en: Invoice design
title_fa: طرح بل
triggers: invoice design, بل فروش طرح, فاکتور چاپی
task_types: table, print
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Header(shop name,phone,address,بل نمبر,date,customer); Line(item,qty,unit,rate,amount=qty*rate); Footer(subtotal,discount,total,paid,balance,signature).
- بل نمبر unique sequential.
- amount and total are formulas.
- discount shown as its own line, never hidden in rate.
- print area fits one page with shop header repeated.
- Tool: load_skill, then create_data_table; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: typed line amounts.
- balance = total-paid.
- Dari headings canonical (بل، مجموع، باقی‌مانده).
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- طرح بل: بل فروش طرح, بل نمبر, فاکتور چاپی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before create_data_table; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «یک بل فروش چاپی با مجموع و باقی بساز» -> load_skill {invoice-design}, then create_data_table; verify and report in Dari.
- "Build a printable sales invoice with total and balance" -> load_skill {invoice-design}, then create_data_table; verify and report.
