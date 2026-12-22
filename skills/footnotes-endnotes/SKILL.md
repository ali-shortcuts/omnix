---
name: footnotes-endnotes
id: footnotes-endnotes
description: Footnotes and endnotes (پاورقی): Note(marker,text,source). Use for footnotes and endnotes work in word.
version: 1.0
host: word
title_en: Footnotes and endnotes
title_fa: پاورقی
triggers: footnotes endnotes, پاورقی منبع, یادداشت پایان سند
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Note(marker,text,source); Placement(footnote page/endnote end); Numbering(continuous/per section).
- Marker in text matches note.
- source details complete.
- numbering restarts only when chosen.
- Dari note direction RTL.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: note without marker.
- source invented.
- numbering broken after edits.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- پاورقی: پاورقی منبع, یادداشت پایان سند. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «برای منابع پاورقی اضافه کن» -> load_skill {footnotes-endnotes}, then execute_office_capability; verify and report in Dari.
- "Add footnotes for sources" -> load_skill {footnotes-endnotes}, then execute_office_capability; verify and report.
