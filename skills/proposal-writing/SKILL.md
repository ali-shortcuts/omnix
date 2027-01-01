---
name: proposal-writing
id: proposal-writing
description: Proposal writing (پیشنهاد نویسی): Summary(problem,proposed solution). Use for proposal writing work in word.
version: 1.0
host: word
title_en: Proposal writing
title_fa: پیشنهاد نویسی
triggers: proposal writing, پروپوزل پروژه, پیشنهاد کاری
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Summary(problem,proposed solution); Plan(activities,timeline,responsible); Budget(item,qty,unit cost,total); Results(outputs,indicators).
- Budget total = sum of lines, formula-checked when table.
- timeline dates consistent with activities.
- indicators measurable (number+unit).
- assumptions and risks stated.
- Official پیشنهاد منظوری (to a مقام, seeking approval) is NOT a project proposal: use execute_office_capability document.template_proposal {language,organization,letterNumber,date,to,subject,background,proposal,justification,cost,from,attachments}; never invent the proposal or مبلغ.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: budget lines that do not sum to total.
- promised results without activities.
- copied donor text presented as own.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- پیشنهاد نویسی: پروپوزل پروژه, پیشنهاد کاری. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact word target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «پروپوزل پروژه با بودجه و زمان‌بندی بنویس» -> load_skill {proposal-writing}, then execute_office_capability; verify and report in Dari.
- "Write a project proposal with budget and timeline" -> load_skill {proposal-writing}, then execute_office_capability; verify and report.
