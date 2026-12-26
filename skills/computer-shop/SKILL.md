---
name: computer-shop
id: computer-shop
description: Computer shop (کمپیوتر فروشی): Device(type,brand,model,serial,specs,buy,sell,status). Use for computer shop work in excel.
version: 1.0
host: excel
title_en: Computer shop
title_fa: کمپیوتر فروشی
triggers: computer shop, کمپیوتر و لپتاپ فروشی, ترمیم کمپیوتر
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Device(type,brand,model,serial,specs,buy,sell,status); Sale(customer,device,price,paid,balance,warranty); Repair(customer,device,fault,parts,labour,total,status).
- Specs recorded (RAM/storage) so price is explainable.
- repair total = parts+labour lines.
- data on customer device never copied/deleted without consent.
- serial unique.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: wiping customer data unasked.
- duplicate serial.
- repair balance reconciles.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- کمپیوتر فروشی: ترمیم کمپیوتر, کمپیوتر و لپتاپ فرو. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «لپتاپ‌های موجود و ترمیم‌ها را بساز» -> load_skill {computer-shop}, then build_database; verify and report in Dari.
- "Build available laptops and repairs" -> load_skill {computer-shop}, then build_database; verify and report.
