---
name: speaker-notes
id: speaker-notes
description: Speaker notes (یادداشت گوینده): Note(slide,talking points,timing,transition). Use for speaker notes work in powerpoint.
version: 1.0
host: powerpoint
title_en: Speaker notes
title_fa: یادداشت گوینده
triggers: speaker notes, یادداشت ارائه‌دهنده, متن سخنرانی اسلاید
task_types: edit, present
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Note(slide,talking points,timing,transition); Q&A(expected questions,answers); Backup(detail slides).
- Notes carry detail, slide stays visual.
- timing per slide sums to talk length.
- numbers in notes match slide.
- print notes view checked.
- Tool: load_skill, then add_speaker_notes; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: notes contradicting slide numbers.
- reading slide text as notes.
- no timing.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- یادداشت گوینده: متن سخنرانی اسلاید, یادداشت ارائه‌دهنده. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact powerpoint target before add_speaker_notes; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «برای هر اسلاید یادداشت گوینده بنویس» -> load_skill {speaker-notes}, then add_speaker_notes; verify and report in Dari.
- "Write speaker notes for each slide" -> load_skill {speaker-notes}, then add_speaker_notes; verify and report.
