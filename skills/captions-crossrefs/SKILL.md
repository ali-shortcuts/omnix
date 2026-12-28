---
name: captions-crossrefs
id: captions-crossrefs
description: Captions and cross-references (عنوان شکل و جدول): Caption(شکل/جدول number,title). Use for captions and cross-references work in word.
version: 1.0
host: word
title_en: Captions and cross-references
title_fa: عنوان شکل و جدول
triggers: captions cross references, عنوان جدول و شکل, ارجاع داخل متن
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Caption(شکل/جدول number,title); Reference(in-text field); List(list of figures/tables).
- Caption numbering is field-based, updates after insert/delete.
- cross-reference points to caption, not typed number.
- list generated from captions.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: typed figure numbers breaking after edits.
- reference to wrong table.
- caption without title.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- عنوان شکل و جدول: ارجاع داخل متن, جدول , شکل, عنوان جدول و شکل. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «عنوان جدول‌ها و ارجاع‌ها را خودکار کن» -> load_skill {captions-crossrefs}, then execute_office_capability; verify and report in Dari.
- "Automate table captions and references" -> load_skill {captions-crossrefs}, then execute_office_capability; verify and report.
