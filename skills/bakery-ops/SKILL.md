---
name: bakery-ops
id: bakery-ops
description: Bakery operations (نانوایی): Product(نان نوع,weight,price). Use for bakery operations work in excel.
version: 1.0
host: excel
title_en: Bakery operations
title_fa: نانوایی
triggers: bakery operations, نانوایی فروش نان, آرد و خمیر
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Product(نان نوع,weight,price); Production(date,flour used کیلو,loaves made); Sale(customer/product,qty,rate,total,paid,قرض); FlourStock(opening,purchases,used,remaining).
- Loaves per کیلو flour tracked to spot waste.
- day-old bread discounted/marked, not sold as fresh.
- قرض customers (hotels/shops) balanced per customer.
- flour remaining derived.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: mixing flour کیلو with loaves count.
- negative flour stock.
- daily cash reconciles with sales.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- نانوایی: آرد و خمیر, قرض, نان نوع, نانوایی فروش نان, کیلو. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «فروش نان و مصرف آرد نانوایی را حساب کن» -> load_skill {bakery-ops}, then build_database; verify and report in Dari.
- "Calculate bakery bread sales and flour use" -> load_skill {bakery-ops}, then build_database; verify and report.
