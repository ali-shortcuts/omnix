---
name: pitch-deck
id: pitch-deck
description: Pitch deck (ارائه سرمایه‌گذاری): Problem(customer pain,evidence). Use for pitch deck work in powerpoint.
version: 1.0
host: powerpoint
title_en: Pitch deck
title_fa: ارائه سرمایه‌گذاری
triggers: pitch deck, ارائه برای سرمایه‌گذار, معرفی استارتاپ
task_types: deck, edit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Problem(customer pain,evidence); Solution(product,demo); Market(size,source); Ask(amount,use,milestones).
- Market size sourced/dated, not invented.
- ask amount+use of funds sums.
- traction real numbers only.
- closing contact exact.
- Tool: load_skill, then insert_slide; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: invented market/traction.
- ask without use breakdown.
- unreadable financial table.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- ارائه سرمایه‌گذاری: ارائه برای سرمایه‌گ, ذار, معرفی استارتاپ. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact powerpoint target before insert_slide; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «ارائه سرمایه‌گذاری با مشکل، راه‌حل و درخواست بساز» -> load_skill {pitch-deck}, then insert_slide; verify and report in Dari.
- "Build an investor pitch deck" -> load_skill {pitch-deck}, then insert_slide; verify and report.
