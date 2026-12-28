---
name: dashboard-design
id: dashboard-design
description: Dashboard design (داشبورد): KPI(name,value,unit,period,target,variance). Use for dashboard design work in excel.
version: 1.0
host: excel
title_en: Dashboard design
title_fa: داشبورد
triggers: dashboard excel, داشبورد فروش, شاخص‌های کلیدی
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: KPI(name,value,unit,period,target,variance); Chart(source range,type,title); Filter(period,branch,category).
- Every KPI is a formula linked to data, never typed.
- target variance = value-target with direction (good/bad) stated.
- charts read the same filtered range as KPIs.
- one screen, print fit.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: KPI typed from memory.
- chart without title/unit.
- stale period label.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- داشبورد: داشبورد فروش, شاخص‌های کلیدی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «داشبورد فروش با شاخص و نمودار بساز» -> load_skill {dashboard-design}, then execute_office_capability; verify and report in Dari.
- "Build a sales dashboard with KPIs and charts" -> load_skill {dashboard-design}, then execute_office_capability; verify and report.
