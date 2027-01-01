---
name: cv-resume
id: cv-resume
description: CV and resume (سی‌وی): Header(name,phone,email,city). Use for cv and resume work in word.
version: 1.0
host: word
title_en: CV and resume
title_fa: سی‌وی
triggers: cv resume writing, cv, resume, سی وی کاری, سی وی, رزومه, سوانح, خلاصه سوانح, خلص سوانح, خلص‌سوانح
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Header(name,phone,email,city); Sections(summary,experience,education,skills,languages); Entry(role,organization,dates,achievements).
- Dates consistent, most recent first.
- achievements quantified only with real numbers user gives.
- one-two pages, readable font.
- Dari/English version direction correct.
- Tool: load_skill, then execute_office_capability document.template_cv {language,name,profession,phone,email,city,summary,experience[{role,organization,dates,details}],education[{degree,school,dates,details}],skills[],languages[]} with only details the user gave (missing name/contact stay placeholders); preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: inventing experience/degrees.
- photo/personal data user did not approve.
- inconsistent dates.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- سی‌وی: خلاصه سوانح, سی وی کاری. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «سی‌وی کاری من را مرتب و حرفه‌ای بساز» -> load_skill {cv-resume}, then execute_office_capability; verify and report in Dari.
- "Build my professional CV" -> load_skill {cv-resume}, then execute_office_capability; verify and report.
