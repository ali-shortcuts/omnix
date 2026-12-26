---
name: microfinance
id: microfinance
description: Microfinance (قرضه کوچک): Client(name,ولد,phone,group). Use for microfinance work in excel.
version: 1.0
host: excel
title_en: Microfinance
title_fa: قرضه کوچک
triggers: microfinance, قرضه کوچک قسط, وام گروهی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Client(name,ولد,phone,group); Loan(client,principal,term months,instalment,start,status); Repayment(loan,date,amount,balance after); Arrears(loan,days late,amount due).
- Balance = principal+agreed charges-repayments, charges only as contracted.
- instalment schedule dates generated, arrears aged.
- group guarantee recorded when used.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: hidden charges.
- repayment not reducing balance.
- arrears list exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- قرضه کوچک: قرضه کوچک قسط, وام گروهی, ولد. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «قرضه‌ها، قسط‌ها و دیرکردها را بساز» -> load_skill {microfinance}, then build_database; verify and report in Dari.
- "Build loans, instalments and arrears" -> load_skill {microfinance}, then build_database; verify and report.
