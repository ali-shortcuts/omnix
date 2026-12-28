---
name: car-wash
id: car-wash
description: Car wash (موتر شویی): Service(name,vehicle type,price). Use for car wash work in excel.
version: 1.0
host: excel
title_en: Car wash
title_fa: موتر شویی
triggers: car wash, موتر شویی فروش, شستن موتر
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Service(name,vehicle type,price); Sale(date,plate,service,amount,paid,worker); Worker(name,period,cars washed,share); Expense(water/soap/electricity,amount).
- Price by vehicle type explicit.
- worker share from agreement.
- daily cars count reconciles with sales.
- expense per car derived.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: share on cancelled sale.
- plate recorded wrong.
- daily cash exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- موتر شویی: شستن موتر, موتر شویی فروش. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «فروش روزانه موتر شویی و سهم کارگر را حساب کن» -> load_skill {car-wash}, then build_database; verify and report in Dari.
- "Calculate daily car wash sales and worker share" -> load_skill {car-wash}, then build_database; verify and report.
