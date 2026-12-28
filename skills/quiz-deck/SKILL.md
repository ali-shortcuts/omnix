---
name: quiz-deck
id: quiz-deck
description: Quiz deck (اسلاید امتحان): Question(text,options,time). Use for quiz deck work in powerpoint.
version: 1.0
host: powerpoint
title_en: Quiz deck
title_fa: اسلاید امتحان
triggers: quiz deck, اسلاید سوال و جواب, امتحان صنفی
task_types: deck, edit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Question(text,options,time); Answer(correct,explanation in notes); Score(points per question,total).
- One correct answer unless stated.
- answers in notes/hidden slide, not visible.
- points sum to total.
- question order difficulty planned.
- Tool: load_skill, then insert_slide; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: answer visible on question slide.
- ambiguous options.
- points mismatch.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- اسلاید امتحان: اسلاید سوال و جواب, امتحان صنفی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact powerpoint target before insert_slide; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «اسلاید امتحان با سوال‌ها و جواب در یادداشت بساز» -> load_skill {quiz-deck}, then insert_slide; verify and report in Dari.
- "Build a quiz deck with answers in notes" -> load_skill {quiz-deck}, then insert_slide; verify and report.
