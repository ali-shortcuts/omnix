---
name: translation-fa-en
id: translation-fa-en
description: Dari-English translation (ترجمه دری انگلیسی): Source(text,language,tone). Use for dari-english translation work in any.
version: 1.0
host: any
title_en: Dari-English translation
title_fa: ترجمه دری انگلیسی
triggers: translation dari english, ترجمه متن دری به انگلیسی, ترجمه نامه
task_types: audit, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Source(text,language,tone); Glossary(names,terms,numbers); Target(translated,placeholders for unclear).
- Names/numbers/dates copied exactly.
- Afghan Dari terms kept or glossed, not Iranianized.
- unclear phrase marked, not guessed.
- official tone preserved.
- Tool: load_skill, then read_document; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: changing numbers/names in translation.
- inventing missing sentences.
- mixing scripts garbled.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- ترجمه دری انگلیسی: ترجمه متن دری به ان, ترجمه نامه, گلیسی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact any target before read_document; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «این نامه را از دری به انگلیسی ترجمه کن» -> load_skill {translation-fa-en}, then read_document; verify and report in Dari.
- "Translate this letter from Dari to English" -> load_skill {translation-fa-en}, then read_document; verify and report.
