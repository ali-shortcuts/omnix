---
name: presentation-story
id: presentation-story
description: Presentation story (داستان ارائه): Opening(problem,audience). Use for presentation story work in powerpoint.
version: 1.0
host: powerpoint
title_en: Presentation story
title_fa: داستان ارائه
triggers: presentation story, ساختار ارائه, پیام اصلی اسلاید
task_types: deck, edit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Opening(problem,audience); Middle(evidence,options,recommendation); Close(decision asked,next steps,owner,date).
- One message per slide, title states the point.
- evidence numbers cite source/period.
- closing asks a specific decision.
- speaker notes carry detail, slide stays short.
- Tool: load_skill, then insert_slide; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: wall-of-text slides.
- numbers without unit/period.
- ending without next step.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- داستان ارائه: ساختار ارائه, پیام اصلی اسلاید. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact powerpoint target before insert_slide; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «ارائه را مثل داستان با پیام روشن تنظیم کن» -> load_skill {presentation-story}, then insert_slide; verify and report in Dari.
- "Structure the presentation as a clear story" -> load_skill {presentation-story}, then insert_slide; verify and report.
