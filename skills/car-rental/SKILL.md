---
name: car-rental
id: car-rental
description: Car rental (کرایه موتر): Vehicle(plate,model,year,daily rate,status). Use for car rental work in excel.
version: 1.0
host: excel
title_en: Car rental
title_fa: کرایه موتر
triggers: car rental, کرایه موتر ثبت, موتر کرایی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Vehicle(plate,model,year,daily rate,status); Customer(name,تذکره,phone,licence); Rental(vehicle,customer,start,end,days,total=days*rate,deposit,paid,balance); Damage(rental,description,cost).
- Days = end-start minimum 1.
- overlapping rentals of same vehicle forbidden.
- deposit returned minus agreed damage only.
- fuel/odometer in-out recorded.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: renting a vehicle already out.
- balance includes damage only when agreed.
- overdue returns flagged.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- کرایه موتر: تذکره, موتر کرایی, کرایه موتر ثبت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موترهای کرایی و برگشت‌های دیرشده را بساز» -> load_skill {car-rental}, then build_database; verify and report in Dari.
- "Build rental cars and overdue returns" -> load_skill {car-rental}, then build_database; verify and report.
