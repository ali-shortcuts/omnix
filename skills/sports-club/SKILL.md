---
name: sports-club
id: sports-club
description: Sports club (کلب ورزشی): Player(name,age,position,phone,fee paid). Use for sports club work in excel.
version: 1.0
host: excel
title_en: Sports club
title_fa: کلب ورزشی
triggers: sports club, کلب فوتبال بازیکن, مسابقات ورزشی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Player(name,age,position,phone,fee paid); Match(date,opponent,venue,score,result); Training(date,attendance); Equipment(item,qty,condition).
- Match result/score recorded as played.
- player fee balance.
- attendance % derived.
- equipment issued/returned tracked.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: inventing match results.
- duplicate player.
- fee balances exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- کلب ورزشی: مسابقات ورزشی, کلب فوتبال بازیکن. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «بازیکنان، مسابقات و فیس کلب را بساز» -> load_skill {sports-club}, then build_database; verify and report in Dari.
- "Build players, matches and club fees" -> load_skill {sports-club}, then build_database; verify and report.
