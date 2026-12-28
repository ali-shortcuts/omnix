---
name: electronics-shop
id: electronics-shop
description: Electronics shop (وسایل برقی): Item(name,brand,model,serial,buy,sell,stock,warranty months). Use for electronics shop work in excel.
version: 1.0
host: excel
title_en: Electronics shop
title_fa: وسایل برقی
triggers: electronics shop, وسایل برقی فروشی, ضمانت وسیله برقی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Item(name,brand,model,serial,buy,sell,stock,warranty months); Sale(customer,item,serial,price,paid,balance,warranty end); Service(item,fault,cost,status).
- Serial unique for big items.
- warranty end derived from sale date.
- service item ownership clear.
- instalment balance per customer.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: duplicate serial sale.
- warranty promised beyond supplier terms given.
- stock excludes service units.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- وسایل برقی: ضمانت وسیله برقی, وسایل برقی فروشی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «وسایل برقی موجود و ضمانت‌ها را ثبت کن» -> load_skill {electronics-shop}, then build_database; verify and report in Dari.
- "Register electronics stock and warranties" -> load_skill {electronics-shop}, then build_database; verify and report.
