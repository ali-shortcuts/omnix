---
name: infographic-slides
id: infographic-slides
description: Infographic slides (اینفوگرافیک): Headline(finding). Use for infographic slides work in powerpoint.
version: 1.0
host: powerpoint
title_en: Infographic slides
title_fa: اینفوگرافیک
triggers: infographic slides, اینفوگرافیک آماری, نمایش عدد بزرگ
task_types: deck, edit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Headline(finding); Numbers(value,unit,source); Icons(shapes,labels); Footer(source,date).
- Big number has unit+source+period.
- icon meaning labelled.
- contrast checked.
- no chart distortion.
- Tool: load_skill, then insert_slide; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: number without source.
- decorative icon implying false data.
- low contrast.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- اینفوگرافیک: اینفوگرافیک آماری, نمایش عدد بزرگ. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact powerpoint target before insert_slide; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «آمار مهم را اینفوگرافیک اسلاید کن» -> load_skill {infographic-slides}, then insert_slide; verify and report in Dari.
- "Make key statistics into infographic slides" -> load_skill {infographic-slides}, then insert_slide; verify and report.
