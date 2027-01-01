---
name: cover-letter
id: cover-letter
description: Cover letter (نامه درخواست کار): Header(applicant,contact,date). Use for cover letter work in word.
version: 1.0
host: word
title_en: Cover letter
title_fa: نامه درخواست کار
triggers: cover letter, نامه همراه سی وی, درخواست وظیفه
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Header(applicant,contact,date); Addressee(organization,position); Body(fit,evidence,closing); Signature(name).
- Position and organization exact as given.
- evidence matches CV, no new claims.
- one page.
- respectful Dari/English tone.
- Typed first: document.template_job_application {position,applicant,education,body,deadline,attachments}; بست/evidence only from user/CV.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: claims not in CV/user facts.
- wrong organization name.
- generic letter with placeholders left.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- نامه درخواست کار: درخواست وظیفه, نامه همراه سی وی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «نامه درخواست کار برای این وظیفه بنویس» -> load_skill {cover-letter}, then execute_office_capability; verify and report in Dari.
- "Write a cover letter for this job" -> load_skill {cover-letter}, then execute_office_capability; verify and report.
