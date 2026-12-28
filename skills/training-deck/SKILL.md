---
name: training-deck
id: training-deck
description: Training deck (ارائه آموزشی): Lesson(هدف درس,prerequisites). Use for training deck work in powerpoint.
version: 1.0
host: powerpoint
title_en: Training deck
title_fa: ارائه آموزشی
triggers: training deck, اسلاید درسی, هدف درس و تمرین
task_types: deck, edit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Lesson(هدف درس,prerequisites); Content(concept,example,practice); Check(questions,answers in notes); Summary(key points,homework).
- هدف درس stated on first content slide.
- each concept has a local example.
- practice before summary.
- answers in speaker notes, not on question slide.
- Tool: load_skill, then insert_slide; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: teaching without practice/check.
- example numbers that do not compute.
- lesson longer than stated time without breaks.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- ارائه آموزشی: اسلاید درسی, هدف درس, هدف درس و تمرین. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact powerpoint target before insert_slide; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «اسلاید آموزشی حسابداری برای صنف بساز» -> load_skill {training-deck}, then insert_slide; verify and report in Dari.
- "Build accounting training slides for a class" -> load_skill {training-deck}, then insert_slide; verify and report.
