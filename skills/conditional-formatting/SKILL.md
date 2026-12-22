---
name: conditional-formatting
id: conditional-formatting
description: Conditional formatting (قالب‌بندی شرطی): Rule(range,condition,fill/font). Use for conditional formatting work in excel.
version: 1.0
host: excel
title_en: Conditional formatting
title_fa: قالب‌بندی شرطی
triggers: conditional formatting, رنگ شرطی باقی‌مانده, برجسته کردن سررسید
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Rule(range,condition,fill/font); Legend(meaning of each colour).
- Rule uses relative row reference so it follows each record.
- overdue/balance colours have a legend.
- rules do not paint the header/totals.
- duplicate rules removed.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: colour as the only record of status.
- white text on light fill.
- rule range covering whole column beyond data.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- قالب‌بندی شرطی: برجسته کردن سررسید, رنگ شرطی باقی‌مانده. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «باقی‌مانده‌های سررسید گذشته را سرخ کن» -> load_skill {conditional-formatting}, then execute_office_capability; verify and report in Dari.
- "Highlight overdue balances in red" -> load_skill {conditional-formatting}, then execute_office_capability; verify and report.
