---
name: printing
id: printing
description: Printing shop (چاپخانه): Job(customer,product,size,qty,unit price,total,advance,balance,due,status). Use for printing shop work in excel.
version: 1.0
host: excel
title_en: Printing shop
title_fa: چاپخانه
triggers: printing jobs, چاپ سفارش, چاپخانه, بنر و کارت
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Job(customer,product,size,qty,unit price,total,advance,balance,due,status); Material(paper/ink,stock,unit); Machine(name,status,last service); Delivery(job,date,receiver).
- Total = qty*unit price with size recorded (A4/A3/banner متر).
- rush jobs flagged with due time.
- material stock decreases by job usage.
- reprint due to shop error is not charged twice.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: charging reprint of shop's own mistake.
- balance reconciles.
- jobs due today listed first.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- چاپخانه: بنر و کارت, چاپ سفارش, چاپخانه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «سفارش‌های چاپ و باقی‌مانده مشتری‌ها را بساز» -> load_skill {printing}, then build_database; verify and report in Dari.
- "Build print jobs and customer balances" -> load_skill {printing}, then build_database; verify and report.
