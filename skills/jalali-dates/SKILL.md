---
name: jalali-dates
id: jalali-dates
description: Jalali dates (تاریخ شمسی): Date(Jalali text yyyy/mm/dd,month name حمل..حوت). Use for jalali dates work in any.
version: 1.0
host: any
title_en: Jalali dates
title_fa: تاریخ شمسی
triggers: jalali dates, تاریخ شمسی تبدیل, ماه حمل حوت
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Date(Jalali text yyyy/mm/dd,month name حمل..حوت); Conversion(Gregorian only when user asks); Sorting(sortable key).
- Jalali months 31/31/31/31/31/31/30/30/30/30/30/29-30 days.
- text dates sort correctly only zero-padded yyyy/mm/dd.
- leap year اسفند 30 in leap years.
- never silently convert user's Jalali date to Gregorian.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: invalid day like 1403/07/31.
- mixing date systems in one column.
- invented conversion.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تاریخ شمسی: تاریخ شمسی تبدیل, حمل, حوت, ماه حمل حوت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact any target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «تاریخ‌های شمسی را مرتب و بررسی کن» -> load_skill {jalali-dates}, then insert_formula; verify and report in Dari.
- "Sort and validate Jalali dates" -> load_skill {jalali-dates}, then insert_formula; verify and report.
