---
name: mobile-shop
id: mobile-shop
description: Mobile shop (موبایل فروشی): Phone(brand,model,IMEI,buy price,sell price,status). Use for mobile shop work in excel.
version: 1.0
host: excel
title_en: Mobile shop
title_fa: موبایل فروشی
triggers: mobile shop, موبایل فروشی ثبت, IMEI موبایل, ضمانت موبایل
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Phone(brand,model,IMEI,buy price,sell price,status); Sale(customer,phone,price,paid,balance,warranty months); Repair(customer,phone,fault,cost,status); Accessory(name,qty,price,stock).
- IMEI unique, one sale per IMEI.
- warranty end = sale date + months.
- repair phone is customer's property, never shop stock.
- balance per customer derived.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: duplicate IMEI sale.
- deleting repair history.
- phones in stock exclude sold/repair units.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- موبایل فروشی: ضمانت موبایل, موبایل, موبایل فروشی ثبت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موبایل‌های موجود و فروخته‌شده با IMEI را بساز» -> load_skill {mobile-shop}, then build_database; verify and report in Dari.
- "Build available and sold phones by IMEI" -> load_skill {mobile-shop}, then build_database; verify and report.
