---
name: budget-advanced
id: budget-advanced
description: Budget advanced (بودجه پیشرفته): BudgetLine(code,title,تخصیص,period). Use for budget advanced work in excel.
version: 1.0
host: excel
title_en: Budget advanced
title_fa: بودجه پیشرفته
triggers: budget tracking, تخصیص بودجه, مصرف بودجه, مانده بودجه
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: BudgetLine(code,title,تخصیص,period); Expense(line,date,description,amount,document no); Commitment(line,amount,status); Summary(line,allocated,spent,committed,remaining).
- Remaining = تخصیص - spent - committed, formula only.
- expense needs document/reference.
- overspend flagged before saving, not after.
- AFN/USD budget lines separate.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: spending beyond تخصیص silently.
- remaining typed by hand.
- line totals reconcile with expenses.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- بودجه پیشرفته: تخصیص, تخصیص بودجه, مانده بودجه, مصرف بودجه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «بودجه، مصرف و مانده هر ردیف را نشان بده» -> load_skill {budget-advanced}, then build_database; verify and report in Dari.
- "Show budget, spending and remaining per line" -> load_skill {budget-advanced}, then build_database; verify and report.
