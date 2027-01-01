---
name: certificate-design
id: certificate-design
description: Certificate design (تصدیق‌نامه): Certificate(recipient,course/achievement,date,organization). Use for certificate design work in word.
version: 1.0
host: word
title_en: Certificate design
title_fa: تصدیق‌نامه
triggers: certificate design, تصدیق‌نامه کورس, سند فراغت
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Certificate(recipient,course/achievement,date,organization); Signatures(teacher,director,مهر); Number(serial,verification note).
- Recipient name spelling exact.
- course+date match records.
- serial number unique when register exists.
- border/design prints cleanly A4 landscape/portrait as chosen.
- Typed template first: تقدیرنامه/تصدیق‌نامه -> execute_office_capability document.template_certificate {language,organization,certificateNumber,date,recipient,title,achievement,from,attachments} (title carries تصدیق‌نامه فراغت); never hand-build, never invent recipient/achievement/serial.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: certificate for uncompleted course.
- misspelled name.
- invented serial/register.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تصدیق‌نامه: تصدیق‌نامه کورس, سند فراغت, مهر. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «تصدیق‌نامه فراغت کورس با نام شاگرد بساز» -> load_skill {certificate-design}, then execute_office_capability; verify and report in Dari.
- "Build a course completion certificate" -> load_skill {certificate-design}, then execute_office_capability; verify and report.
