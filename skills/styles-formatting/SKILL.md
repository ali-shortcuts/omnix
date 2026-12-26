---
name: styles-formatting
id: styles-formatting
description: Styles formatting (استایل سند): Styles(heading1-3,normal,quote,caption). Use for styles formatting work in word.
version: 1.0
host: word
title_en: Styles formatting
title_fa: استایل سند
triggers: word styles formatting, استایل سرفصل و متن, یکدست کردن سند
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Styles(heading1-3,normal,quote,caption); Fonts(Dari complex-script,English); Spacing(before/after,line).
- Change style once, document updates.
- direct formatting removed where it fights style.
- Dari font set as complex-script font too.
- heading numbering consistent.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: manual bold/size instead of styles.
- Latin font only breaking Dari.
- inconsistent heading sizes.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- استایل سند: استایل سرفصل و متن, یکدست کردن سند. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «استایل‌های سند را یکدست کن» -> load_skill {styles-formatting}, then execute_office_capability; verify and report in Dari.
- "Unify document styles" -> load_skill {styles-formatting}, then execute_office_capability; verify and report.
