---
name: transport-company
id: transport-company
description: Transport company (شرکت ترانسپورتی): Vehicle(plate,type,capacity تن,driver). Use for transport company work in excel.
version: 1.0
host: excel
title_en: Transport company
title_fa: شرکت ترانسپورتی
triggers: transport company, باربری موتر بار, کرایه بار
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Vehicle(plate,type,capacity تن,driver); Shipment(customer,from,to,goods,weight تن,freight,advance,balance,status); Trip(vehicle,shipment,depart,arrive,fuel لیتر,expenses).
- Weight vs capacity checked.
- freight rule per تن/route stated.
- balance on delivery.
- fuel per trip tracked.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: overloading beyond capacity in plan.
- balance hidden.
- vehicle double-assigned.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- شرکت ترانسپورتی: باربری موتر بار, لیتر, کرایه بار. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «بارها، کرایه و باقی‌مانده ترانسپورت را بساز» -> load_skill {transport-company}, then build_database; verify and report in Dari.
- "Build shipments, freight and balances" -> load_skill {transport-company}, then build_database; verify and report.
