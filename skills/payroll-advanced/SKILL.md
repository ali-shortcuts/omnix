---
name: payroll-advanced
id: payroll-advanced
description: Payroll advanced (معاشات پیشرفته): Employee(name,ولد,بست,قدم,base معاش). Use for payroll advanced work in excel.
version: 1.0
host: excel
title_en: Payroll advanced
title_fa: معاشات پیشرفته
triggers: payroll calculation, معاش کارمند حساب, کسرات معاش, امتیازات
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Employee(name,ولد,بست,قدم,base معاش); Payroll(employee,month,اصل معاش,امتیازات,اضافه‌کاری,کسرات,مالیات,تقاعد,قابل تادیه); Advance(employee,date,amount,deducted month).
- قابل تادیه = اصل+امتیازات+اضافه‌کاری-کسرات-مالیات-تقاعد-پیش‌پرداخت, all formula.
- tax/pension rates only from user/official table given, never invented.
- month Jalali.
- paid status per employee+month unique.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: inventing tax rates.
- duplicate payroll row same month.
- totals row sums قابل تادیه only from data rows.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- معاشات پیشرفته: اصل معاش, اضافه‌کاری, امتیازات, بست, تقاعد, قابل تادیه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «معاش این ماه کارمندان با کسرات را حساب کن» -> load_skill {payroll-advanced}, then build_database; verify and report in Dari.
- "Calculate this month's payroll with deductions" -> load_skill {payroll-advanced}, then build_database; verify and report.
