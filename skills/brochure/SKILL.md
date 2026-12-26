---
name: brochure
id: brochure
description: Brochure (بروشور): Panels(cover,services,prices,contact). Use for brochure work in word.
version: 1.0
host: word
title_en: Brochure
title_fa: بروشور
triggers: brochure design, بروشور خدمات, معرفی شرکت چاپی
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Panels(cover,services,prices,contact); Fold(A4 tri-fold order); Contact(phone,address,map note).
- Panel order correct when folded.
- price+currency exact.
- contact on back panel.
- print margins safe for folding.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: panels in wrong fold order.
- outdated prices.
- contact missing.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- بروشور: بروشور خدمات, معرفی شرکت چاپی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «بروشور سه‌لایه خدمات دکان بساز» -> load_skill {brochure}, then execute_office_capability; verify and report in Dari.
- "Build a tri-fold brochure for shop services" -> load_skill {brochure}, then execute_office_capability; verify and report.
