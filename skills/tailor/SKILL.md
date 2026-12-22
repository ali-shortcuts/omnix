---
name: tailor
id: tailor
description: Tailor (خیاطی): Customer(name,phone). Use for tailor work in excel.
version: 1.0
host: excel
title_en: Tailor
title_fa: خیاطی
triggers: tailor orders, خیاطی سفارش, اندازه لباس, دوخت
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Customer(name,phone); Measurement(customer,قد,شانه,آستین,کمر,پاچه,date); Order(customer,garment,cloth,qty,price,advance,balance,due date,status); Delivery(order,date,received by).
- Latest measurement wins but old ones stay dated.
- balance = price-advance.
- due-date list sorted, overdue flagged.
- cloth provided by customer vs shop recorded separately.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: overwriting old measurements.
- advance never exceeds price without note.
- ready-but-not-delivered list exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- خیاطی: آستین, اندازه لباس, خیاطی سفارش, دوخت, شانه, پاچه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «سفارش‌های خیاطی و اندازه مشتری‌ها را ثبت کن» -> load_skill {tailor}, then build_database; verify and report in Dari.
- "Register tailor orders and customer measurements" -> load_skill {tailor}, then build_database; verify and report.
