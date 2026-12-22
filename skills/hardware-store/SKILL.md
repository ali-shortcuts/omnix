---
name: hardware-store
id: hardware-store
description: Hardware store (ابزار فروشی): Item(name,size,unit دانه/بسته/کیلو,buy,sell,stock). Use for hardware store work in excel.
version: 1.0
host: excel
title_en: Hardware store
title_fa: ابزار فروشی
triggers: hardware store, ابزار فروشی موجودی, پیچ و میخ
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Item(name,size,unit دانه/بسته/کیلو,buy,sell,stock); Sale(customer,item,qty,rate,total,paid,balance); Purchase(supplier,item,qty,cost).
- Size distinguishes items (پیچ سایز).
- pack vs piece price explicit.
- stock derived.
- slow items flagged by last sale date.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: selling pack at piece price.
- stock typed by hand.
- balance exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- ابزار فروشی: ابزار فروشی موجودی, بسته, دانه, پیچ و میخ, کیلو. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موجودی ابزار بر اساس سایز را نشان بده» -> load_skill {hardware-store}, then build_database; verify and report in Dari.
- "Show hardware stock by size" -> load_skill {hardware-store}, then build_database; verify and report.
