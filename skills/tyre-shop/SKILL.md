---
name: tyre-shop
id: tyre-shop
description: Tyre shop (تایر فروشی): Tyre(brand,size,buy,sell,stock). Use for tyre shop work in excel.
version: 1.0
host: excel
title_en: Tyre shop
title_fa: تایر فروشی
triggers: tyre shop, تایر موتر فروشی, سایز تایر
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Tyre(brand,size,buy,sell,stock); Sale(customer,vehicle,tyre,qty,rate,total,paid,balance); Service(puncture/balance/alignment,price,date).
- Size exact (e.g. 195/65R15) copied.
- old tyre trade-in valued separately.
- service income separate from tyre sales.
- stock per size.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: size typo merging variants.
- trade-in hidden in discount.
- stock reconciles.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تایر فروشی: تایر موتر فروشی, سایز تایر. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موجودی تایر بر اساس سایز و خدمات را بساز» -> load_skill {tyre-shop}, then build_database; verify and report in Dari.
- "Build tyre stock by size and services" -> load_skill {tyre-shop}, then build_database; verify and report.
