---
name: pharmacy
id: pharmacy
description: Pharmacy (دواخانه): Medicine(name,strength,form,expiry,buy price,sell price,stock). Use for pharmacy work in excel.
version: 1.0
host: excel
title_en: Pharmacy
title_fa: دواخانه
triggers: pharmacy stock, موجودی دوا, تاریخ انقضای دوا, دواخانه سیستم
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Medicine(name,strength,form,expiry,buy price,sell price,stock); Purchase(supplier,medicine,qty,unit cost,date); Sale(customer,medicine,qty,rate snapshot,total); ExpiryAlert(medicine,expiry,days left).
- Stock = opening + purchases - sales, cancelled rows excluded.
- sell rate is a per-sale snapshot.
- expired medicine is flagged, never sold.
- batch/expiry tracked per purchase.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: selling expired stock silently.
- stock never negative without explanation.
- near-expiry list (<=90 days) reviewed.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- دواخانه: تاریخ انقضای دوا, دواخانه سیستم, موجودی دوا. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موجودی و تاریخ انقضای دواها را نشان بده» -> load_skill {pharmacy}, then build_database; verify and report in Dari.
- "Show medicine stock and expiry dates" -> load_skill {pharmacy}, then build_database; verify and report.
