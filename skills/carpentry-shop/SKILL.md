---
name: carpentry-shop
id: carpentry-shop
description: Carpentry shop (نجاری): Order(customer,item,wood type,dimensions,price,advance,balance,due,status). Use for carpentry shop work in excel.
version: 1.0
host: excel
title_en: Carpentry shop
title_fa: نجاری
triggers: carpentry, نجاری دروازه چوبی, الماری سفارش
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Order(customer,item,wood type,dimensions,price,advance,balance,due,status); WoodStock(type,متر مکعب/تخته,remaining); Delivery(order,date,address).
- Wood type+dimensions drive price.
- customer-supplied wood recorded separately.
- drying/seasoning note when relevant.
- balance derived.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: substituting wood type silently.
- overdue orders list.
- stock never negative.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- نجاری: الماری سفارش, تخته, متر مکعب, نجاری دروازه چوبی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «سفارش‌های نجاری و چوب موجود را بساز» -> load_skill {carpentry-shop}, then build_database; verify and report in Dari.
- "Build carpentry orders and wood stock" -> load_skill {carpentry-shop}, then build_database; verify and report.
