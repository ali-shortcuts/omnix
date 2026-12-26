---
name: financial-functions
id: financial-functions
description: Financial functions (توابع مالی): Loan(principal,rate per period,periods,payment). Use for financial functions work in excel.
version: 1.0
host: excel
title_en: Financial functions
title_fa: توابع مالی
triggers: financial functions excel, قسط وام pmt, سود و اصل قرض
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Loan(principal,rate per period,periods,payment); Schedule(period,payment,interest,principal,balance).
- Rate period matches payment period (monthly rate with monthly قسط).
- sign convention stated (money out negative).
- schedule balance ends at 0.
- fees separate from interest.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: annual rate used as monthly.
- schedule not amortizing to zero.
- hidden fees in rate.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- توابع مالی: سود و اصل قرض, قسط وام . Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «قسط ماهانه قرض را با جدول پرداخت حساب کن» -> load_skill {financial-functions}, then insert_formula; verify and report in Dari.
- "Calculate monthly loan instalment with schedule" -> load_skill {financial-functions}, then insert_formula; verify and report.
