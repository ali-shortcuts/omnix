---
name: receipt-design
id: receipt-design
description: Receipt design (طرح رسید): Receipt(رسید نمبر,date,received from,amount AFN/USD,for what,received by,signature). Use for receipt design work in excel.
version: 1.0
host: excel
title_en: Receipt design
title_fa: طرح رسید
triggers: receipt design, رسید پول, رسید پرداخت
task_types: table, print
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Receipt(رسید نمبر,date,received from,amount AFN/USD,for what,received by,signature); Counterfoil(same number,amount,date).
- Amount in figures and words both shown and equal.
- currency explicit, AFN/USD never ambiguous.
- receipt numbers sequential, cancelled receipt kept marked لغو.
- In Word, a single رسید پول is document.template_receipt (amount+currency+purpose from the user, مبلغ به عدد و حروف equal); this Excel skill is for a receipt register/design.
- Tool: load_skill, then create_data_table; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: reusing receipt number.
- words/figures mismatch.
- payer and purpose always named.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- طرح رسید: رسید نمبر, رسید پرداخت, رسید پول. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before create_data_table; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «رسید پول با مبلغ به حروف و عدد بساز» -> load_skill {receipt-design}, then create_data_table; verify and report in Dari.
- "Build a money receipt with amount in words and figures" -> load_skill {receipt-design}, then create_data_table; verify and report.
