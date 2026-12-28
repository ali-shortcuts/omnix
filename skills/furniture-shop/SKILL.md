---
name: furniture-shop
id: furniture-shop
description: Furniture shop (فرنیچر فروشی): Item(name,material,dimensions,buy/make cost,sell price,stock). Use for furniture shop work in excel.
version: 1.0
host: excel
title_en: Furniture shop
title_fa: فرنیچر فروشی
triggers: furniture shop, فرنیچر و مبل, سفارش فرنیچر
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Item(name,material,dimensions,buy/make cost,sell price,stock); Order(customer,item,qty,advance,balance,due,delivery); Delivery(order,date,address,receiver).
- Dimensions in متر/سانتی stated.
- made-to-order advance and due date tracked.
- delivery cost separate line.
- stock excludes customer orders.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: promising delivery date not agreed.
- balance = price+delivery-advance.
- overdue orders flagged.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- فرنیچر فروشی: سفارش فرنیچر, فرنیچر و مبل. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «سفارش‌های فرنیچر و تحویلی‌ها را ثبت کن» -> load_skill {furniture-shop}, then build_database; verify and report in Dari.
- "Register furniture orders and deliveries" -> load_skill {furniture-shop}, then build_database; verify and report.
