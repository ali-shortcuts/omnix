---
name: grocery-ops
id: grocery-ops
description: Grocery operations (خوراکه فروشی): Product(name,unit کیلو/دانه/کارتن,buy price,sell price,stock,expiry). Use for grocery operations work in excel.
version: 1.0
host: excel
title_en: Grocery operations
title_fa: خوراکه فروشی
triggers: grocery operations, خوراکه فروشی موجودی, قرض مشتری خوراکه
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Product(name,unit کیلو/دانه/کارتن,buy price,sell price,stock,expiry); Purchase(supplier,product,qty,unit cost); Sale(customer,product,qty,rate snapshot,total,paid,قرض); CustomerBalance(customer,total قرض,paid,balance).
- Stock derived from purchases-sales, returns restore stock.
- unit stated per product (سیر/چارک/پاو conversions explicit).
- قرض balance per customer from sale rows.
- expired goods flagged.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: typing stock directly.
- summing کیلو with دانه.
- customer قرض list reconciles with sales.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- خوراکه فروشی: خوراکه فروشی موجودی, دانه, قرض, قرض مشتری خوراکه, کارتن, کیلو. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موجودی خوراکه و قرض مشتری‌ها را نشان بده» -> load_skill {grocery-ops}, then build_database; verify and report in Dari.
- "Show grocery stock and customer credit" -> load_skill {grocery-ops}, then build_database; verify and report.
