---
name: newsletter
id: newsletter
description: Newsletter (خبرنامه): Masthead(name,issue,date). Use for newsletter work in word.
version: 1.0
host: word
title_en: Newsletter
title_fa: خبرنامه
triggers: newsletter design, خبرنامه ماهانه, نشریه داخلی
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Masthead(name,issue,date); Stories(headline,summary,photo caption); Footer(contact,next issue).
- Headline+summary per story, detail inside.
- photo captions credit source.
- issue number/date sequential.
- columns keep Dari RTL order.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: uncredited copied text/photos.
- issue date wrong.
- text overflow columns.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- خبرنامه: خبرنامه ماهانه, نشریه داخلی. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «خبرنامه ماهانه مکتب را طراحی کن» -> load_skill {newsletter}, then execute_office_capability; verify and report in Dari.
- "Design the school monthly newsletter" -> load_skill {newsletter}, then execute_office_capability; verify and report.
