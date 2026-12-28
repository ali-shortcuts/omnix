---
name: procurement-advanced
id: procurement-advanced
description: Procurement advanced (تدارکات پیشرفته): Request(item,qty,department,needed date,status). Use for procurement advanced work in excel.
version: 1.0
host: excel
title_en: Procurement advanced
title_fa: تدارکات پیشرفته
triggers: procurement, تدارکات خرید, نرخ‌گیری, قرارداد خرید
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Request(item,qty,department,needed date,status); Quotation(request,supplier,unit price,delivery days); PurchaseOrder(supplier,item,qty,rate,total,status); Delivery(order,date,qty received,accepted/rejected).
- Chosen quotation reason recorded (price/delivery).
- received qty cannot exceed ordered without note.
- rejected goods not added to stock.
- total = qty*rate snapshot.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: purchase without request/quotation trail when rules require.
- partial delivery balance exact.
- supplier totals reconcile.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تدارکات پیشرفته: تدارکات خرید, قرارداد خرید, نرخ‌گیری. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «خریدهای تدارکات و تحویلی‌ها را ثبت کن» -> load_skill {procurement-advanced}, then build_database; verify and report in Dari.
- "Register procurement purchases and deliveries" -> load_skill {procurement-advanced}, then build_database; verify and report.
