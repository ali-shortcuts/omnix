---
name: gym-management
id: gym-management
description: Gym management (جیم و بدنسازی): Member(name,phone,plan,start,end,fee,paid,balance). Use for gym management work in excel.
version: 1.0
host: excel
title_en: Gym management
title_fa: جیم و بدنسازی
triggers: gym management, جیم عضویت, بدنسازی فیس ماهانه
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Member(name,phone,plan,start,end,fee,paid,balance); Attendance(member,date); Trainer(name,members,share); Equipment(name,status,service due).
- Membership end derived from plan.
- expired members list.
- trainer share rule explicit.
- equipment out-of-service flagged.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: active list including expired.
- balance typed.
- share on unpaid fees unless agreed.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- جیم و بدنسازی: بدنسازی فیس ماهانه, جیم عضویت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «اعضای جیم و ختم عضویت‌ها را نشان بده» -> load_skill {gym-management}, then build_database; verify and report in Dari.
- "Show gym members and membership expiries" -> load_skill {gym-management}, then build_database; verify and report.
