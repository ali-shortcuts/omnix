---
name: handbook
id: handbook
description: Handbook (راهنمای کارمند): Chapters(welcome,rules,leave,pay,safety,contacts). Use for handbook work in word.
version: 1.0
host: word
title_en: Handbook
title_fa: راهنمای کارمند
triggers: employee handbook, راهنمای کارمند جدید, کتابچه راهنما
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Chapters(welcome,rules,leave,pay,safety,contacts); TOC(headings,page numbers); Appendix(forms,phone list).
- Headings drive TOC.
- contacts current as given.
- leave/pay rules match policy source.
- print booklet margins checked.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: rules contradicting policy manual.
- stale contacts.
- TOC page numbers wrong.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- راهنمای کارمند: راهنمای کارمند جدید, کتابچه راهنما. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «راهنمای کارمند جدید با فهرست مطالب بساز» -> load_skill {handbook}, then execute_office_capability; verify and report in Dari.
- "Build a new employee handbook with contents" -> load_skill {handbook}, then execute_office_capability; verify and report.
