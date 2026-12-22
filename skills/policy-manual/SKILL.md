---
name: policy-manual
id: policy-manual
description: Policy manual (مقرره و پالیسی): Policy(purpose,scope). Use for policy manual work in word.
version: 1.0
host: word
title_en: Policy manual
title_fa: مقرره و پالیسی
triggers: policy manual, پالیسی دفتر, مقرره داخلی
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Policy(purpose,scope); Rules(numbered,owner,effective date); Exceptions(approval); Review(next review date,version).
- Version+effective date on cover.
- rules numbered for reference.
- owner approves, model does not invent authority.
- review date set.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: presenting draft as approved policy.
- unnumbered contradictory rules.
- no version.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- مقرره و پالیسی: مقرره داخلی, پالیسی دفتر. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «پالیسی حاضری دفتر را با نسخه و تاریخ بنویس» -> load_skill {policy-manual}, then execute_office_capability; verify and report in Dari.
- "Write office attendance policy with version" -> load_skill {policy-manual}, then execute_office_capability; verify and report.
