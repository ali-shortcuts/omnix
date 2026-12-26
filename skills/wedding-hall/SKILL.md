---
name: wedding-hall
id: wedding-hall
description: Wedding hall (تالار عروسی): Hall(name,capacity,rate). Use for wedding hall work in excel.
version: 1.0
host: excel
title_en: Wedding hall
title_fa: تالار عروسی
triggers: wedding hall booking, تالار عروسی رزرو, محفل عروسی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Hall(name,capacity,rate); Booking(customer,date,shift day/night,guests,total,advance,balance,status); Service(booking,food/music/decoration,amount); Payment(booking,date,amount).
- One hall+date+shift can have only one active booking.
- advance and balance derived from payments.
- guest count checked against capacity.
- cancellation terms recorded, not invented.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: double-booking same shift.
- calendar of booked dates exact.
- balance = total+services-paid.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تالار عروسی: تالار عروسی رزرو, محفل عروسی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «رزروهای تالار عروسی این ماه را نشان بده» -> load_skill {wedding-hall}, then build_database; verify and report in Dari.
- "Show this month's wedding hall bookings" -> load_skill {wedding-hall}, then build_database; verify and report.
