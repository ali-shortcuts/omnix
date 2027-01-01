---
name: contract-drafting
id: contract-drafting
description: Contract drafting (قرارداد نویسی): Parties(name,ولد,تذکره,address). Use for contract drafting work in word.
version: 1.0
host: word
title_en: Contract drafting
title_fa: قرارداد نویسی
triggers: contract drafting, قرارداد کرایه, قرارداد کار, توافق‌نامه
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Parties(name,ولد,تذکره,address); Subject(property/service,description); Terms(amount,currency,payment dates,duration); Clauses(obligations,termination,dispute); Signatures(parties,witnesses,date).
- Amounts in figures+words, currency explicit.
- start/end dates Jalali and Gregorian only if user gives both.
- blank fields listed as placeholders.
- advise legal review for binding contracts, do not present as legal advice.
- Typed template first: execute_office_capability document.template_contract {language,title,contractNumber,date,place,partyOne,partyTwo,subject,amount,duration,startDate,endDate,terms[],witnesses[]}; never hand-build the قرارداد skeleton, never invent parties/amount/clauses.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: inventing party identity or clauses user did not agree.
- hidden penalty terms.
- unsigned draft presented as final.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- قرارداد نویسی: تذکره, توافق‌نامه, قرارداد کار, قرارداد کرایه, ولد. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «قرارداد کرایه خانه با شرایط پرداخت بنویس» -> load_skill {contract-drafting}, then execute_office_capability; verify and report in Dari.
- "Write a house rent contract with payment terms" -> load_skill {contract-drafting}, then execute_office_capability; verify and report.
