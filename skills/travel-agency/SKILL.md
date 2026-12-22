---
name: travel-agency
id: travel-agency
description: Travel agency (آژانس مسافرتی): Client(name,پاسپورت,phone). Use for travel agency work in excel.
version: 1.0
host: excel
title_en: Travel agency
title_fa: آژانس مسافرتی
triggers: travel agency, تکت طیاره, ویزه و سفر
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Client(name,پاسپورت,phone); Booking(client,route,date,airline,ticket no,price,paid,balance,status); VisaCase(client,country,documents,status,fee).
- Ticket number/passport copied exactly.
- balance before travel flagged.
- visa outcome recorded as decided by embassy, never promised.
- refund/cancel terms noted.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: guaranteeing visa.
- passport number altered.
- balances exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- آژانس مسافرتی: تکت طیاره, ویزه و سفر, پاسپورت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «رزرو تکت و قضیه‌های ویزه را ثبت کن» -> load_skill {travel-agency}, then build_database; verify and report in Dari.
- "Register ticket bookings and visa cases" -> load_skill {travel-agency}, then build_database; verify and report.
