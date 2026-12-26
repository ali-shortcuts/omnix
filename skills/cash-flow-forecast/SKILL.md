---
name: cash-flow-forecast
id: cash-flow-forecast
description: Cash flow forecast (پیش‌بینی جریان نقدی): Inflow(expected receipts by date,confidence). Use for cash flow forecast work in excel.
version: 1.0
host: excel
title_en: Cash flow forecast
title_fa: پیش‌بینی جریان نقدی
triggers: cash flow forecast, پیش‌بینی پول نقد ماه آینده, ورودی خروجی نقدی
task_types: formula, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Inflow(expected receipts by date,confidence); Outflow(rent,payroll,purchases due); Balance(opening,weekly closing).
- Forecast separate from actuals, assumptions labelled.
- قرض receipts by due date not sale date.
- closing = opening+in-out each week.
- shortfall week flagged.
- Tool: load_skill, then insert_formula; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: presenting forecast as guaranteed.
- mixing actual and forecast rows.
- negative closing hidden.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- پیش‌بینی جریان نقدی: ه آینده, ورودی خروجی نقدی, پیش‌بینی پول نقد ما. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before insert_formula; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «جریان نقدی چهار هفته آینده را پیش‌بینی کن» -> load_skill {cash-flow-forecast}, then insert_formula; verify and report in Dari.
- "Forecast cash flow for the next four weeks" -> load_skill {cash-flow-forecast}, then insert_formula; verify and report.
