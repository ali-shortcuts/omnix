---
name: circular-reference
id: circular-reference
description: Circular reference (مرجع دایروی): Cycle(cells in loop). Use for circular reference work in excel.
version: 1.0
host: excel
title_en: Circular reference
title_fa: مرجع دایروی
triggers: circular reference, فرمول دایروی مجموع, خطای محاسبه تکراری
task_types: audit, fix
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Cycle(cells in loop); Total(range including itself); Fix(move total,exclude self).
- Trace loop cell by cell.
- total outside summed range.
- iterative calculation never enabled silently.
- after fix values recalculate and match hand check.
- Tool: load_skill, then search_document; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: enabling iterative calc to hide loop.
- deleting formula without replacement.
- total including itself.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- مرجع دایروی: خطای محاسبه تکراری, فرمول دایروی مجموع. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before search_document; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «مرجع دایروی مجموع را پیدا و درست کن» -> load_skill {circular-reference}, then search_document; verify and report in Dari.
- "Find and fix the circular total" -> load_skill {circular-reference}, then search_document; verify and report.
