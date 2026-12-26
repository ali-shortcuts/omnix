---
name: charity-fund
id: charity-fund
description: Charity fund (صندوق خیریه): Donation(donor or anonymous,date,amount,currency,purpose). Use for charity fund work in excel.
version: 1.0
host: excel
title_en: Charity fund
title_fa: صندوق خیریه
triggers: charity fund, کمک خیریه ثبت, زکات و صدقه
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Donation(donor or anonymous,date,amount,currency,purpose); Aid(recipient,need,amount,date,approved by); FundBalance(purpose,received,given,remaining).
- Restricted purpose money spent only on that purpose.
- anonymous donor stays anonymous.
- remaining per purpose derived.
- approval recorded before aid.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: mixing زکات/restricted funds with general.
- naming anonymous donor.
- balance reconciles.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- صندوق خیریه: زکات و صدقه, کمک خیریه ثبت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «کمک‌های رسیده و داده‌شده صندوق را حساب کن» -> load_skill {charity-fund}, then build_database; verify and report in Dari.
- "Calculate charity received and given" -> load_skill {charity-fund}, then build_database; verify and report.
