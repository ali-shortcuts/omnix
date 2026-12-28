---
name: shoe-shop
id: shoe-shop
description: Shoe shop (بوت فروشی): Item(model,size,colour,buy,sell,stock pairs). Use for shoe shop work in excel.
version: 1.0
host: excel
title_en: Shoe shop
title_fa: بوت فروشی
triggers: shoe shop, بوت فروشی سایز, کفش موجودی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Item(model,size,colour,buy,sell,stock pairs); Sale(customer,item,pairs,rate,total,paid,balance); Repair(customer,shoe,fault,cost,status).
- Stock counted in pairs per size.
- one pair left flagged for reorder.
- repair shoes are customer property, not stock.
- warranty/exchange days stated.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: counting single shoe as pair.
- repair item in stock.
- size stock never negative unexplained.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- بوت فروشی: بوت فروشی سایز, کفش موجودی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موجودی بوت بر اساس سایز را نشان بده» -> load_skill {shoe-shop}, then build_database; verify and report in Dari.
- "Show shoe stock by size" -> load_skill {shoe-shop}, then build_database; verify and report.
