---
name: long-document
id: long-document
description: Long document (سند طولانی): Structure(chapters,sections,appendix). Use for long document work in word.
version: 1.0
host: word
title_en: Long document
title_fa: سند طولانی
triggers: long document word, سند بزرگ فصل‌بندی, گزارش طولانی
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Structure(chapters,sections,appendix); Navigation(headings,TOC,bookmarks); Fields(page,TOC,captions update).
- Section breaks only where layout changes.
- update all fields before delivery.
- master copy single file unless user splits.
- backup before restructure.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: restructuring without backup.
- field results stale.
- chapter numbering manual.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- سند طولانی: سند بزرگ فصل‌بندی, گزارش طولانی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «سند طولانی را فصل‌بندی و مرتب کن» -> load_skill {long-document}, then execute_office_capability; verify and report in Dari.
- "Organize the long document into chapters" -> load_skill {long-document}, then execute_office_capability; verify and report.
