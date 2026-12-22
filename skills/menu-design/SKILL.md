---
name: menu-design
id: menu-design
description: Menu design (منیو): Sections(breakfast,main,drinks). Use for menu design work in word.
version: 1.0
host: word
title_en: Menu design
title_fa: منیو
triggers: menu design restaurant, منیوی رستورانت قیمت, لیست غذا
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Sections(breakfast,main,drinks); Item(name,description,price AFN); Note(tax/service,availability).
- Price per item with currency.
- unavailable items removed/marked.
- Dari names canonical, English optional.
- readable size for table print.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: price without currency.
- item listed but not served.
- tiny unreadable font.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- منیو: لیست غذا, منیوی رستورانت قیمت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «منیوی رستورانت با قیمت‌ها طراحی کن» -> load_skill {menu-design}, then execute_office_capability; verify and report in Dari.
- "Design a restaurant menu with prices" -> load_skill {menu-design}, then execute_office_capability; verify and report.
