---
name: money-exchange
id: money-exchange
description: Money exchange (صرافی): Rate(date,currency,buy rate,sell rate). Use for money exchange work in excel.
version: 1.0
host: excel
title_en: Money exchange
title_fa: صرافی
triggers: money exchange, صرافی نرخ دالر, تبدیل پول
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Rate(date,currency,buy rate,sell rate); Exchange(customer,from currency,amount,rate snapshot,to amount,commission); CashBox(currency,opening,in,out,closing).
- To amount = amount*rate snapshot, direction explicit.
- buy/sell rate never swapped.
- cash box per currency reconciles.
- large transaction identity recorded per rules given.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: mixing currencies in one total.
- rate changed after exchange.
- closing cash formula.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- صرافی: تبدیل پول, صرافی نرخ دالر. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «نرخ روز و تبدیل‌های صرافی را حساب کن» -> load_skill {money-exchange}, then build_database; verify and report in Dari.
- "Calculate daily rates and exchanges" -> load_skill {money-exchange}, then build_database; verify and report.
