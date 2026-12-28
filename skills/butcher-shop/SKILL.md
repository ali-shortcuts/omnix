---
name: butcher-shop
id: butcher-shop
description: Butcher shop (قصابی): Purchase(animal/meat,weight کیلو,cost per کیلو,total,date). Use for butcher shop work in excel.
version: 1.0
host: excel
title_en: Butcher shop
title_fa: قصابی
triggers: butcher shop, قصابی گوشت, وزن گوشت کیلو
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Purchase(animal/meat,weight کیلو,cost per کیلو,total,date); Sale(customer,cut,weight,rate snapshot,total,paid,قرض); Stock(meat type,kg in,kg sold,kg left,waste kg).
- Sold+waste+left reconciles with purchased kg.
- rate per کیلو snapshot per sale.
- same-day meat freshness date shown.
- قرض per customer derived.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: hiding waste inside sales weight.
- rate change rewriting old sales.
- kg totals reconcile.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- قصابی: قرض, قصابی گوشت, وزن گوشت کیلو, کیلو. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «خرید و فروش گوشت قصابی را با کیلو ثبت کن» -> load_skill {butcher-shop}, then build_database; verify and report in Dari.
- "Register butcher meat purchases and sales by kilo" -> load_skill {butcher-shop}, then build_database; verify and report.
