---
name: official-letter-advanced
id: official-letter-advanced
description: Official letter advanced (مکتوب رسمی پیشرفته): Letterhead(organization,branch). Use for official letter advanced work in word.
version: 1.0
host: word
title_en: Official letter advanced
title_fa: مکتوب رسمی پیشرفته
triggers: official letter advanced, مکتوب رسمی ریاست, نامه اداری
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Letterhead(organization,branch); Meta(نمبر,date,مرسل‌الیه,موضوع); Body; Sign(امضا,مهر,attachments).
- موضوع one clear line.
- نمبر/date placeholders listed when missing, never invented.
- attachments count matches list.
- respectful Dari official tone, canonical terms (ریاست، شعبه، اجراات).
- Typed first: document.template_letter, document.template_petition, document.template_introduction, document.template_leave, document.template_notice, document.template_resignation, document.template_job_application, document.template_commitment, document.template_guarantee (مکتوب/عریضه/معرفی‌نامه/درخواست رخصتی/اطلاعیه/استعفانامه/درخواست وظیفه/تعهدنامه/ضمانت‌نامه); never hand-build.
- load_skill, execute_office_capability; preview, read-back verify. Never invent names/dates.
## Checks
- FORBIDDEN: invented letter number/signature.
- Iranian substitutes for Afghan terms.
- body without clear request.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- مکتوب رسمی پیشرفته: امضا, مرسل‌الیه, مهر, موضوع, مکتوب رسمی ریاست, نامه اداری. Canonical Afghan terms only.
## Action / click map
- Reveal exact target; verify after. NEVER write outside inspected target, NEVER invent نمبر/date/signature.
## Examples
- «مکتوب رسمی به ریاست معارف بنویس» -> load_skill {official-letter-advanced}, then execute_office_capability; verify and report in Dari.
- "Write an official letter to the education directorate" -> load_skill {official-letter-advanced}, then execute_office_capability; verify and report.
