---
name: notice-announcement
id: notice-announcement
description: Notice and announcement (اعلان): Notice(title,date,organization). Use for notice and announcement work in word.
version: 1.0
host: word
title_en: Notice and announcement
title_fa: اعلان
triggers: notice announcement, اعلان رسمی, اطلاعیه دفتر
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Notice(title,date,organization); Body(who,what,when,where,action needed); Contact(name,phone,deadline).
- Action+deadline in first lines.
- audience named.
- posted date and expiry of notice.
- large readable heading for wall print.
- Typed first: execute_office_capability document.template_notice {language,organization,noticeNumber,date,title,audience,body,effectiveDate,deadline,phone,from,attachments} — عنوان/متن only from the user, مهلت/تطبیق never before تاریخ نشر, missing نمبر/مخاطبین/مهلت/تماس stay listed placeholders; never hand-build.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: notice without date/deadline.
- burying required action.
- wrong contact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- اعلان: اطلاعیه دفتر, اعلان رسمی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «اعلان رخصتی و زمان کاری دفتر را بنویس» -> load_skill {notice-announcement}, then execute_office_capability; verify and report in Dari.
- "Write a notice about office hours and holiday" -> load_skill {notice-announcement}, then execute_office_capability; verify and report.
