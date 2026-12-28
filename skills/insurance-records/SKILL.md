---
name: insurance-records
id: insurance-records
description: Insurance records (بیمه): Policy(holder,type,number,start,end,premium,paid,balance). Use for insurance records work in excel.
version: 1.0
host: excel
title_en: Insurance records
title_fa: بیمه
triggers: insurance records, بیمه موتر و صحت, حق بیمه
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Policy(holder,type,number,start,end,premium,paid,balance); Claim(policy,date,event,amount claimed,status,paid); Renewal(policy,due date,reminder).
- Expiry/renewal list by date.
- claim status from insurer decision, not promised.
- premium balance derived.
- policy number exact.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: promising claim approval.
- expired policy shown active.
- balances exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- بیمه: بیمه موتر و صحت, حق بیمه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «پالیسی‌های بیمه و ختم آن‌ها را نشان بده» -> load_skill {insurance-records}, then build_database; verify and report in Dari.
- "Show insurance policies and expiries" -> load_skill {insurance-records}, then build_database; verify and report.
