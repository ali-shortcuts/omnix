---
name: beauty-salon
id: beauty-salon
description: Beauty salon (سالون زیبایی): Service(name,price,duration). Use for beauty salon work in excel.
version: 1.0
host: excel
title_en: Beauty salon
title_fa: سالون زیبایی
triggers: beauty salon, سالون زیبایی نوبت, آرایش عروس
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Service(name,price,duration); Booking(customer,service,date,time,advance,balance,status); Package(name,services,price); ProductStock(item,qty,expiry).
- Bridal/package booking blocks enough time.
- advance non-refundable only if stated to customer.
- product expiry tracked.
- privacy: customer list never shared.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: overlapping long services.
- inventing package contents.
- balance per booking exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- سالون زیبایی: آرایش عروس, سالون زیبایی نوبت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «رزروهای سالون زیبایی و پکیج عروس را ثبت کن» -> load_skill {beauty-salon}, then build_database; verify and report in Dari.
- "Register beauty salon bookings and bridal packages" -> load_skill {beauty-salon}, then build_database; verify and report.
