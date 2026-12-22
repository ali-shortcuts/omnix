---
name: clothing-shop
id: clothing-shop
description: Clothing shop (لباس فروشی): Item(name,size,colour,buy price,sell price,stock). Use for clothing shop work in excel.
version: 1.0
host: excel
title_en: Clothing shop
title_fa: لباس فروشی
triggers: clothing shop, لباس فروشی موجودی, سایز و رنگ لباس
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Item(name,size,colour,buy price,sell price,stock); Sale(customer,item,qty,rate,total,paid,balance); Return(sale,date,reason,refund/exchange).
- Stock per size+colour, not just item name.
- exchange keeps both rows linked.
- discount line separate from rate.
- seasonal stock flagged.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: selling size with zero stock silently.
- deleting returned sale.
- balance per customer exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- لباس فروشی: سایز و رنگ لباس, لباس فروشی موجودی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موجودی لباس بر اساس سایز و رنگ را بساز» -> load_skill {clothing-shop}, then build_database; verify and report in Dari.
- "Build clothing stock by size and colour" -> load_skill {clothing-shop}, then build_database; verify and report.
