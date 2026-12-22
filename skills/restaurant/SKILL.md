---
name: restaurant
id: restaurant
description: Restaurant (رستورانت): MenuItem(name,category,price,available). Use for restaurant work in excel.
version: 1.0
host: excel
title_en: Restaurant
title_fa: رستورانت
triggers: restaurant orders, سفارش رستورانت, میز رستورانت, منیوی غذا
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: MenuItem(name,category,price,available); Table(number,seats,status); Order(table,date,items,qty,rate snapshot,total,status); Payment(order,amount,method).
- Order total = sum(qty*rate snapshot).
- cancelled order never counts in daily sales.
- table status frees only after payment/close.
- AFN and USD totals separate.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: changing menu price rewriting old orders.
- daily sales reconcile with payments.
- open orders per table unique.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- رستورانت: سفارش رستورانت, منیوی غذا, میز رستورانت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «سفارش‌های امروز رستورانت و فروش را حساب کن» -> load_skill {restaurant}, then build_database; verify and report in Dari.
- "Calculate today's restaurant orders and sales" -> load_skill {restaurant}, then build_database; verify and report.
