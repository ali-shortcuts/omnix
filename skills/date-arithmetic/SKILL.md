---
name: date-arithmetic
id: date-arithmetic
description: Date arithmetic (حساب تاریخ): Dates(start,due,today). Use for date arithmetic work in excel.
version: 1.0
host: excel
title_en: Date arithmetic
title_fa: حساب تاریخ
triggers: date arithmetic excel, تفاوت دو تاریخ, سررسید قرض روز
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Dates(start,due,today); Result(days between,age,overdue days); Calendar(Jalali text vs Excel date).
- Excel dates are numbers, Jalali text needs explicit conversion/sort key.
- overdue = today-due only when balance>0.
- month length from calendar, not 30 assumed.
- EDATE/DATEDIF version checked.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: subtracting Jalali text as numbers.
- age from guessed birth date.
- due date before start unflagged.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- حساب تاریخ: تفاوت دو تاریخ, سررسید قرض روز. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «روزهای دیرکرد قرض‌ها را حساب کن» -> load_skill {date-arithmetic}, then insert_formula; verify and report in Dari.
- "Calculate overdue days for debts" -> load_skill {date-arithmetic}, then insert_formula; verify and report.
