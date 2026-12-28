---
name: blood-bank
id: blood-bank
description: Blood bank (بانک خون): Donor(name,phone,blood group,last donation date,eligible date). Use for blood bank work in excel.
version: 1.0
host: excel
title_en: Blood bank
title_fa: بانک خون
triggers: blood bank, بانک خون گروپ, اهدای خون
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Donor(name,phone,blood group,last donation date,eligible date); Unit(group,donation date,expiry,status); Issue(unit,hospital,patient ref,date).
- Group exact (A+/O- etc), issue only matching/compatible per hospital rule given.
- expired unit never issued.
- donor eligibility interval from medical rule given, not invented.
- stock by group derived.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: issuing expired/mismatched unit.
- inventing eligibility rules.
- stock by group reconciles.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- بانک خون: اهدای خون, بانک خون گروپ. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موجودی خون بر اساس گروپ و انقضا را نشان بده» -> load_skill {blood-bank}, then build_database; verify and report in Dari.
- "Show blood stock by group and expiry" -> load_skill {blood-bank}, then build_database; verify and report.
