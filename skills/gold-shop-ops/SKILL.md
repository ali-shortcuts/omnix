---
name: gold-shop-ops
id: gold-shop-ops
description: Gold shop operations (طلا فروشی): Item(name,عیار 18/21/24,weight گرام,اجرت ساخت,price). Use for gold shop operations work in excel.
version: 1.0
host: excel
title_en: Gold shop operations
title_fa: طلا فروشی
triggers: gold shop operations, عیار طلا, اجرت ساخت, وزن طلا گرام
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Item(name,عیار 18/21/24,weight گرام,اجرت ساخت,price); Rate(date,عیار,price per گرام); Sale(customer,item,weight,rate snapshot,اجرت,total,paid,balance); BuyBack(customer,weight,عیار,rate,total).
- Price = weight*rate(عیار) + اجرت ساخت, rate snapshot per sale.
- old-gold exchange valued separately, not netted silently.
- weight in گرام with مثقال only if user states conversion.
- stock weight by عیار.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: mixing عیار rates.
- changing today's rate rewriting past sales.
- balance per customer exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- طلا فروشی: اجرت, اجرت ساخت, عیار, عیار , عیار طلا, وزن طلا گرام. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «قیمت طلا با عیار و اجرت ساخت را حساب کن» -> load_skill {gold-shop-ops}, then build_database; verify and report in Dari.
- "Calculate gold price with karat and making charge" -> load_skill {gold-shop-ops}, then build_database; verify and report.
