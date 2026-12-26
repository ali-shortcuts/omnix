---
name: building-materials
id: building-materials
description: Building materials (مواد ساختمانی): Material(name,unit بوجی/دانه/متر,buy,sell,stock). Use for building materials work in excel.
version: 1.0
host: excel
title_en: Building materials
title_fa: مواد ساختمانی
triggers: building materials, سمنت و خشت, مواد ساختمانی موجودی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Material(name,unit بوجی/دانه/متر,buy,sell,stock); Purchase(supplier,material,qty,cost); Sale(customer,material,qty,rate,total,paid,قرض,delivery); Delivery(sale,vehicle,address,date).
- Unit per material fixed (سمنت بوجی, خشت دانه, سیخ کیلو/تن).
- stock derived.
- delivery charge separate.
- قرض per contractor/customer.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: mixing تن with کیلو silently.
- negative stock.
- balances reconcile.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- مواد ساختمانی: بوجی, دانه, سمنت و خشت, قرض, متر, مواد ساختمانی موجود. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موجودی سمنت، خشت و سیخ و قرض مشتری را بساز» -> load_skill {building-materials}, then build_database; verify and report in Dari.
- "Build cement, brick and steel stock and credit" -> load_skill {building-materials}, then build_database; verify and report.
