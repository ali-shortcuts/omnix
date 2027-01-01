---
name: job-application
id: job-application
description: Job application petition (عریضه وظیفه): Petitioner(name,ولد,تذکره,education,phone). Use for job application petition work in word.
version: 1.0
host: word
title_en: Job application petition
title_fa: عریضه وظیفه
triggers: job application petition, عریضه استخدام, درخواست بست
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Petitioner(name,ولد,تذکره,education,phone); Request(position,organization); Attachments(CV,documents list); Signature(date,امضا).
- بست/position exact.
- attachments list matches actual documents.
- identity fields placeholders when missing.
- formal عریضه structure.
- Typed first: document.template_job_application {position,applicant,education,body,deadline,attachments}; بست exact, ضمایم match real documents.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: inventing تذکره/education.
- attachment listed but not provided.
- missing signature line.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- عریضه وظیفه: امضا, تذکره, درخواست بست, عریضه استخدام, ولد. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «عریضه استخدام برای بست معلم بنویس» -> load_skill {job-application}, then execute_office_capability; verify and report in Dari.
- "Write a job petition for a teacher post" -> load_skill {job-application}, then execute_office_capability; verify and report.
