---
name: invitation-letter
id: invitation-letter
description: Invitation letter (دعوت‌نامه): Event(name,date Jalali,time,venue). Use for invitation letter work in word.
version: 1.0
host: word
title_en: Invitation letter
title_fa: دعوت‌نامه
triggers: invitation letter, دعوت‌نامه, دعوت نامه, دعوت‌نامه محفل, کارت دعوت, بلنلیک
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Event(name,date Jalali,time,venue); Host(organization/person); Guest(name/title); RSVP(contact,deadline).
- Date+time+venue unambiguous.
- guest title respectful.
- map/address detail as given.
- RSVP contact exact.
- Tool: load_skill, then execute_office_capability document.template_invitation {language,host,guest,event,body,date,time,venue,rsvpBy,phone,from} (typed دعوت‌نامه; never hand-build); preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: wrong date/venue.
- guest name misspelled.
- missing contact for reply.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- دعوت‌نامه: دعوت‌نامه محفل, کارت دعوت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «دعوت‌نامه محفل افتتاحیه بنویس» -> load_skill {invitation-letter}, then execute_office_capability; verify and report in Dari.
- "Write an invitation for the opening event" -> load_skill {invitation-letter}, then execute_office_capability; verify and report.
