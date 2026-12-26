---
name: comparison-slides
id: comparison-slides
description: Comparison slides (اسلاید مقایسه): Options(A,B). Use for comparison slides work in powerpoint.
version: 1.0
host: powerpoint
title_en: Comparison slides
title_fa: اسلاید مقایسه
triggers: comparison slides, مقایسه دو گزینه, مقایسه قیمت و کیفیت
task_types: deck, edit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Options(A,B); Criteria(price,quality,time,warranty); Verdict(recommendation,reason).
- Same criteria both options.
- price currency/terms equal basis.
- recommendation follows criteria.
- missing data marked نامعلوم.
- Tool: load_skill, then insert_slide; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: cherry-picked criteria.
- comparing different units.
- invented competitor data.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- اسلاید مقایسه: مقایسه دو گزینه, مقایسه قیمت و کیفیت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact powerpoint target before insert_slide; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «دو گزینه را در یک اسلاید مقایسه کن» -> load_skill {comparison-slides}, then insert_slide; verify and report in Dari.
- "Compare two options on one slide" -> load_skill {comparison-slides}, then insert_slide; verify and report.
