---
name: project-status-deck
id: project-status-deck
description: Project status deck (گزارش وضعیت پروژه): Status(done,in progress,blocked). Use for project status deck work in powerpoint.
version: 1.0
host: powerpoint
title_en: Project status deck
title_fa: گزارش وضعیت پروژه
triggers: project status deck, اسلاید پیشرفت پروژه, گزارش ماهانه پروژه
task_types: deck, edit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Status(done,in progress,blocked); Metrics(target,actual,variance); Risks(issue,owner,mitigation); Next(milestones,dates).
- RAG status justified by metrics.
- blocked items name owner+need.
- dates Jalali as project uses.
- variance explained.
- Tool: load_skill, then insert_slide; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: green status with missed milestones hidden.
- risk without owner.
- stale metrics.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- گزارش وضعیت پروژه: اسلاید پیشرفت پروژه, گزارش ماهانه پروژه. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact powerpoint target before insert_slide; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «اسلاید وضعیت پروژه با پیشرفت و موانع بساز» -> load_skill {project-status-deck}, then insert_slide; verify and report in Dari.
- "Build project status slides" -> load_skill {project-status-deck}, then insert_slide; verify and report.
